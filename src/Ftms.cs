using System.Buffers.Binary;
using BleApi.NET;

internal static class Ftms
{
    // Fixed Indoor Bike Data layout produced by this bridge (flags 0x0044).
    private const int SpeedOffset = 2;
    private const int CadenceOffset = 4;
    private const int PowerOffset = 6;

    internal static byte[] EncodeIndoorBikeData(double speedKmh, double cadence, int power)
    {
        byte[] data = [0x44, 0, 0, 0, 0, 0, 0, 0];
        ushort speed = (ushort)Math.Clamp(Math.Round(speedKmh * 100), 0, ushort.MaxValue);
        ushort halfRpm = (ushort)Math.Clamp(Math.Round(cadence * 2), 0, ushort.MaxValue);
        short watts = (short)Math.Clamp(power, short.MinValue, short.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(SpeedOffset), speed);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(CadenceOffset), halfRpm);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(PowerOffset), watts);
        return data;
    }

    internal static int ReadPowerWatts(ReadOnlySpan<byte> data) =>
        (short)Helper.ShortFromBytes(data[PowerOffset..].ToArray());

    internal static double ReadCadenceRpm(ReadOnlySpan<byte> data) =>
        Helper.ShortFromBytes(data[CadenceOffset..].ToArray()) / 2.0;

    internal static ushort ReadSpeedHundredthsKmh(ReadOnlySpan<byte> data) =>
        Helper.ShortFromBytes(data[SpeedOffset..].ToArray());

    internal static byte[] ToCyclingPowerMeasurement(ReadOnlySpan<byte> data) =>
        [0, 0, data[PowerOffset], data[PowerOffset + 1]];

    // Cadence and power measurement, plus indoor bike simulation.
    internal static readonly byte[] Features = [0x02, 0x40, 0, 0, 0, 0x20, 0, 0];

    internal static Guid Uuid(ushort id) => Guid.Parse($"0000{id:x4}-0000-1000-8000-00805f9b34fb");

    internal static int ControlLength(byte opcode) => opcode switch
    {
        0x00 or 0x01 or 0x07 => 1, // Request control, reset, start/resume.
        0x08 => 2, // Stop/pause.
        0x11 => 7, // Indoor bike simulation parameters.
        _ => 0
    };
}
