using System.Text;
using BleBridge.NET.BLEGattService;

internal sealed class TrainerIdentity
{
    internal const ushort Service = 0x180a;
    internal const ushort SensorLocationId = 0x2a5d;
    internal byte? SensorLocation { get; private set; }

    private readonly Dictionary<ushort, string> values = new();

    internal IEnumerable<ushort> Characteristics => values.Keys;

    internal IEnumerable<KeyValuePair<string, string>> DisplayFields()
    {
        foreach (var (id, label) in new (ushort Id, string Label)[]
        {
            (0x2a29, "Fabricant"), (0x2a24, "Modèle"), (0x2a25, "N° de série"),
            (0x2a26, "Révision matérielle"), (0x2a27, "Firmware"), (0x2a28, "Logiciel")
        })
            if (values.TryGetValue(id, out var value))
                yield return new KeyValuePair<string, string>(label, value);
    }

    internal static async Task<TrainerIdentity> ReadAsync(DeviceInformationService? device, CyclingPowerService? power, CancellationToken token)
    {
        var identity = new TrainerIdentity();
        if (power is not null)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await power.ConnectAsync();
                if (power.SensorCharacteristic?.IsReadable == true &&
                    await power.SensorCharacteristic.GetValueAsync(true) is { Length: 1 } location)
                {
                    identity.SensorLocation = location[0];
                    Console.WriteLine($"Kettler | Emplacement du capteur lu : 0x{location[0]:X2}.");
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Console.WriteLine($"Kettler | Emplacement du capteur indisponible : {error.Message}");
            }
        }

        if (device is null)
            return identity;

        try
        {
            await device.ConnectAsync();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.WriteLine($"Kettler | Initialisation du service Device Information : {error.Message}");
        }

        ushort[] ids = [0x2a29, 0x2a24, 0x2a25, 0x2a26, 0x2a27, 0x2a28];
        foreach (ushort id in ids)
        {
            token.ThrowIfCancellationRequested();
            var characteristic = device.Characteristics.FirstOrDefault(item => item.CharacteristicUuid.ShortUuid == id);
            if (characteristic?.IsReadable != true)
                continue;
            try
            {
                var value = Encoding.UTF8.GetString(await characteristic.GetValueAsync(true)).TrimEnd('\0').Trim();
                if (value.Length > 0)
                    identity.values.Add(id, value);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Console.WriteLine($"Kettler | Information {id:X4} indisponible : {error.Message}");
            }
        }
        Console.WriteLine($"Kettler | Identité lue dans le service 180A : {identity.values.Count}/6 champs.");
        return identity;
    }

    internal bool TryRead(ushort id, out byte[] bytes)
    {
        if (values.TryGetValue(id, out var value))
        {
            bytes = Encoding.UTF8.GetBytes(value);
            return true;
        }

        bytes = [];
        return false;
    }
}
