using System.Buffers.Binary;

/// <summary>Describes the services and readable characteristics exposed over DIRCON.</summary>
internal static class DirconGatt
{
    internal const int UuidLength = 16;
    private const byte Read = 1;
    private const byte Write = 2;
    private const byte Notify = 4;

    internal static byte[] Uuid(ushort id)
    {
        Guid uuid = id is >= 1 and <= 4 ? RideRemoteMessages.Uuid(id) : Ftms.Uuid(id);
        return uuid.ToByteArray(bigEndian: true);
    }

    internal static ushort ReadId(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < UuidLength)
            return 0;

        ushort id = BinaryPrimitives.ReadUInt16BigEndian(payload[2..]);
        if (!payload[..UuidLength].SequenceEqual(Uuid(id)))
            return 0;

        return id;
    }

    internal static byte[] ListServices(RacerSBike bike, bool isRemote)
    {
        var services = new List<byte>();
        if (isRemote)
        {
            services.AddRange(Uuid(RideRemoteProtocol.Service));
        }
        else
        {
            services.AddRange(Uuid(0x1826)); // FTMS
            services.AddRange(Uuid(0x1818)); // Cycling Power
            services.AddRange(Uuid(0x1816)); // CSC
            services.AddRange(Uuid(1));      // RideOn trainer
        }

        if (bike.Identity.Characteristics.Any())
            services.AddRange(Uuid(TrainerIdentity.Service));
        if (!isRemote && bike.UseNetworkButtons)
            services.AddRange(Uuid(RideRemoteProtocol.Service));

        return services.ToArray();
    }

    internal static byte[]? DescribeService(ushort id, RacerSBike bike, bool isRemote)
    {
        switch (id)
        {
            case RideRemoteProtocol.Service when bike.UseNetworkButtons:
                byte responseMode = isRemote ? (byte)9 : Notify;
                return [..Uuid(id), ..Uuid(3), Write, ..Uuid(2), Notify, ..Uuid(4), responseMode];

            case TrainerIdentity.Service when bike.Identity.Characteristics.Any():
                return DescribeIdentity(bike.Identity);

            case 0x1826:
                return [..Uuid(id), ..Uuid(0x2acc), Read, ..Uuid(0x2ad2), Notify,
                    ..Uuid(0x2ad9), Write | Notify, ..Uuid(0x2ada), Notify, ..Uuid(0x2ad8), Read];

            case 0x1818:
                byte[] power = [..Uuid(id), ..Uuid(0x2a63), Notify, ..Uuid(0x2a65), Read];
                return AppendSensorLocation(power, bike.Identity);

            case 0x1816:
                byte[] csc = [..Uuid(id), ..Uuid(0x2a5b), Notify];
                if (bike.CscFeature is { Length: 2 })
                    csc = [..csc, ..Uuid(0x2a5c), Read];
                return AppendSensorLocation(csc, bike.Identity);

            case 1:
                Console.WriteLine("DIRCON | Découverte du service trainer 0001.");
                return [..Uuid(id), ..Uuid(3), Write, ..Uuid(2), Notify, ..Uuid(4), Notify];

            default:
                return null;
        }
    }

    private static byte[] DescribeIdentity(TrainerIdentity identity)
    {
        var description = new List<byte>(Uuid(TrainerIdentity.Service));
        foreach (ushort id in identity.Characteristics)
        {
            description.AddRange(Uuid(id));
            description.Add(Read);
        }
        return description.ToArray();
    }

    private static byte[] AppendSensorLocation(byte[] description, TrainerIdentity identity)
    {
        if (!identity.SensorLocation.HasValue)
            return description;

        return [..description, ..Uuid(TrainerIdentity.SensorLocationId), Read];
    }

    internal static byte[]? ReadCharacteristic(ushort id, RacerSBike bike, bool isRemote)
    {
        if (isRemote && id == 4)
            return RideRemoteProtocol.Identity;

        if (bike.Identity.TryRead(id, out var value))
            return value;

        switch (id)
        {
            case TrainerIdentity.SensorLocationId when bike.Identity.SensorLocation is byte location:
                return [location];
            case 0x2acc:
                byte[] features = [..Ftms.Features];
                features[4] |= 0x08; // FTMS target power setting supported.
                return features;
            case 0x2a65:
                return [0, 0, 0, 0];
            case 0x2a5c when bike.CscFeature is { Length: 2 } cscFeature:
                return cscFeature;
            case 0x2ad8:
                byte[] range = [0, 0, 0, 0, 1, 0]; // Minimum, maximum and step in watts.
                BinaryPrimitives.WriteInt16LittleEndian(range, RacerSBike.MinimumWatts);
                BinaryPrimitives.WriteInt16LittleEndian(range.AsSpan(2), RacerSBike.MaximumWatts);
                return range;
            default:
                return null;
        }
    }
}
