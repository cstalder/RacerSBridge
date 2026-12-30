using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

internal static class WindowsGatt
{
    internal static async Task RefreshAsync(InTheHand.Bluetooth.GattService service)
    {
        GattDeviceService nativeService = service;
        // An active device session does not guarantee that this service is open.
        var access = await nativeService.RequestAccessAsync();
        Console.WriteLine($"InTheHand | Service {service.Uuid}, access={access}.");
        if (access != Windows.Devices.Enumeration.DeviceAccessStatus.Allowed)
            throw new InvalidOperationException($"Windows denied access to GATT service {service.Uuid}: {access}.");

        var status = await nativeService.OpenAsync(GattSharingMode.SharedReadAndWrite);
        Console.WriteLine($"InTheHand | Service {service.Uuid}, shared open={status}.");
        if (status is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
            throw new InvalidOperationException($"Could not open GATT service {service.Uuid}: {status}.");

        var result = await nativeService.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
        string error = result.ProtocolError?.ToString("X2") ?? "none";
        Console.WriteLine($"InTheHand | Service {service.Uuid}, uncached read={result.Status}, ATT error={error}, characteristics={result.Characteristics?.Count ?? 0}.");
        if (result.Status != GattCommunicationStatus.Success)
            throw new InvalidOperationException($"GATT discovery failed for {service.Uuid}: {result.Status}.");
    }
}
