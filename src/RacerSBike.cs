using BleBridge.NET;
using BleBridge.NET.BleDevice;
using BleBridge.NET.BLEGattService;
using BleBridge.NET.BLEProfile;

internal sealed class RacerSBike(IBLEDevice device, KETTLERService service, bool write, TrainerIdentity identity) : IDisposable
{
    internal const int MinimumWatts = KettlerPowerTarget.MinimumWatts;
    internal const int MaximumWatts = KettlerPowerTarget.MaximumWatts;
    internal TrainerIdentity Identity => identity;
    internal byte[]? CscFeature { get; private set; }

    private sealed record Measurement(double Value, long Timestamp)
    {
        public bool IsFresh => Environment.TickCount64 - Timestamp <= 3000;
    }

    private Measurement? powerNotification;
    private Measurement? cadenceNotification;
    private int? lastTarget;
    private readonly List<(IBLEGattCharacteristic Characteristic, BLEGattValueChangedEventHandler Handler)> subscriptions = [];

    internal static async Task<RacerSBike> ConnectAsync(IBLEDevice selectedDevice, bool write, CancellationToken token)
    {
        IBLEDevice? device = selectedDevice;
        try
        {
            if (!await device.InitializeAsync())
                throw new InvalidOperationException("Could not initialize BLE.");

            var profile = KettlerRacerSProfile.FromDevice(device)
                ?? throw new InvalidOperationException("Kettler BLE service not found.");
            var service = profile.KettlerService;
            await service.ConnectAsync();

            var powerTarget = service.PowerCharacteristic;
            if (powerTarget is null)
            {
                var ids = service.Characteristics.Select(item => item.CharacteristicUuid.LongUuid);
                Console.WriteLine($"Kettler | Power target 100E missing. Connected={await device.IsConnectedAsync()}, service={KETTLERService.CharacteristicUuid}, characteristics={service.Characteristics.Count}.");
                if (service.Characteristics.Count > 0)
                    Console.WriteLine($"Kettler | Characteristic UUIDs: {string.Join(", ", ids)}.");
                if (write)
                    throw new InvalidOperationException("Power target characteristic 100E was not found.");
            }
            else
            {
                Console.WriteLine($"Kettler | Power target 100E found. Read={powerTarget.IsReadable}, write with response={powerTarget.IsWritable}, without response={powerTarget.IsWritableWithoutResponse}.");
                if (write && !powerTarget.IsWritable && !powerTarget.IsWritableWithoutResponse)
                    throw new InvalidOperationException("Power target 100E does not advertise a supported write mode.");
            }

            if (write && !await service.SecuredCommandKettlerAsync(KETTLERSecuredCommands.EnableWriteOperations))
                throw new InvalidOperationException("The console refused to enable writes.");

            token.ThrowIfCancellationRequested();
            int? initialTarget = await ReadInitialTargetAsync(service);

            Console.WriteLine(initialTarget is int target
                ? $"Kettler | Racer S connected, initial target {target} W."
                : "Kettler | Racer S connected. Initial target unavailable.");
            var identity = await TrainerIdentity.ReadAsync(profile.DeviceInformation, profile.CyclingPower, token);
            var bike = new RacerSBike(device, service, write, identity) { lastTarget = initialTarget };
            if (!await bike.SubscribeToKettlerAsync())
            {
                bike.Dispose();
                device = null;
                throw new InvalidOperationException("Power or cadence measurements unavailable.");
            }
            await bike.SubscribeToCscAsync(profile.CyclingSpeedAndCadence);
            return bike;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            device?.Dispose();
            throw;
        }
        catch (Exception exception)
        {
            device?.Dispose();
            throw new InvalidOperationException($"Could not connect to Racer S: {exception.Message}", exception);
        }
    }

