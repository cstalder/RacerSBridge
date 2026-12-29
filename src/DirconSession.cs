using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using static DirconGatt;

/// <summary>Owns the subscriptions, control state and outgoing messages of one DIRCON connection.</summary>
internal sealed class DirconSession(
    NetworkStream stream, RacerSBike bike, bool traceFrames, IProgress<string> measurements,
    CancellationToken stopping, bool isRemote, IProgress<BridgePeerUpdate>? peerUpdates, IPAddress? clientAddress)
    : IDisposable
{
    private sealed record TrainerTarget(int? Watts = null, double? GearRatio = null, int? Grade = null);

    private readonly CancellationTokenSource session = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    private readonly SemaphoreSlim writeLock = new(1);
    private readonly Channel<byte[]> cscMeasurements = Channel.CreateBounded<byte[]>(16);
    private readonly Channel<uint> buttons = Channel.CreateBounded<uint>(16);
    private Task buttonUpdates = Task.CompletedTask;
    private CancellationToken Token => session.Token;
    private string EndpointName => isRemote ? RideRemoteProtocol.RemoteInstance : RideRemoteProtocol.DeviceName;

    // Only the request loop changes subscriptions. The send loops read them concurrently.
    private volatile int bikeDataEnabled = -1; // No explicit subscription yet.
    private volatile bool cyclingPowerEnabled;
    private volatile bool cyclingSpeedCadenceEnabled;
    private volatile int shiftingDataEnabled;
    private bool shiftingResponsesEnabled;
    private volatile bool zwift;
    private volatile TrainerTarget target = new();
    private RideRemoteMessages.Command lastReportedTarget;
    private double lastSentRpm = double.NaN;

    internal async Task RunAsync()
    {
        Task updates = Task.CompletedTask;
        Task cscUpdates = Task.CompletedTask;
        if (isRemote)
        {
            buttonUpdates = SendButtonsAsync();
            bike.RelayNetworkButton = RelayButton;
        }
        else
        {
            bike.CscMeasurementReceived += QueueCscMeasurement;
            updates = SendUpdatesAsync();
            cscUpdates = SendCscMeasurementsAsync();
        }

        try
        {
            await ReadRequestsAsync();
        }
        finally
        {
            if (isRemote)
                bike.RelayNetworkButton = null;
            else
            {
                bike.RelayTrainerButton = null;
                bike.CscMeasurementReceived -= QueueCscMeasurement;
            }

            cscMeasurements.Writer.TryComplete();
            buttons.Writer.TryComplete();
            await session.CancelAsync();
            try { await Task.WhenAll(updates, buttonUpdates, cscUpdates); }
            catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        }
    }

    public void Dispose()
    {
        session.Dispose();
        writeLock.Dispose();
    }

    private readonly record struct Request(byte[] Header, byte[] Payload, ushort Id)
    {
        public byte Type => Header[1];
        public byte Sequence => Header[2];
        public ReadOnlySpan<byte> Value => Payload.AsSpan(UuidLength);
    }

    private async Task ReadRequestsAsync()
    {
        byte[] header = new byte[6];
        while (!Token.IsCancellationRequested)
        {
            // EOF between frames is a normal disconnect. EOF inside a frame is an error.
            if (await stream.ReadAsync(header.AsMemory(0, 1), Token) == 0)
                return;

            await stream.ReadExactlyAsync(header.AsMemory(1), Token);
            if (header[0] != 1)
            {
                LogUnknownFrame($"Version DIRCON {header[0]}", header, []);
                throw new IOException($"Version DIRCON inconnue ({header[0]}).");
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            byte[] payload = new byte[length];
            await stream.ReadExactlyAsync(payload, Token);
            if (traceFrames)
                Console.WriteLine($"Client → bridge | DIRCON type={header[1]:X2} séq={header[2]} longueur={length} | " +
                    $"{Convert.ToHexString(header)} {Convert.ToHexString(payload)}");

            var request = new Request(header, payload, ReadId(payload));
            await HandleRequestAsync(request);
        }
    }

    private Task HandleRequestAsync(Request request)
    {
        ushort id = request.Id;
        int length = request.Payload.Length;
        if (isRemote && !RideRemoteProtocol.AllowsRequest(request.Type, id, length))
            return RejectAsync(request, 4, "Requête de télécommande non prise en charge");

        switch (request.Type)
        {
            case 1: // Discover services
                return ReplyAsync(request, ListServices(bike, isRemote));
            case 2: // Discover characteristics
                var service = DescribeService(id, bike, isRemote);
                if (service is null)
                    return RejectAsync(request, 3);
                return ReplyAsync(request, service);
            case 3: // Read characteristic
                var value = ReadCharacteristic(id, bike, isRemote);
                if (value is null)
                    return RejectAsync(request, 4);
                return ReplyAsync(request, [..Uuid(id), ..value]);
            case 4: // Write characteristic
                if (length <= UuidLength)
                    return RejectAsync(request, 4);
                if (id == 3)
                    return HandleRideRemoteAsync(request);
                if (id == 0x2ad9)
                    return HandleFtmsAsync(request);
                return RejectAsync(request, 4);
            case 5:
                return SubscribeAsync(request);
            case 7 when length == 0:
                // Rouvy can resume a known trainer without resubscribing.
                if (!isRemote && bikeDataEnabled == -1)
                {
                    bikeDataEnabled = 1;
                    Console.WriteLine("DIRCON | Reconnexion ROUVY : reprise de la télémétrie.");
                }
                return ReplyAsync(request, []);
            default:
                return RejectAsync(request, 1);
        }
    }

    private Task SubscribeAsync(Request request)
    {
        ushort id = request.Id;
        if (id is not (0x2ad2 or 0x2a63 or 0x2a5b or 0x2ad9 or 0x2ada or 2 or 4))
            return RejectAsync(request, 4);

        int subscription = ReadSubscription(request.Payload);
        if (subscription is < 0 or > 3)
            return RejectAsync(request, 2);

        switch (id)
        {
            case 0x2ad2: bikeDataEnabled = subscription; break;
            case 0x2a63: cyclingPowerEnabled = subscription != 0; break;
            case 0x2a5b: cyclingSpeedCadenceEnabled = subscription != 0; break;
            case 2: shiftingDataEnabled = subscription; break;
            case 4: shiftingResponsesEnabled = subscription != 0; break;
        }

        Console.WriteLine($"DIRCON {(isRemote ? "palettes" : "vélo")} | Abonnement {id:X4} : {subscription}");
        ReportSubscription(id, subscription);
        return ReplyAsync(request, Uuid(id));
    }

    private static int ReadSubscription(byte[] payload)
    {
        // Clients can omit the flag or send a two-byte GATT CCCD value.
        if (payload.Length == 16)
            return 1;
        if (payload.Length == 17)
            return payload[16];
        if (payload.Length != 18)
            return -1;

        // Rouvy appends 01 to both enable and disable requests.
        if (payload[16] <= 1 && payload[17] == 1)
            return payload[16];

        return BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(16));
    }

    private bool CanReplyToRideRemote => shiftingResponsesEnabled || shiftingDataEnabled > 0;
    private ushort ReplyChannel => shiftingResponsesEnabled ? (ushort)4 : (ushort)2;

    private Task HandleRideRemoteAsync(Request request)
    {
        var message = request.Value;
        if (RideRemoteMessages.TryHandshake(message, out var handshake))
            return HandleHandshakeAsync(request, handshake);

        if (message is [0x41, 8, 5])
            return ReplyAsync(request, Uuid(request.Id));
        if (message is [0, 8, 0x10])
            return ReplyToRideRemoteAsync(request, RideRemoteMessages.ClientServerConfiguration);

        if (zwift && message[0] == 0)
            Console.WriteLine($"DIRCON | Zwift GET {Convert.ToHexString(message)}");

        if (isRemote)
        {
            if (!RideRemoteProtocol.TryRespond(message, out var reply))
                return RejectAsync(request, 4);
            return ReplyToRideRemoteAsync(request, reply);
        }

        if (RideRemoteMessages.TryGetInformation(message, target.GearRatio, out var information, zwift))
        {
            if (zwift)
                Console.WriteLine($"DIRCON | Réponse trainer {Convert.ToHexString(information)} sur {ReplyChannel:X4}, abonné={CanReplyToRideRemote}");
            return ReplyToRideRemoteAsync(request, information);
        }

        // Client logging level has no effect on this bridge.
        if (message is [0x41, 8, 2])
            return ReplyAsync(request, Uuid(request.Id));

        return HandleTrainerCommandAsync(request);
    }

    private async Task HandleHandshakeAsync(Request request, byte[] handshake)
    {
        zwift = RideRemoteMessages.UsesZwiftProfile(request.Value);
        if (!isRemote && bike.UseNetworkButtons)
        {
            if (zwift && buttonUpdates.IsCompleted)
                buttonUpdates = SendButtonsAsync();
            bike.RelayTrainerButton = zwift ? RelayButton : null;
        }

        await ReplyAsync(request, Uuid(request.Id));
        ReportPairing($"Échange DIRCON confirmé depuis {clientAddress}");
        if (!CanReplyToRideRemote)
        {
            Console.WriteLine("DIRCON | RideOn reçu sans abonnement.");
            return;
        }

        await NotifyAsync(ReplyChannel, handshake);
        string version = Convert.ToHexString(request.Value[6..]);
        Console.WriteLine($"DIRCON | RideOn {version} reçu, réponse {Convert.ToHexString(handshake)} sur {ReplyChannel:X4}.");
    }

    private Task HandleTrainerCommandAsync(Request request)
    {
        if (!RideRemoteMessages.TryDecodeCommand(request.Value, out var command, out bool hasUnknownFields))
            return RejectAsync(request, 5);

        if (hasUnknownFields)
            LogUnknownFrame("Champ de contrôle virtuel inconnu", request.Header, request.Payload);

        ApplyTrainerCommand(command);
        if (zwift && CanReplyToRideRemote && !hasUnknownFields &&
            RideRemoteMessages.TrySetResponse(request.Value, out var ack))
            return ReplyToRideRemoteAsync(request, ack);

        if (CanReplyToRideRemote && command.GearRatio.HasValue)
            return ReplyToRideRemoteAsync(request, RideRemoteMessages.GearInformation(target.GearRatio));

        return ReplyAsync(request, Uuid(request.Id));
    }

    private void ApplyTrainerCommand(RideRemoteMessages.Command command)
    {
        var current = target;
        // A grade switches out of ERG mode unless the command also sets a power target.
        int? watts = command.Watts;
        if (!watts.HasValue && !command.Grade.HasValue)
            watts = current.Watts;

        target = new TrainerTarget(watts, command.GearRatio ?? current.GearRatio, command.Grade ?? current.Grade);
        LogTarget(command.Watts, command.Grade, command.GearRatio);
    }

    private async Task ReplyToRideRemoteAsync(Request request, byte[] reply)
    {
        // Acknowledge the write before sending the optional characteristic notification.
        await ReplyAsync(request, Uuid(request.Id));
        if (CanReplyToRideRemote && reply.Length > 0)
            await NotifyAsync(ReplyChannel, reply);
    }

    private async Task HandleFtmsAsync(Request request)
    {
        await ReplyAsync(request, Uuid(request.Id));
        byte opcode = request.Value[0];
        byte result = ApplyFtmsCommand(request, opcode);
        await NotifyAsync(request.Id, [0x80, opcode, result]);
    }

    private byte ApplyFtmsCommand(Request request, byte opcode)
    {
        const byte success = 1;
        const byte unsupported = 2;
        const byte invalidParameter = 3;
        int expected = opcode == 0x05 ? 3 : Ftms.ControlLength(opcode);
        if (expected == 0)
        {
            LogUnknownFrame($"Commande FTMS 0x{opcode:X2}", request.Header, request.Payload);
            return unsupported;
        }
        if (request.Value.Length != expected)
        {
            LogUnknownFrame($"Longueur inattendue pour la commande FTMS 0x{opcode:X2}", request.Header, request.Payload);
            return invalidParameter;
        }

        switch (opcode)
        {
            case 0x11: // Simulation parameters
                int grade = BinaryPrimitives.ReadInt16LittleEndian(request.Value[3..]);
                target = target with { Grade = grade, Watts = null };
                LogTarget(grade: grade);
                break;

            case 0x05: // Target power
                int watts = BinaryPrimitives.ReadInt16LittleEndian(request.Value[1..]);
                if (watts is < RacerSBike.MinimumWatts or > RacerSBike.MaximumWatts)
                {
                    Console.WriteLine($"FTMS | Consigne ERG refusée : {watts} W, hors plage {RacerSBike.MinimumWatts}–{RacerSBike.MaximumWatts} W.");
                    return invalidParameter;
                }
                target = target with { Watts = watts };
                LogTarget(watts: watts);
                break;

            case 0x01: // Reset
            case 0x08: // Stop or pause
                target = new TrainerTarget();
                lastReportedTarget = default;
                break;
        }
        return success;
    }

    private void QueueCscMeasurement(byte[] measurement)
    {
        if (cyclingSpeedCadenceEnabled)
            cscMeasurements.Writer.TryWrite(measurement);
    }

    private async Task SendCscMeasurementsAsync()
    {
        await foreach (var measurement in cscMeasurements.Reader.ReadAllAsync(Token))
        {
            // The client may have unsubscribed while the measurement was queued.
            if (cyclingSpeedCadenceEnabled)
                await NotifyAsync(0x2a5b, measurement);
        }
    }

    private bool ButtonNotificationsEnabled => (shiftingDataEnabled & 1) != 0;

    private bool RelayButton(uint mask)
    {
        if (session.IsCancellationRequested || !ButtonNotificationsEnabled)
            return false;

        return buttons.Writer.TryWrite(mask);
    }

    private async Task SendButtonsAsync()
    {
        try
        {
            while (!Token.IsCancellationRequested)
            {
                uint? mask = await ReadButtonAsync();
                if (!ButtonNotificationsEnabled)
                    continue;

                if (mask is null)
                {
                    if (zwift)
                        await SendAsync(6, 0, 0, RideRemoteProtocol.DirconButtonPayload(0));
                    continue;
                }

                await SendAsync(6, 0, 0, RideRemoteProtocol.DirconButtonPayload(mask.Value));
                await Task.Delay(45, Token);
                if (!ButtonNotificationsEnabled)
                    continue;

                await SendAsync(6, 0, 0, RideRemoteProtocol.DirconButtonPayload(0));
                Console.WriteLine($"DIRCON | Palette {mask:X4} : appui et relâchement envoyés sur 0002.");
            }
        }
        catch (ChannelClosedException) { }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            buttons.Writer.TryComplete();
            Console.WriteLine($"DIRCON | Échec de transmission des palettes : {ex.Message}");
            await session.CancelAsync();
        }
    }

    private async Task<uint?> ReadButtonAsync()
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(Token);
        idle.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return await buttons.Reader.ReadAsync(idle.Token);
        }
        catch (OperationCanceledException) when (!Token.IsCancellationRequested)
        {
            return null; // Zwift needs a released state after five seconds of inactivity.
        }
    }

    private async Task SendUpdatesAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        bool? wasPedalling = null;
        while (await timer.WaitForNextTickAsync(Token))
        {
            if (bikeDataEnabled <= 0 && !cyclingPowerEnabled && shiftingDataEnabled <= 0)
                continue;

            var (data, targetWatts) = await ReadBikeAsync();
            int watts = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(6));
            double rpm = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) / 2.0;
            await SendMeasurementsAsync(data, rpm);

            string targetText = targetWatts is int power ? $"{power} W" : "—";
            measurements.Report($"Puissance envoyée au simulateur : {watts} W  |  Consigne Kettler : {targetText}  |  {rpm:0.#} tr/min");
            bool pedalling = watts != 0 || rpm != 0;
            if (wasPedalling != pedalling)
            {
                Console.WriteLine($"DIRCON | Mesures envoyées au simulateur : {watts} W, {rpm:0.#} tr/min.");
                wasPedalling = pedalling;
            }
        }
    }

    private async Task<(byte[] Data, int? TargetWatts)> ReadBikeAsync()
    {
        var current = target;
        try
        {
            return await bike.ReadAndApplyAsync(current.Watts, current.Grade, current.GearRatio, Token);
        }
        catch
        {
            session.Cancel();
            throw;
        }
    }

    private async Task SendMeasurementsAsync(byte[] data, double rpm)
    {
        if (bikeDataEnabled > 0)
        {
            await NotifyAsync(0x2ad2, data);
            Volatile.Write(ref lastSentRpm, rpm);
        }

        if (cyclingPowerEnabled)
            await NotifyAsync(0x2a63, [0, 0, data[6], data[7]]);

        if (shiftingDataEnabled > 0)
        {
            await NotifyAsync(2, RideRemoteMessages.EncodeMeasurements(data, zwift));
            Volatile.Write(ref lastSentRpm, Math.Truncate(rpm));
        }
    }

    private void ReportPairing(string state)
    {
        if (clientAddress is null || peerUpdates is null)
            return;

        peerUpdates.Report(new BridgePeerUpdate($"application:{EndpointName}:{clientAddress}",
            $"Application — {EndpointName}", state, ApplicationConnected: true));
        if (!isRemote)
            peerUpdates.Report(new BridgePeerUpdate("physical-bike", string.Empty, string.Empty,
                ApplicationConnected: true));
    }

    private void ReportSubscription(ushort id, int subscription)
    {
        if (clientAddress is null || peerUpdates is null)
            return;

        string pairKey = $"paired:{EndpointName}:{clientAddress}:{id:X4}";
        if (subscription == 0)
        {
            peerUpdates.Report(new BridgePeerUpdate(pairKey, string.Empty, string.Empty, Remove: true));
        }
        else
        {
            peerUpdates.Report(new BridgePeerUpdate(pairKey, PairedDeviceName(id, isRemote),
                $"Appairé, notifications actives ({subscription})", ApplicationConnected: true));
            ReportPairing("Appairage de périphérique confirmé");
        }

        if (id is 2 or 4)
        {
            string state = subscription == 0 ? "En attente de l’application" : $"Appairées via {EndpointName}";
            peerUpdates.Report(new BridgePeerUpdate("bike-commands", "Commandes du Racer S", state,
                HardwareOn: true, ApplicationConnected: subscription != 0));
        }
    }

    private static string PairedDeviceName(ushort id, bool isRemote) => id switch
    {
        0x2ad2 => "Vélo virtuel — Indoor Bike Data (FTMS 0x1826 / 0x2AD2)",
        0x2a63 => "Puissance secondaire — Cycling Power Measurement (0x1818 / 0x2A63)",
        0x2a5b => "Cadence — CSC Measurement (0x1816 / 0x2A5B)",
        0x2ad9 => "Commande de résistance — FTMS",
        0x2ada => "État du vélo — FTMS",
        2 when isRemote => "Commandes de la télécommande — rapports",
        4 when isRemote => "Télécommande — canal de réponse",
        2 => "Commandes de changement de rapport",
        4 => "Canal de réponse des commandes",
        _ => $"Service DIRCON {id:X4}"
    };

    private void LogTarget(int? watts = null, int? grade = null, double? ratio = null)
    {
        var updated = new RideRemoteMessages.Command(
            watts ?? lastReportedTarget.Watts,
            grade ?? lastReportedTarget.Grade,
            ratio ?? lastReportedTarget.GearRatio);
        if (updated == lastReportedTarget)
            return;

        lastReportedTarget = updated;
        string gearText = updated.GearRatio is double gear ? $"{gear:0.0000}" : "—";
        string gradeText = updated.Grade is int slope ? $"{slope / 100.0:0.00} %" : "—";
        string powerText = updated.Watts is int power ? $"{power} W" : "—";
        double sentRpm = Volatile.Read(ref lastSentRpm);
        string cadenceText = double.IsNaN(sentRpm) ? "—" : $"{sentRpm:0.#} tr/min";
        Console.WriteLine($"Consigne simulateur | Gear: {gearText} | Pente: {gradeText} | Puissance: {powerText} | Dernière cadence envoyée: {cadenceText}");
    }

    private static void LogUnknownFrame(string reason, byte[] header, byte[] payload)
    {
        Console.Error.WriteLine(
            $"*** TRAME DIRCON INCONNUE *** | {reason} | " +
            $"Type: {header[1]:X2} | Séq: {header[2]} | {Convert.ToHexString(header)} {Convert.ToHexString(payload)}");
    }

    private Task RejectAsync(Request request, byte status, string? reason = null)
    {
        reason ??= $"Trame non reconnue ou invalide (statut {status})";
        LogUnknownFrame(reason, request.Header, request.Payload);
        return SendAsync(request.Type, request.Sequence, status, []);
    }

    private Task ReplyAsync(Request request, byte[] payload) =>
        SendAsync(request.Type, request.Sequence, 0, payload);

    private Task NotifyAsync(ushort id, byte[] value) =>
        SendAsync(6, 0, 0, [..Uuid(id), ..value]);

    private async Task SendAsync(byte type, byte sequence, byte status, byte[] payload)
    {
        byte[] frame = [1, type, sequence, status, 0, 0, ..payload];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)payload.Length);
        await writeLock.WaitAsync(Token);
        try
        {
            await stream.WriteAsync(frame, Token);
        }
        finally
        {
            writeLock.Release();
        }
    }
}
