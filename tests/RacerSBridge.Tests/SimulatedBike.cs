// The test assembly links the DIRCON server without the Windows BLE driver.
internal sealed class RacerSBike
{
    internal const int MinimumWatts = KettlerPowerTarget.MinimumWatts;
    internal const int MaximumWatts = KettlerPowerTarget.MaximumWatts;
    internal TrainerIdentity Identity { get; } = new();
    internal bool UseNetworkButtons => true;
    internal volatile Func<uint, bool>? RelayTrainerButton;
    internal volatile Func<uint, bool>? RelayNetworkButton;
    internal volatile Func<uint, bool>? RelayOpenBikeControlButton;
    internal byte[]? CscFeature { get; } = [0x03, 0x00];
    internal event Action<byte[]>? CscMeasurementReceived;

    internal void PublishCscMeasurement(byte[] value) => CscMeasurementReceived?.Invoke(value);

    internal Task<(byte[] Data, int? TargetWatts)> ReadAndApplyAsync(
        int? watts, int? grade, double? ratio, CancellationToken token)
    {
        byte[] data = [0x44, 0, 0x68, 1, 160, 0, 100, 0];
        return Task.FromResult((data, watts));
    }
}

internal sealed class TrainerIdentity
{
    internal const ushort Service = 0x180a;
    internal const ushort SensorLocationId = 0x2a5d;
    internal byte? SensorLocation => null;
    internal IEnumerable<ushort> Characteristics => [];
    internal bool TryRead(ushort id, out byte[] value)
    {
        value = [];
        return false;
    }
}