    private static async Task<int?> ReadInitialTargetAsync(KETTLERService service)
    {
        if (service.PowerCharacteristic?.IsReadable != true)
            return null;

        try
        {
            int watts = await service.PowerAsync();
            if (watts is >= MinimumWatts and <= MaximumWatts)
                return watts;

            Console.WriteLine($"Kettler | Initial target resent: {watts} W.");
        }
        catch (Exception error)
        {
            Console.WriteLine($"Kettler | Could not read the initial target: {error.Message}");
        }
        return null;
    }

    private async Task<bool> SubscribeToKettlerAsync()
    {
        await SubscribeAsync(service.ButtonsCharacteristic, "Buttons 1010",
            (_, _, _, value) => HandleButtons(value));
        await SubscribeAsync(service.GearShiftsCharacteristic, "Gear 100C",
            (_, _, _, value) => Console.WriteLine(
                $"Kettler | Gear 100C RX {Convert.ToHexString(value)}."));
        bool powerSubscribed = await SubscribeAsync(service.CurrentPowerCharacteristic, "Power",
            (_, _, _, value) =>
            {
                if (value.Length >= 2)
                    Volatile.Write(ref powerNotification,
                        new Measurement(KETTLERService.DecodeCurrentPower(value), Environment.TickCount64));
            });
        bool cadenceSubscribed = await SubscribeAsync(service.RPMCharacteristic, "Cadence",
            (_, _, _, value) =>
            {
                if (value.Length >= 2)
                    Volatile.Write(ref cadenceNotification,
                        new Measurement(KETTLERService.DecodeCadence(value), Environment.TickCount64));
            });

        bool hasPower = powerSubscribed || service.CurrentPowerCharacteristic?.IsReadable == true;
        bool hasCadence = cadenceSubscribed || service.RPMCharacteristic?.IsReadable == true;
        return hasPower && hasCadence;
    }

