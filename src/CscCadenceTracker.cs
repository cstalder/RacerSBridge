using System.Buffers.Binary;
using System.Diagnostics;

internal sealed class CscCadenceTracker
{
    private long lastTimestamp;
    private double fractionalRevolutions;
    private uint cumulativeRevolutions;
    private ushort lastCrankEventTime;

    internal byte[] Encode(ushort halfRpm)
    {
        long now = Stopwatch.GetTimestamp();
        double rpm = halfRpm / 2.0;
        if (rpm > 0)
        {
            if (lastTimestamp != 0)
            {
                double elapsedSeconds = (now - lastTimestamp) / (double)Stopwatch.Frequency;
                double revolutions = fractionalRevolutions + rpm * elapsedSeconds / 60.0;
                uint completed = (uint)Math.Floor(revolutions);
                fractionalRevolutions = revolutions - completed;
                cumulativeRevolutions += completed;
                lastCrankEventTime = unchecked((ushort)(lastCrankEventTime +
                    Math.Round(completed * 60.0 * 1024.0 / rpm)));
            }
            lastTimestamp = now;
        }
        else
        {
            lastTimestamp = 0;
            fractionalRevolutions = 0;
        }

        byte[] measurement = [0x02, 0, 0, 0, 0]; // Crank revolution data only.
        BinaryPrimitives.WriteUInt16LittleEndian(measurement.AsSpan(1), unchecked((ushort)cumulativeRevolutions));
        BinaryPrimitives.WriteUInt16LittleEndian(measurement.AsSpan(3), lastCrankEventTime);
        return measurement;
    }
}
