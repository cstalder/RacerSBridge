internal static class Ftms
{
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
