using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

internal static class DirconSimulator
{
    private sealed record TrainerTarget(int? Watts = null, double? GearRatio = null, int? Grade = null);

    private const ushort Port = 36866;
    private const string Name = "Racer S Virtual";

    internal static async Task RunAsync(RacerSBike bike, bool traceRouvy, bool allowLan, CancellationToken token, IProgress<string> progress,
        IProgress<string> measurements, IProgress<BridgePeerUpdate>? peerUpdates = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var trainer = ListenAsync(false);
        var remote = bike.UseNetworkButtons ? ListenAsync(true) : Task.CompletedTask;
        var openBikeControl = bike.UseNetworkButtons ? ListenOpenBikeControlAsync() : Task.CompletedTask;
        try { await trainer; }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(remote, openBikeControl); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        async Task ListenAsync(bool isRemote)
        {
            try
            {
                await RunEndpointAsync(bike, traceRouvy, allowLan, stop.Token, progress, measurements, isRemote, peerUpdates);
            }
            catch (Exception ex) when (isRemote)
            {
                Console.WriteLine($"{RideRemoteProtocol.DeviceName} | Télécommande indisponible : {ex.Message}");
            }
        }

        async Task ListenOpenBikeControlAsync()
        {
            try { await OpenBikeControlServer.RunAsync(bike, stop.Token, peerUpdates); }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                Console.WriteLine($"OpenBikeControl | Contrôleur indisponible : {ex.Message}");
            }
        }
    }

    private static async Task RunEndpointAsync(RacerSBike bike, bool traceRouvy, bool allowLan, CancellationToken token,
        IProgress<string> progress, IProgress<string> measurements, bool isRemote, IProgress<BridgePeerUpdate>? peerUpdates)
    {
        string name = isRemote ? RideRemoteProtocol.RemoteInstance : Name;
        ushort port = isRemote ? (ushort)(Port + 1) : Port;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        using var discovery = new LocalTrainerDiscovery(name, port, bike.UseNetworkButtons, isRemote);
        if (isRemote)
            Console.WriteLine($"DIRCON | Chercher {name} dans Remote control.");
        else
        {
            Console.WriteLine(allowLan
                ? $"DIRCON | Chercher {Name} dans Smart trainer sur le PC ou sur le réseau local."
                : $"DIRCON | Chercher {Name} dans Smart trainer sur ce PC.");
            progress.Report($"Vélo connecté. Sélectionnez {Name} dans le simulateur.");
        }

        var server = DirconServer.RunAsync(listener, name, allowLan,
            (stream, remoteAddress, ct) => ServeAsync(stream, bike, traceRouvy, measurements, ct,
                isRemote, peerUpdates, remoteAddress), stop.Token, peerUpdates);
        var announcements = discovery.RunAsync(stop.Token);
        await Task.WhenAny(server, announcements);
        stop.Cancel();
        try { await Task.WhenAll(server, announcements); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal static async Task ServeAsync(NetworkStream stream, RacerSBike bike, bool traceRouvy,
        IProgress<string> measurements, CancellationToken stopping, bool isRemote = false,
        IProgress<BridgePeerUpdate>? peerUpdates = null, IPAddress? clientAddress = null)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var token = session.Token;
        using var writeLock = new SemaphoreSlim(1);
        RideRemoteMessages.Command lastReportedTarget = default;
        double lastSentRpm = double.NaN;
        // -1 means the client has not supplied a subscription on this connection.
        int bikeDataEnabled = -1;
        int cyclingPowerEnabled = 0;
        int cyclingSpeedCadenceEnabled = 0;
        int shiftingDataEnabled = 0;
        bool shiftingResponsesEnabled = false;
        bool zwift = false;
        TrainerTarget target = new();
        var cadenceTracker = new CscCadenceTracker();
        var updates = isRemote ? Task.CompletedTask : SendUpdatesAsync();
        var buttons = System.Threading.Channels.Channel.CreateBounded<uint>(16);
        var buttonUpdates = isRemote ? SendButtonsAsync() : Task.CompletedTask;
        bool Relay(uint mask) => !token.IsCancellationRequested &&
            (Volatile.Read(ref shiftingDataEnabled) & 1) != 0 && buttons.Writer.TryWrite(mask);
        if (isRemote) bike.RelayNetworkButton = Relay;
        byte[] header = new byte[6];
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (await stream.ReadAsync(header.AsMemory(0, 1), token) == 0)
                    break;
                await stream.ReadExactlyAsync(header.AsMemory(1), token);
                if (header[0] != 1)
                {
                    LogUnknownFrame($"Version DIRCON {header[0]}", header, []);
                    throw new IOException($"Version DIRCON inconnue ({header[0]}).");
                }
                var payload = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4))];
                await stream.ReadExactlyAsync(payload, token);
                byte type = header[1];
                byte sequence = header[2];
                if (traceRouvy)
                    Console.WriteLine($"Client → bridge | DIRCON type={type:X2} séq={sequence} longueur={payload.Length} | {Convert.ToHexString(header)} {Convert.ToHexString(payload)}");
                ushort id = payload.Length >= 16 ? BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2)) : (ushort)0;
                if (id != 0 && !payload.AsSpan(0, 16).SequenceEqual(Uuid(id)))
                    id = 0;
                byte status = 0;
                byte[] response = [];
                if (isRemote && !RideRemoteProtocol.AllowsRequest(type, id, payload.Length))
                {
                    LogUnknownFrame("Requête de télécommande non prise en charge", header, payload);
                    await SendAsync(type, sequence, 4, []);
                    continue;
                }
                switch (type)
                {
                    case 1 when isRemote:
                        response = bike.Identity.Characteristics.Any()
                            ? [..Uuid(RideRemoteProtocol.Service), ..Uuid(TrainerIdentity.Service)]
                            : Uuid(RideRemoteProtocol.Service);
                        break;
                    case 2 when id == RideRemoteProtocol.Service && bike.UseNetworkButtons:
                        response = [..Uuid(id), ..Uuid(3), 2, ..Uuid(2), 4, ..Uuid(4), isRemote ? (byte)9 : (byte)4];
                        break;
                    case 2 when isRemote && id == TrainerIdentity.Service && bike.Identity.Characteristics.Any():
                        var remoteInformation = new List<byte>(Uuid(id));
                        foreach (ushort characteristic in bike.Identity.Characteristics)
                        {
                            remoteInformation.AddRange(Uuid(characteristic));
                            remoteInformation.Add(1);
                        }
                        response = remoteInformation.ToArray();
                        break;
                    case 3 when isRemote && id == 4:
                        response = [..Uuid(4), ..RideRemoteProtocol.Identity];
                        break;
                    case 3 when isRemote && bike.Identity.TryRead(id, out var remoteInformationValue):
                        response = [..Uuid(id), ..remoteInformationValue];
                        break;
                    case 7 when isRemote:
                        break;
                    case 1:
                        var services = new List<byte>(Uuid(0x1826));
                        services.AddRange(Uuid(0x1818));
                        services.AddRange(Uuid(0x1816));
                        services.AddRange(Uuid(1));
                        if (bike.Identity.Characteristics.Any())
                            services.AddRange(Uuid(TrainerIdentity.Service));
                        if (bike.UseNetworkButtons)
                            services.AddRange(Uuid(RideRemoteProtocol.Service));
                        response = services.ToArray();
                        break;
                    case 2 when id == 0x1826:
                        response = [..Uuid(0x1826), ..Uuid(0x2acc), 1, ..Uuid(0x2ad2), 4,
                            ..Uuid(0x2ad9), 6, ..Uuid(0x2ada), 4, ..Uuid(0x2ad8), 1];
                        break;
                    case 2 when id == 0x1818:
                        response = [..Uuid(0x1818), ..Uuid(0x2a63), 4, ..Uuid(0x2a65), 1];
                        if (bike.Identity.SensorLocation.HasValue)
                            response = [..response, ..Uuid(TrainerIdentity.SensorLocationId), 1];
                        break;
                    case 2 when id == 0x1816:
                        response = [..Uuid(0x1816), ..Uuid(0x2a5b), 4, ..Uuid(0x2a5c), 1];
                        break;
                    case 2 when id == 1:
                        Console.WriteLine("DIRCON | Découverte du service trainer 0001.");
                        response = isRemote && bike.Identity.Characteristics.Any()
                            ? [..Uuid(1), ..Uuid(3), 2, ..Uuid(2), 4, ..Uuid(4), 4, ..Uuid(TrainerIdentity.Service), checked((byte)bike.Identity.Characteristics.Count())]
                            : [..Uuid(1), ..Uuid(3), 2, ..Uuid(2), 4, ..Uuid(4), 4];
                        break;
                    case 2 when id == TrainerIdentity.Service && bike.Identity.Characteristics.Any():
                        var deviceInformation = new List<byte>(Uuid(id));
                        foreach (ushort characteristic in bike.Identity.Characteristics)
                        {
                            deviceInformation.AddRange(Uuid(characteristic));
                            deviceInformation.Add(1);
                        }
                        response = deviceInformation.ToArray();
                        break;
                    case 3 when bike.Identity.TryRead(id, out var informationValue):
                        response = [..Uuid(id), ..informationValue];
                        break;
                    case 2:
                        status = 3;
                        break;
                    case 3 when id == TrainerIdentity.SensorLocationId && bike.Identity.SensorLocation is byte location:
                        response = [..Uuid(id), location];
                        break;
                    case 3 when id == 0x2acc:
                        response = [..Uuid(id), ..Ftms.Features];
                        response[20] |= 0x08; // FTMS target power setting supported.
                        break;
                    case 3 when id == 0x2a65:
                        response = [..Uuid(id), 0, 0, 0, 0];
                        break;
                    case 3 when id == 0x2a5c:
                        response = [..Uuid(id), 0x02, 0, 0, 0]; // Crank revolution data supported.
                        break;
                    case 3 when id == 0x2ad8:
                        response = [..Uuid(id), 0, 0, 0, 0, 1, 0];
                        BinaryPrimitives.WriteInt16LittleEndian(response.AsSpan(16), RacerSBike.MinimumWatts);
                        BinaryPrimitives.WriteInt16LittleEndian(response.AsSpan(18), RacerSBike.MaximumWatts);
                        break;
                    case 5 when id is 0x2ad2 or 0x2a63 or 0x2a5b or 0x2ad9 or 0x2ada or 2 or 4:
                        // Clients can omit the enable flag or send a two-byte GATT CCCD value.
                        int subscription = payload.Length switch
                        {
                            16 => 1,
                            17 => payload[16],
                            18 when payload[16] <= 1 && payload[17] == 1 => payload[16],
                            18 => BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(16)),
                            _ => -1
                        };
                        if (subscription is < 0 or > 3)
                        {
                            status = 2;
                            break;
                        }
                        if (id == 0x2ad2)
                            Volatile.Write(ref bikeDataEnabled, subscription);
                        if (id == 0x2a63)
                            Volatile.Write(ref cyclingPowerEnabled, subscription);
                        if (id == 0x2a5b)
                            Volatile.Write(ref cyclingSpeedCadenceEnabled, subscription);
                        if (id == 2)
                            Volatile.Write(ref shiftingDataEnabled, subscription);
                        if (id == 4)
                            shiftingResponsesEnabled = subscription != 0;
                        Console.WriteLine($"DIRCON {(isRemote ? "palettes" : "vélo")} | Abonnement {id:X4} : {subscription}");
                        if (clientAddress is not null && peerUpdates is not null)
                        {
                            string endpointName = isRemote ? RideRemoteProtocol.RemoteInstance : Name;
                            string pairKey = $"paired:{endpointName}:{clientAddress}:{id:X4}";
                            if (subscription == 0)
                                peerUpdates.Report(new BridgePeerUpdate(pairKey, string.Empty, string.Empty, Remove: true));
                            else
                            {
                                peerUpdates.Report(new BridgePeerUpdate(pairKey, PairedDeviceName(id, isRemote),
                                    $"Appairé, notifications actives ({subscription})", ApplicationConnected: true));
                                peerUpdates.Report(new BridgePeerUpdate($"application:{endpointName}:{clientAddress}",
                                    $"Application — {endpointName}", "Appairage de périphérique confirmé",
                                    ApplicationConnected: true));
                                if (!isRemote)
                                    peerUpdates.Report(new BridgePeerUpdate("physical-bike", string.Empty, string.Empty,
                                        ApplicationConnected: true));
                            }
                            if (id is 2 or 4)
                                peerUpdates.Report(new BridgePeerUpdate("bike-commands", "Commandes du Racer S",
                                    subscription == 0 ? "En attente de l’application" : $"Appairées via {endpointName}",
                                    HardwareOn: true, ApplicationConnected: subscription != 0));
                        }
                        response = Uuid(id);
                        break;
                    case 4 when id == 3 && payload.Length > 16:
                        ushort channel = shiftingResponsesEnabled ? (ushort)4 : (ushort)2;
                        bool canReply = shiftingResponsesEnabled || Volatile.Read(ref shiftingDataEnabled) > 0;
                        if (RideRemoteMessages.TryHandshake(payload.AsSpan(16), out var handshake))
                        {
                            Volatile.Write(ref zwift, RideRemoteMessages.UsesZwiftProfile(payload.AsSpan(16)));
                            if (!isRemote && bike.UseNetworkButtons)
                            {
                                if (zwift && buttonUpdates.IsCompleted)
                                    buttonUpdates = SendButtonsAsync();
                                bike.RelayTrainerButton = zwift ? Relay : null;
                            }
                            await SendAsync(type, sequence, 0, Uuid(id));
                            if (clientAddress is not null)
                            {
                                string endpointName = isRemote ? RideRemoteProtocol.RemoteInstance : Name;
                                peerUpdates?.Report(new BridgePeerUpdate(
                                    $"application:{endpointName}:{clientAddress}", $"Application — {endpointName}",
                                    $"Échange DIRCON confirmé depuis {clientAddress}", ApplicationConnected: true));
                                if (!isRemote)
                                    peerUpdates?.Report(new BridgePeerUpdate("physical-bike", string.Empty, string.Empty,
                                        ApplicationConnected: true));
                            }
                            if (canReply)
                            {
                                await SendAsync(6, 0, 0, [..Uuid(channel), ..handshake]);
                                Console.WriteLine($"DIRCON | RideOn {Convert.ToHexString(payload.AsSpan(22))} reçu, réponse {Convert.ToHexString(handshake)} sur {channel:X4}.");
                            }
                            else Console.WriteLine("DIRCON | RideOn reçu sans abonnement.");

                            continue;
                        }

                        if (payload.AsSpan(16) is [0x41, 8, 5] or [0, 8, 0x10])
                        {
                            await SendAsync(type, sequence, 0, Uuid(id));
                            if (canReply && payload[16] == 0)
                                await SendAsync(6, 0, 0, [..Uuid(channel), ..RideRemoteMessages.ClientServerConfiguration]);
                            continue;
                        }
                        if (zwift && payload[16] == 0)
                            Console.WriteLine($"DIRCON | Zwift GET {Convert.ToHexString(payload.AsSpan(16))}");
                        if (isRemote)
                        {
                            if (!RideRemoteProtocol.TryRespond(payload.AsSpan(16), out var reply))
                            {
                                status = 4;
                                break;
                            }
                            await SendAsync(type, sequence, 0, Uuid(id));
                            if (canReply && reply.Length > 0)
                                await SendAsync(6, 0, 0, [..Uuid(channel), ..reply]);
                            continue;
                        }
                        if (RideRemoteMessages.TryGetInformation(payload.AsSpan(16),
                            Volatile.Read(ref target).GearRatio, out var information, zwift))
                        {
                            if (zwift)
                                Console.WriteLine($"DIRCON | Réponse trainer {Convert.ToHexString(information)} sur {channel:X4}, abonné={canReply}");
                            await SendAsync(type, sequence, 0, Uuid(id));
                            if (canReply)
                                await SendAsync(6, 0, 0, [..Uuid(channel), ..information]);
                            continue;
                        }

                        if (payload.AsSpan(16).SequenceEqual(new byte[] { 0x41, 0x08, 0x02 }))
                        {
                            response = Uuid(id); // Client logging level has no effect on this bridge.
                            break;
                        }

                        if (!RideRemoteMessages.TryDecodeCommand(payload.AsSpan(16), out var command, out bool hasUnknownFields))
                        {
                            status = 5;
                            break;
                        }

                        if (hasUnknownFields)
                            LogUnknownFrame("Champ de contrôle virtuel inconnu", header, payload);

                        TrainerTarget currentTarget = Volatile.Read(ref target);
                        TrainerTarget shiftingTarget = currentTarget with
                        {
                            GearRatio = command.GearRatio ?? currentTarget.GearRatio,
                            Watts = command.Watts ?? (command.Grade.HasValue ? null : currentTarget.Watts),
                            Grade = command.Grade ?? currentTarget.Grade
                        };
                        Volatile.Write(ref target, shiftingTarget);
                        LogRouvyTarget(command.Watts, command.Grade, command.GearRatio);
                        await SendAsync(type, sequence, 0, Uuid(id));
                        if (zwift && canReply && !hasUnknownFields &&
                            RideRemoteMessages.TrySetResponse(payload.AsSpan(16), out var ack))
                            await SendAsync(6, 0, 0, [..Uuid(channel), ..ack]);
                        else if (canReply && command.GearRatio is not null)
                            await SendAsync(6, 0, 0, [..Uuid(channel), ..RideRemoteMessages.GearInformation(shiftingTarget.GearRatio)]);
                        continue;
                    case 4 when id == 0x2ad9 && payload.Length > 16:
                        await SendAsync(type, sequence, 0, Uuid(id));
                        byte opcode = payload[16];
                        int expected = opcode == 0x05 ? 3 : Ftms.ControlLength(opcode);
                        byte result = expected == 0 ? (byte)2 : payload.Length != 16 + expected ? (byte)3 : (byte)1;
                        if (opcode == 0x11 && result == 1)
                        {
                            int grade = BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(19));
                            Volatile.Write(ref target, Volatile.Read(ref target) with { Grade = grade, Watts = null });
                            LogRouvyTarget(grade: grade);
                        }
                        else if (opcode == 0x05 && result == 1)
                        {
                            int watts = BinaryPrimitives.ReadInt16LittleEndian(payload.AsSpan(17));
                            if (watts is < RacerSBike.MinimumWatts or > RacerSBike.MaximumWatts)
                            {
                                result = 3;
                                Console.WriteLine($"FTMS | Consigne ERG refusée : {watts} W, hors plage {RacerSBike.MinimumWatts}–{RacerSBike.MaximumWatts} W.");
                            }
                            else
                            {
                                Volatile.Write(ref target, Volatile.Read(ref target) with { Watts = watts });
                                LogRouvyTarget(watts: watts);
                            }
                        }
                        else if (result == 1 && opcode is 0x01 or 0x08)
                        {
                            Volatile.Write(ref target, new TrainerTarget());
                            lastReportedTarget = default;
                        }
                        if (expected == 0)
                            LogUnknownFrame($"Commande FTMS 0x{opcode:X2}", header, payload);
                        else if (payload.Length != 16 + expected)
                            LogUnknownFrame($"Longueur inattendue pour la commande FTMS 0x{opcode:X2}", header, payload);
                        await SendAsync(6, 0, 0, [..Uuid(id), 0x80, opcode, result]);
                        continue;
                    case 7 when payload.Length == 0:
                        // ROUVY can resume a known trainer using a keepalive without resubscribing.
                        if (Interlocked.CompareExchange(ref bikeDataEnabled, 1, -1) == -1)
                            Console.WriteLine("DIRCON | Reconnexion ROUVY : reprise de la télémétrie.");
                        break;
                    case 3 or 4 or 5:
                        status = 4;
                        break;
                    default:
                        status = 1;
                        break;
                }
                if (status != 0)
                    LogUnknownFrame($"Trame non reconnue ou invalide (statut {status})", header, payload);
                await SendAsync(type, sequence, status, response);
            }
        }
        finally
        {
            if (isRemote) bike.RelayNetworkButton = null;
            else bike.RelayTrainerButton = null;
            buttons.Writer.TryComplete();
            await session.CancelAsync();
            try { await Task.WhenAll(updates, buttonUpdates); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        async Task SendButtonsAsync()
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                    idle.CancelAfter(TimeSpan.FromSeconds(5));
                    uint mask;
                    try
                    {
                        mask = await buttons.Reader.ReadAsync(idle.Token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        if (Volatile.Read(ref zwift) && (Volatile.Read(ref shiftingDataEnabled) & 1) != 0)
                            await SendAsync(6, 0, 0, RideRemoteProtocol.DirconButtonPayload(0));
                        continue;
                    }
                    catch (System.Threading.Channels.ChannelClosedException)
                    {
                        break;
                    }
                    if ((Volatile.Read(ref shiftingDataEnabled) & 1) == 0)
                        continue;
                    await SendAsync(6, 0, 0, RideRemoteProtocol.DirconButtonPayload(mask));
                    await Task.Delay(45, token);
                    if ((Volatile.Read(ref shiftingDataEnabled) & 1) == 0)
                        continue;
                    await SendAsync(6, 0, 0, RideRemoteProtocol.DirconButtonPayload(0));
                    Console.WriteLine($"DIRCON | Palette {mask:X4} : appui et relâchement envoyés sur 0002.");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                buttons.Writer.TryComplete();
                Console.WriteLine($"DIRCON | Échec de transmission des palettes : {ex.Message}");
                await session.CancelAsync();
            }
        }

        static void LogUnknownFrame(string reason, byte[] header, byte[] payload)
        {
            Console.Error.WriteLine(
                $"*** TRAME DIRCON INCONNUE *** | {reason} | " +
                $"Type: {header[1]:X2} | Séq: {header[2]} | {Convert.ToHexString(header)} {Convert.ToHexString(payload)}");
        }

        void LogRouvyTarget(int? watts = null, int? grade = null, double? ratio = null)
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

        async Task SendUpdatesAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            bool? wasPedalling = null;
            while (await timer.WaitForNextTickAsync(token))
                if (Volatile.Read(ref bikeDataEnabled) > 0 || Volatile.Read(ref cyclingPowerEnabled) > 0 ||
                    Volatile.Read(ref shiftingDataEnabled) > 0)
                {
                    TrainerTarget current = Volatile.Read(ref target);
                    byte[] data;
                    int? targetWatts;
                    try
                    {
                        (data, targetWatts) = await bike.ReadAndApplyAsync(
                            current.Watts, current.Grade, current.GearRatio, token);
                    }
                    catch
                    {
                        session.Cancel();
                        throw;
                    }
                    int watts = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(6));
                    double rpm = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) / 2.0;
                    if (Volatile.Read(ref bikeDataEnabled) > 0)
                    {
                        await SendAsync(6, 0, 0, [..Uuid(0x2ad2), ..data]);
                        Volatile.Write(ref lastSentRpm, rpm);
                    }
                    if (Volatile.Read(ref cyclingPowerEnabled) > 0)
                        await SendAsync(6, 0, 0, [..Uuid(0x2a63), 0, 0, data[6], data[7]]);
                    if (Volatile.Read(ref cyclingSpeedCadenceEnabled) > 0)
                        await SendAsync(6, 0, 0, [..Uuid(0x2a5b), ..cadenceTracker.Encode(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)))]);
                    if (Volatile.Read(ref shiftingDataEnabled) > 0)
                    {
                        await SendAsync(6, 0, 0, [..Uuid(2), ..RideRemoteMessages.EncodeMeasurements(data, Volatile.Read(ref zwift))]);
                        Volatile.Write(ref lastSentRpm, Math.Truncate(rpm));
                    }
                    string targetText = targetWatts is int targetPower ? $"{targetPower} W" : "—";
                    measurements.Report($"Puissance envoyée au simulateur : {watts} W  |  Consigne Kettler : {targetText}  |  {rpm:0.#} tr/min");
                    bool pedalling = watts != 0 || rpm != 0;
                    if (wasPedalling != pedalling)
                    {
                        Console.WriteLine($"DIRCON | Mesures envoyées au simulateur : {watts} W, {rpm:0.#} tr/min.");
                        wasPedalling = pedalling;
                    }
                }
        }

        async Task SendAsync(byte type, byte sequence, byte status, byte[] payload)
        {
            byte[] frame = [1, type, sequence, status, 0, 0, ..payload];
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)payload.Length);
            await writeLock.WaitAsync(token);
            try
            {
                await stream.WriteAsync(frame, token);
            }
            finally { writeLock.Release(); }
        }
    }

    private static byte[] Uuid(ushort id) =>
        (id is >= 1 and <= 4 ? RideRemoteMessages.Uuid(id) : Ftms.Uuid(id)).ToByteArray(bigEndian: true);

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
}
