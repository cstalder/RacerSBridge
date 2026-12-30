using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;

internal static class WindowsGatt
{
    internal static async Task RefreshAsync(InTheHand.Bluetooth.GattService service)
    {
        GattDeviceService nativeService = service;
        var access = await nativeService.RequestAccessAsync();
        Console.WriteLine($"InTheHand | Service {service.Uuid}, access={access}.");
        if (access != DeviceAccessStatus.Allowed)
            throw new InvalidOperationException($"Windows denied access to GATT service {service.Uuid}: {access}.");

        var openStatus = await nativeService.OpenAsync(GattSharingMode.SharedReadAndWrite);
        Console.WriteLine($"InTheHand | Service {service.Uuid}, shared open={openStatus}.");
        if (openStatus is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
            throw new InvalidOperationException($"Could not open GATT service {service.Uuid}: {openStatus}.");

        var result = await nativeService.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
        string error = result.ProtocolError?.ToString("X2") ?? "none";
        Console.WriteLine($"InTheHand | Service {service.Uuid}, uncached read={result.Status}, ATT error={error}, characteristics={result.Characteristics?.Count ?? 0}.");
        if (result.Status != GattCommunicationStatus.Success)
            throw new InvalidOperationException($"GATT discovery failed for {service.Uuid}: {result.Status}.");
    }

    internal static async Task PrepareServiceAsync(Guid serviceId)
    {
        using var nativeService = await GattDeviceService.FromIdAsync(serviceId.ToString("B"))
            ?? throw new InvalidOperationException($"Windows did not open GATT service {serviceId}.");

        var access = await nativeService.RequestAccessAsync();
        Console.WriteLine($"Plugin.BLE | Service {serviceId}, access={access}.");
        if (access != Windows.Devices.Enumeration.DeviceAccessStatus.Allowed)
            throw new InvalidOperationException($"Windows denied access to GATT service {serviceId}: {access}.");

        var status = await nativeService.OpenAsync(GattSharingMode.SharedReadAndWrite);
        Console.WriteLine($"Plugin.BLE | Service {serviceId}, shared open={status}.");
        if (status is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
            throw new InvalidOperationException($"Could not open GATT service {serviceId}: {status}.");

        var result = await nativeService.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
        string error = result.ProtocolError?.ToString("X2") ?? "none";
        Console.WriteLine($"Plugin.BLE | Service {serviceId}, uncached read={result.Status}, ATT error={error}, characteristics={result.Characteristics?.Count ?? 0}.");
        if (result.Status != GattCommunicationStatus.Success)
            throw new InvalidOperationException($"GATT discovery failed for {serviceId}: {result.Status}.");
    }
}
