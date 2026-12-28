using System.Buffers.Binary;

internal static class RideRemoteMessages
{
    // GET 0x10: no optional data-change notifications enabled.
    internal static byte[] ClientServerConfiguration => [0x3c, 8, 0x10, 0x12, 2, 8, 0];

    internal static bool UsesZwiftProfile(ReadOnlySpan<byte> request) =>
        request.SequenceEqual("RideOn\u0002\u0004"u8);

    internal static bool TryHandshake(ReadOnlySpan<byte> request, out byte[] response)
    {
        response = [];
        if (!request.StartsWith("RideOn"u8))
            return false;
        var version = request[6..];
        if (version.IsEmpty)
            response = "RideOn"u8.ToArray();
        else if (version is [2, 1 or 4])
            response = "RideOn\u0002\u0001"u8.ToArray();
        return response.Length > 0;
    }

    internal static readonly Guid ServiceUuid = Uuid(1);

    internal readonly record struct Command(int? Watts, int? Grade, double? GearRatio);

    internal static Guid Uuid(ushort id) => Guid.Parse($"{id:x8}-19ca-4651-86e5-fa29dcdd09d1");

    // Trainer control messages carry protobuf fields for ERG, simulation and physical parameters.
    internal static bool TryDecodeCommand(ReadOnlySpan<byte> payload, out Command command) =>
        TryDecodeCommand(payload, out command, out _);

    internal static bool TryDecodeCommand(ReadOnlySpan<byte> payload, out Command command, out bool hasUnknownFields)
    {
        command = default;
        hasUnknownFields = false;
        if (!payload.IsEmpty && payload[0] == 0x3f)
            return TryDecodeExtendedCommand(payload[1..], out command, out hasUnknownFields);

        if (payload.IsEmpty || payload[0] != 0x04)
            return false;

        payload = payload[1..];
        int? watts = null;
        int? grade = null;
        double? ratio = null;
        while (!payload.IsEmpty)
        {
            if (!TryReadField(ref payload, out uint field, out uint value, out var nested))
                return false;

            if (field == 0x18)
            {
                if (value is < KettlerPowerTarget.MinimumWatts or > KettlerPowerTarget.MaximumWatts)
                    return false;
                watts = (int)value;
            }

            if (field is not (0x22 or 0x2a))
            {
                hasUnknownFields |= field != 0x18;
                continue;
            }

            while (!nested.IsEmpty)
            {
                if (!TryReadField(ref nested, out uint innerField, out uint inner, out _))
                    return false;
                if (innerField != 0x10)
                {
                    hasUnknownFields |= field == 0x22
                        ? innerField is not (0x08 or 0x18 or 0x20)
                        : innerField is not (0x20 or 0x28);
                    continue;
                }

                if (field == 0x22)
                {
                    int slope = (int)(inner >> 1) ^ -(int)(inner & 1);
                    if (slope is < short.MinValue or > short.MaxValue)
                        return false;
                    grade = slope;
                }
                else if (inner != 0)
                    ratio = inner / 10000.0;
            }
        }

        command = new Command(watts, grade, ratio);
        return true;
    }

    private static bool TryDecodeExtendedCommand(ReadOnlySpan<byte> payload, out Command command, out bool hasUnknownFields)
    {
        command = default;
        hasUnknownFields = false;
        if (!TryReadField(ref payload, out uint modeKey, out uint mode, out _) || modeKey != 0x08 || mode != 1 ||
            !TryReadField(ref payload, out uint sequenceKey, out _, out _) || sequenceKey != 0x10 ||
            !TryReadField(ref payload, out uint targetKey, out _, out var target) || targetKey != 0x22 ||
            !payload.IsEmpty || target.IsEmpty)
            return false;

        int? watts = null;
        int? grade = null;
        double? ratio = null;
        while (!target.IsEmpty)
        {
            if (!TryReadField(ref target, out uint key, out uint value, out _))
                return false;

            switch (key)
            {
                case 0x10:
                    if (value is < KettlerPowerTarget.MinimumWatts or > KettlerPowerTarget.MaximumWatts)
                        return false;
                    watts = (int)value;
                    break;
                case 0x28:
                    int slope = (int)(value >> 1) ^ -(int)(value & 1);
                    if (slope is < short.MinValue or > short.MaxValue)
                        return false;
                    grade = slope;
                    break;
                case 0x38:
                    if (value != 0)
                        ratio = value / 10000.0;
                    break;
                case 0x20 or 0x40 or 0x50 or 0x58 or 0x60:
                    break;
                default:
                    hasUnknownFields = true;
                    break;
            }
        }

        command = new Command(watts, grade, ratio);
        return true;
    }

