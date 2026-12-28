internal static class RideRemoteProtocol
{
    internal const string DeviceName = "Racer S Virtual";
    internal const string RemoteInstance = DeviceName + " Remote";
    internal const ushort Service = 0xfc82;
    internal const byte LeftController = 0x08;

    internal static uint ButtonMask(int left, int right) =>
        (left switch { 1 => 0x0100u, -1 => 0x0200u, _ => 0u }) |
        (right switch { 1 => 0x1000u, -1 => 0x2000u, _ => 0u });

    internal static byte[] EncodeButtons(uint pressed)
    {
        byte[] packet = [0x23, 0x08, 0, 0, 0, 0, 0];
        uint state = ~pressed;
        for (int index = 2; index < 6; index++)
        {
            packet[index] = (byte)((state & 0x7f) | 0x80);
            state >>= 7;
        }
        packet[6] = (byte)state;
        return packet;
    }

    internal static byte[] DirconButtonPayload(uint pressed) =>
        [..RideRemoteMessages.Uuid(2).ToByteArray(bigEndian: true), ..EncodeButtons(pressed)];

    internal static bool AllowsRequest(byte type, ushort id, int length) => type switch
    {
        1 or 7 => length == 0,
        2 => id == Service && length == 16 || id == TrainerIdentity.Service && length == 16,
        3 => id == 4 && length == 16 || id is 0x2a29 or 0x2a24 or 0x2a25 or 0x2a26 or 0x2a27 or 0x2a28 && length == 16,
        4 => id == 3 && length > 16,
        5 => id is 2 or 4 && length is >= 16 and <= 18,
        _ => false
    };

    internal static bool TryRespond(ReadOnlySpan<byte> command, out byte[] reply)
    {
        reply = [];
        if (command is [0, 8, 0])
            reply = Identity;
        else if (command is [0, 8, 0x80, 8])
        {
            // GET 0x0400: four digital shifters (0x3300), no analog inputs.
            reply = [0x3c, 0x08, 0x80, 0x08, 0x12, 0x05, 0x08, 0x80, 0x66, 0x10, 0x00];
        }
        else if (command is [0, 8, 0x80, 4])
        {
            // GET 0x0200: only the trainer can confirm a gear ratio.
            reply = [0x3c, 8, 0x80, 4, 0x12, 2, 0x0a, 0];
        }
        else if (command is [0, 8, 0x80, 0xe0, 3])
        {
            // GET 0xF000: both sides share one controller, no secondary unit.
            reply = [0x3c, 8, 0x80, 0xe0, 3, 0x12, 4, 8, 0, 0x10, 0];
        }
        else if (command is not [0x41, 8, 2])
            return false;
        return true;
    }

    internal static byte[] Identity =>
    [
        0x3c, 0x08, 0x00, 0x12, (byte)(DeviceName.Length + 6),
        0x0a, (byte)(DeviceName.Length + 4), 0x1a, (byte)DeviceName.Length,
        ..System.Text.Encoding.ASCII.GetBytes(DeviceName), 0x50, LeftController
    ];
}
