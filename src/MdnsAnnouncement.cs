using System.Buffers.Binary;
using System.Net;
using System.Text;

/// <summary>Encodes the IPv4 service announcements shared by DIRCON and OpenBikeControl.</summary>
internal static class MdnsAnnouncement
{
    internal static byte[] Build(string service, string instance, string host, IPAddress address,
        ushort port, params string[] properties)
    {
        // SRV priority and weight are zero. The port follows in network byte order.
        byte[] target = [0, 0, 0, 0, 0, 0, .. DnsName(host)];
        BinaryPrimitives.WriteUInt16BigEndian(target.AsSpan(4), port);
        byte[] txt = properties.SelectMany(LengthPrefixedUtf8).ToArray();

        // One PTR answer followed by three additional records (SRV, TXT and A).
        return [
            0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 3,
            .. Record(service, 12, false, DnsName(instance)),
            .. Record(instance, 33, true, target),
            .. Record(instance, 16, true, txt),
            .. Record(host, 1, true, address.GetAddressBytes())
        ];
    }

    internal static byte[] DnsName(string name) => [.. name.Split('.').SelectMany(LengthPrefixedUtf8), 0];

    private static byte[] LengthPrefixedUtf8(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        return [checked((byte)bytes.Length), .. bytes];
    }

    private static byte[] Record(string name, byte type, bool flush, byte[] value) =>
        [.. DnsName(name), 0, type, flush ? (byte)0x80 : (byte)0, 1, 0, 0, 0, 15,
            (byte)(value.Length >> 8), (byte)value.Length, .. value];
}