    internal static bool TryGetInformation(ReadOnlySpan<byte> payload, double? ratio, out byte[] response, bool zwift = false)
    {
        response = [];
        if (payload.Length < 2 || payload[0] != 0)
            return false;

        payload = payload[1..];
        if (!TryReadField(ref payload, out uint key, out uint id, out _) || key != 8 || !payload.IsEmpty)
            return false;

        switch (id)
        {
            case 0:
                var device = new List<byte>();
                AddMeasurement(device, 0x08, zwift ? 0x201u : 0x200u);
                if (!zwift)
                {
                    AddBytes(device, 0x12, [1, 0, 0, 0]);
                    AddBytes(device, 0x1a, "Racer S Bridge"u8);
                    AddBytes(device, 0x32, "01234"u8);
                    AddBytes(device, 0x3a, "1"u8);
                }
                // Zwift accepts the minimal page with protocol version and capabilities.
                AddBytes(device, 0x42, [0x08, 1, 0x10, 20]);
                if (zwift)
                    AddBytes(device, 0x42, [0x08, 2, 0x10, 0]);
                response = EncodeInformation(id, device.ToArray());
                return true;
            case 771 when zwift:
                // Virtual controller: always powered, idle charging, no battery countdown.
                response = [0x3c, 0x08, 0x83, 0x06, 0x12, 0x08, 0x08, 0, 0x10, 100, 0x18, 0, 0x20, 0];
                return true;
            case 1024 when zwift:
                return RideRemoteProtocol.TryRespond([0, 8, 0x80, 8], out response);
            case 512:
            case 520:
                response = EncodeGearInformation(id, ratio);
                return true;
            default:
                return false;
        }
    }

    internal static byte[] GearInformation(double? ratio) => EncodeGearInformation(520, ratio);

    private static byte[] EncodeGearInformation(uint id, double? ratio)
    {
        var data = new List<byte>(4);
        AddMeasurement(data, 0x40, (uint)Math.Round((ratio ?? 3.0) * 10000));
        return EncodeInformation(id, data.ToArray());
    }

    private static byte[] EncodeInformation(uint id, ReadOnlySpan<byte> content)
    {
        var inner = new List<byte>();
        AddBytes(inner, 0x0a, content);
        var response = new List<byte> { 0x3c };
        AddMeasurement(response, 0x08, id);
        AddBytes(response, 0x12, inner.ToArray());
        return response.ToArray();
    }

    private static void AddBytes(List<byte> buffer, byte field, ReadOnlySpan<byte> value)
    {
        AddMeasurement(buffer, field, (uint)value.Length);
        foreach (byte item in value)
            buffer.Add(item);
    }

    // A SET response confirms the decoded simulation parameters, not the physical brake.
    internal static bool TrySetResponse(ReadOnlySpan<byte> request, out byte[] response)
    {
        response = [];
        if (request.IsEmpty || request[0] != 0x3f)
            return false;
        request = request[1..];
        if (!TryReadField(ref request, out var key, out var mode, out _) || key != 8 || mode != 1 ||
            !TryReadField(ref request, out key, out var id, out _) || key != 16 ||
            !TryReadField(ref request, out key, out _, out var parameters) || key != 0x22 ||
            parameters.IsEmpty || !request.IsEmpty)
            return false;
        var data = new List<byte> { 0x40, 8, 0 };
        AddMeasurement(data, 0x10, id);
        var accepted = new List<byte>();
        AddBytes(accepted, 0x12, parameters);
        AddBytes(data, 0x1a, accepted.ToArray());
        response = data.ToArray();
        return true;
    }

    internal static byte[] EncodeMeasurements(ReadOnlySpan<byte> ftmsData, bool zwift = false)
    {
        // Field order is measured power, cadence and speed in centimetres per second.
        var result = new List<byte>(12) { 0x03 };
        uint power = (uint)Math.Max(0, (int)BinaryPrimitives.ReadInt16LittleEndian(ftmsData[6..]));
        uint speed = (uint)Math.Round(BinaryPrimitives.ReadUInt16LittleEndian(ftmsData[2..]) / 3.6);
        AddMeasurement(result, 0x08, power);
        AddMeasurement(result, 0x10, (uint)(BinaryPrimitives.ReadUInt16LittleEndian(ftmsData[4..]) / 2));
        AddMeasurement(result, 0x18, speed);
        if (zwift)
        {
            // One sample per reporting interval. Use the same estimated speed for the wheel.
            AddMeasurement(result, 0x20, power);
            AddMeasurement(result, 0x28, speed);
        }
        return result.ToArray();
    }

    private static void AddMeasurement(List<byte> buffer, byte field, uint value)
    {
        buffer.Add(field);
        while (value > 0x7f)
        {
            buffer.Add((byte)((value & 0x7f) | 0x80));
            value >>= 7;
        }
        buffer.Add((byte)value);
    }

    private static bool TryReadField(ref ReadOnlySpan<byte> input, out uint key, out uint value,
        out ReadOnlySpan<byte> nested)
    {
        value = 0;
        nested = default;
        if (!TryReadVarint(ref input, out key) || key < 8)
            return false;

        int length;
        switch (key & 7)
        {
            case 0:
                return TryReadVarint(ref input, out value);
            case 1:
                length = 8;
                break;
            case 2:
                if (!TryReadVarint(ref input, out uint count) || count > input.Length)
                    return false;
                length = (int)count;
                break;
            case 5:
                length = 4;
                break;
            default:
                return false;
        }
        if (length > input.Length)
            return false;

        nested = input[..length];
        input = input[length..];
        return true;
    }

    private static bool TryReadVarint(ref ReadOnlySpan<byte> input, out uint value)
    {
        value = 0;
        for (int shift = 0; shift < 35 && !input.IsEmpty; shift += 7)
        {
            byte next = input[0];
            input = input[1..];
            if (shift == 28 && next > 0x0f)
                return false;
            value |= (uint)(next & 0x7f) << shift;
            if ((next & 0x80) == 0)
                return true;
        }

        return false;
    }
}
