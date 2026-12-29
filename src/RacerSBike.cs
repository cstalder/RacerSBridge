using System.Buffers.Binary;
using BleApi.Discover.net.DataContracts;
using KettlerDevice = BleBridge.Net.InfoStaDev.BleDevice.BLEDevice;
using BleBridge.NET;
using BleBridge.NET.BleDevice;
using BleBridge.NET.BLEGattService;
using BleBridge.NET.BLEProfile;

internal sealed class RacerSBike(IBLEDevice device, KETTLERService service, bool write, TrainerIdentity identity) : IDisposable
{
    internal const int MinimumWatts = KettlerPowerTarget.MinimumWatts;
    internal const int MaximumWatts = KettlerPowerTarget.MaximumWatts;
    internal TrainerIdentity Identity => identity;

    private sealed record Measurement(double Value, long Timestamp)
    {
        public bool IsFresh => Environment.TickCount64 - Timestamp <= 3000;
    }

    private Measurement? powerNotification;
    private Measurement? cadenceNotification;
    private int? lastTarget;
    private readonly List<(IBLEGattCharacteristic Characteristic, BLEGattValueChangedEventHandler Handler)> subscriptions = [];

    internal static async Task<RacerSBike> ConnectAsync(BthLeDeviceInfo selectedDevice, bool write, CancellationToken token)
    {
        IBLEDevice? device = null;
        try
        {
            device = new KettlerDevice(selectedDevice);
            if (!await device.InitializeAsync())
                throw new InvalidOperationException("Initialisation BLE impossible.");

            var profile = KettlerRacerSProfile.FromDevice(device)
                ?? throw new InvalidOperationException("Service Kettler BLE introuvable.");
            var service = profile.KettlerService;
            await service.ConnectAsync();
            if (write && service.PowerCharacteristic?.IsWritable != true)
                throw new InvalidOperationException("Écriture de puissance indisponible.");

            if (write && !await service.SecuredCommandKettlerAsync(KETTLERSecuredCommands.EnableWriteOperations))
                throw new InvalidOperationException("La console a refusé l’activation des écritures.");

            int? initialTarget = null;
            token.ThrowIfCancellationRequested();
            if (service.PowerCharacteristic?.IsReadable == true)
            {
                try
                {
                    int reported = await service.PowerAsync();
                    if (reported is >= MinimumWatts and <= MaximumWatts)
                        initialTarget = reported;
                    else
                        Console.WriteLine($"Kettler | Consigne initiale renvoyée : {reported} W.");
                }
                catch (Exception error)
                {
                    Console.WriteLine($"Kettler | Lecture de la consigne initiale impossible : {error.Message}");
                }
            }

            Console.WriteLine(initialTarget is int target
                ? $"Kettler | Racer S connecté, consigne initiale {target} W."
                : "Kettler | Racer S connecté. Consigne initiale non disponible.");
            var identity = await TrainerIdentity.ReadAsync(profile.DeviceInformation, profile.CyclingPower, token);
            var bike = new RacerSBike(device, service, write, identity) { lastTarget = initialTarget };
            await bike.SubscribeAsync(service.ButtonsCharacteristic, "Boutons 1010",
                (_, _, _, value) => bike.HandleButtons(value));
            await bike.SubscribeAsync(service.GearShiftsCharacteristic, "Rapport 100C",
                (_, _, _, value) => Console.WriteLine(
                    $"Kettler | Rapport 100C RX {Convert.ToHexString(value)}."));
            bool powerSubscribed = await bike.SubscribeAsync(service.CurrentPowerCharacteristic, "Puissance",
                (_, _, _, value) =>
                {
                    if (value.Length >= 2)
                        Volatile.Write(ref bike.powerNotification,
                            new Measurement(KETTLERService.DecodeCurrentPower(value), Environment.TickCount64));
                });
            bool cadenceSubscribed = await bike.SubscribeAsync(service.RPMCharacteristic, "Cadence",
                (_, _, _, value) =>
                {
                    if (value.Length >= 2)
                        Volatile.Write(ref bike.cadenceNotification,
                            new Measurement(KETTLERService.DecodeCadence(value), Environment.TickCount64));
                });
            if ((!powerSubscribed && service.CurrentPowerCharacteristic?.IsReadable != true) ||
                (!cadenceSubscribed && service.RPMCharacteristic?.IsReadable != true))
            {
                bike.Dispose();
                device = null;
                throw new InvalidOperationException("Mesures de puissance ou de cadence indisponibles.");
            }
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
            throw new InvalidOperationException($"Connexion Racer S impossible : {exception.Message}", exception);
        }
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
                string reason = $"consigne de ROUVY : {requestedWatts} W";
                if (cadence <= 0)
                    reason += " ; vélo à l’arrêt, charge minimale";
                if (next != target)
                    reason += previous.HasValue
                        ? $" ; variation limitée à {KettlerPowerTarget.MaxStepWatts} W par mise à jour"
                        : " ; première consigne à la charge minimale";

                Console.WriteLine($"Kettler | {(write ? "Envoi" : "Simulation")} : {next} W ({reason}) ; cible {target} W, mesuré {power} W.");
            }
        }

        else if (gradeHundredths is int grade && gearRatio is double ratio)
        {
            var (target, next) = KettlerPowerTarget.CalculateRoute(grade, ratio, lastTarget);
            if (next != lastTarget && await TryApplyPowerAsync(next))
            {
                Console.WriteLine($"Kettler | {(write ? "Envoi" : "Simulation")} : {next} W " +
                    $"(pente {grade / 100.0:0.00} %, rapport {ratio:0.0000}) ; cible {target} W, mesuré {power} W.");
            }
        }

        byte[] data = [0x44, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)Math.Clamp(Math.Round(speedKmh * 100), 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)Math.Clamp(Math.Round(cadence * 2), 0, ushort.MaxValue));
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(6), (short)Math.Clamp(power, short.MinValue, short.MaxValue));
        return (data, lastTarget);
    }

    private async Task<bool> TryApplyPowerAsync(int watts)
    {
        if (write)
        {
            await service.SetPowerAsync(watts);
            if (service.HasWriteError)
            {
                Console.WriteLine($"Kettler | Échec BLE à {watts} W (0x{service.LastPowerWriteStatus:X8}). Consigne non confirmée, mesures maintenues.");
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

    private void HandleButtons(byte[] value)
    {
        var buttons = KETTLERService.DecodeButtons(value);
        uint mask = RideRemoteProtocol.ButtonMask(buttons.Left, buttons.Right);
        string action = mask == 0
            ? buttons.Reset ? "Remise à zéro" : buttons.PowerSteps != 0
                ? $"Console {buttons.PowerSteps:+0;-0}" : "Aucune palette active"
            : (buttons.Left != 0 ? "Gauche " : "Droite ") + (buttons.Left + buttons.Right > 0 ? "+" : "−");
        string detail;
        if (mask == 0)
            detail = "aucun envoi";
        else if (!write)
            detail = "lecture seule";
        else
        {
            Func<uint, bool>? relay = RelayOpenBikeControlButton ?? RelayTrainerButton ?? RelayNetworkButton;
            detail = relay?.Invoke(mask) == true
                ? ReferenceEquals(relay, RelayOpenBikeControlButton) ? "envoyé via OpenBikeControl" : "en file DIRCON"
                : "non transmis, vérifie la connexion des commandes";
        }
        Console.WriteLine($"Kettler | {action} — {detail}.");
    }

    private async Task<bool> SubscribeAsync(IBLEGattCharacteristic? characteristic, string label,
        BLEGattValueChangedEventHandler handler)
    {
        if (characteristic is null)
        {
            Console.WriteLine($"Kettler | {label} : caractéristique absente.");
            return false;
        }


        characteristic.Notification += handler;
        try
        {
            if (await characteristic.AddNotificationAsync())
            {
                subscriptions.Add((characteristic, handler));
                Console.WriteLine($"Kettler | {label} : abonnement accepté par le pilote.");
                return true;
            }
            Console.WriteLine($"Kettler | {label} : abonnement refusé ou notifications indisponibles.");
        }
        catch (Exception error)
        {
            Console.WriteLine($"Kettler | {label} : {error.Message}");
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