    private async Task SubscribeToCscAsync(CyclingSpeedAndCadenceService? csc)
    {
        if (csc is null)
        {
            Console.WriteLine("Kettler | CSC service not found.");
            return;
        }

        try
        {
            await csc.ConnectAsync();
            var feature = csc.Characteristics.FirstOrDefault(item => item.CharacteristicUuid.ShortUuid == 0x2a5c);
            if (feature?.IsReadable == true)
                CscFeature = await feature.GetValueAsync(true);

            if (CscFeature is { Length: 2 })
                Console.WriteLine($"Kettler | CSC features: {Convert.ToHexString(CscFeature)}.");
            else
                Console.WriteLine("Kettler | CSC features unavailable.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.WriteLine($"Kettler | Could not initialize CSC: {error.Message}");
        }

        // The bike can still send measurements if reading its feature flags failed.
        await SubscribeAsync(csc.CscMeasurementharacteristic, "CSC Measurement 2A5B",
            (_, _, _, value) => CscMeasurementReceived?.Invoke(value.ToArray()));
    }

    internal async Task<(byte[] Data, int? TargetWatts)> ReadAndApplyAsync(int? targetWatts, int? gradeHundredths, double? gearRatio, CancellationToken token)
    {
        var recentPower = Volatile.Read(ref powerNotification);
        var recentCadence = Volatile.Read(ref cadenceNotification);
        int power = recentPower is { IsFresh: true } ? (int)recentPower.Value : await service.CurrentPowerAsync();
        double cadence = recentCadence is { IsFresh: true } ? recentCadence.Value : await service.RPMAsync();
        double speedKmh = KettlerPowerTarget.EstimateSpeedKmh(cadence);

        token.ThrowIfCancellationRequested();
        if (targetWatts is int requestedWatts)
        {
            int? previous = lastTarget;
            var (target, next) = KettlerPowerTarget.Calculate(requestedWatts, cadence, previous);
            if (next != lastTarget && await TryApplyPowerAsync(next))
            {
                string reason = $"ROUVY target: {requestedWatts} W";
                if (cadence <= 0)
                    reason += ", bike stopped, minimum load";
                if (next != target)
                    reason += previous.HasValue
                        ? $", change limited to {KettlerPowerTarget.MaxStepWatts} W per update"
                        : ", initial target set to minimum load";

                Console.WriteLine($"Kettler | {(write ? "Sending" : "Simulation")}: {next} W ({reason}), target {target} W, measured {power} W.");
            }
        }

        else if (gradeHundredths is int grade && gearRatio is double ratio)
        {
            var (target, next) = KettlerPowerTarget.CalculateRoute(grade, ratio, lastTarget);
            if (next != lastTarget && await TryApplyPowerAsync(next))
            {
                Console.WriteLine($"Kettler | {(write ? "Sending" : "Simulation")}: {next} W " +
                    $"(grade {grade / 100.0:0.00} %, gear ratio {ratio:0.0000}), target {target} W, measured {power} W.");
            }
        }

        byte[] data = Ftms.EncodeIndoorBikeData(speedKmh, cadence, power);
        return (data, lastTarget);
    }

    private async Task<bool> TryApplyPowerAsync(int watts)
    {
        if (write)
        {
            await service.SetPowerAsync(watts);
            if (service.HasWriteError)
            {
                Console.WriteLine($"Kettler | BLE write failed at {watts} W (0x{service.LastPowerWriteStatus:X8}). Target unconfirmed, measurements will continue.");
                return false;
            }
        }
        lastTarget = watts;
        return true;
    }

    internal bool UseNetworkButtons => write;
    internal volatile Func<uint, bool>? RelayNetworkButton;
    internal volatile Func<uint, bool>? RelayTrainerButton;
    internal volatile Func<uint, bool>? RelayOpenBikeControlButton;
    internal event Action<byte[]>? CscMeasurementReceived;

    private void HandleButtons(byte[] value)
    {
        var buttons = KETTLERService.DecodeButtons(value);
        uint mask = RideRemoteProtocol.ButtonMask(buttons.Left, buttons.Right);
        string detail;
        string action;
        if (mask == 0)
        {
            if (buttons.Reset)
                action = "Reset";
            else if (buttons.PowerSteps != 0)
                action = $"Console {buttons.PowerSteps:+0;-0}";
            else
                action = "No active paddle";
            detail = "nothing sent";
        }
        else if (!write)
        {
            action = DescribePaddle(buttons);
            detail = "read-only";
        }
        else
        {
            action = DescribePaddle(buttons);
            Func<uint, bool>? relay = RelayOpenBikeControlButton ?? RelayTrainerButton ?? RelayNetworkButton;
            if (relay?.Invoke(mask) == true)
                detail = ReferenceEquals(relay, RelayOpenBikeControlButton)
                    ? "sent via OpenBikeControl"
                    : "queued for DIRCON";
            else
                detail = "not sent, check the controller connection";
        }
        Console.WriteLine($"Kettler | {action} — {detail}.");
    }

    private static string DescribePaddle((int PowerSteps, bool Reset, int Left, int Right) buttons)
    {
        string side = buttons.Left != 0 ? "Left " : "Right ";
        string direction = buttons.Left + buttons.Right > 0 ? "+" : "−";
        return side + direction;
    }

    private async Task<bool> SubscribeAsync(IBLEGattCharacteristic? characteristic, string label,
        BLEGattValueChangedEventHandler handler)
    {
        if (characteristic is null)
        {
            Console.WriteLine($"Kettler | {label}: characteristic not found.");
            return false;
        }


        characteristic.Notification += handler;
        try
        {
            if (await characteristic.AddNotificationAsync())
            {
                subscriptions.Add((characteristic, handler));
                Console.WriteLine($"Kettler | {label}: subscription accepted by the driver.");
                return true;
            }
            Console.WriteLine($"Kettler | {label}: subscription rejected or notifications unavailable.");
        }
        catch (Exception error)
        {
            Console.WriteLine($"Kettler | {label}: {error.Message}");
        }
        characteristic.Notification -= handler;
        return false;
    }

    public void Dispose()
    {
        foreach (var (characteristic, handler) in subscriptions)
            characteristic.Notification -= handler;
        device.Dispose();
    }
}
