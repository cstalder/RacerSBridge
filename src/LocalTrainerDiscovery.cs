using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

internal sealed class LocalTrainerDiscovery : IDisposable
{
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    private const string Service = "_wahoo-fitness-tnp._tcp.local";
    private readonly UdpClient udp;
    private readonly byte[] announcement;
    private readonly bool isRemote;

    internal LocalTrainerDiscovery(string name, ushort port, bool remote = false)
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
            .Select(nic => nic.GetIPProperties())
            .Where(properties => properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Select(entry => entry.Address)
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new InvalidOperationException("Aucune interface IPv4 avec passerelle réseau active.");

        isRemote = remote;
        announcement = BuildAnnouncement(name, port, address, remote);
        udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            Configure(address);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
        Console.WriteLine($"mDNS | {name} sur {address}, port TCP {port}");
    }

    internal static byte[] BuildAnnouncement(string name, ushort port, IPAddress address, bool remote)
    {
        string instance = $"{name}.{Service}";
        string host = remote ? "racer-s-remote.local" : "ftms-simulator.local";
        byte[] portBytes = new byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes.AsSpan(4), port);
        byte[] txt = remote
            ? [.. Label("ble-service-uuids=0xFC82"), .. Label("manufacturer-data=4A0908FC82"),
               .. Label("serial-number=01235"), .. Label("mac-address=02:00:00:18:FC:82")]
            : [.. Label($"ble-service-uuids=0x1826,{VirtualShifting.ServiceUuid}"),
               .. Label("serial-number=01234"), .. Label("mac-address=02:00:00:18:26:01")];
        return [
            0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 3,
            .. Record(Service, 12, false, DnsName(instance)),
            .. Record(instance, 33, true, [.. portBytes, .. DnsName(host)]),
            .. Record(instance, 16, true, txt),
            .. Record(host, 1, true, address.GetAddressBytes())
        ];
    }

    private void Configure(IPAddress address)
    {
        udp.ExclusiveAddressUse = false;
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
        udp.JoinMulticastGroup(Group, address);
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        udp.MulticastLoopback = true;
    }

    internal async Task RunAsync(CancellationToken token)
    {
        // Keep periodic announcements for the two endpoints out of phase.
        if (isRemote)
            await Task.Delay(1500, token);
        var multicast = new IPEndPoint(Group, 5353);
        await udp.SendAsync(announcement, multicast, token);
        var receive = udp.ReceiveAsync(token).AsTask();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var tick = timer.WaitForNextTickAsync(token).AsTask();
        var serviceName = DnsName(Service);
        while (!token.IsCancellationRequested)
        {
            if (await Task.WhenAny(receive, tick) == tick)
            {
                await tick;
                await udp.SendAsync(announcement, multicast, token);
                tick = timer.WaitForNextTickAsync(token).AsTask();
                continue;
            }

            var packet = await receive;
            receive = udp.ReceiveAsync(token).AsTask();
            if (packet.Buffer.Length < 12 || (packet.Buffer[2] & 0x80) != 0 ||
                packet.Buffer.AsSpan(12).IndexOf(serviceName) < 0)
                continue;
            if (isRemote)
                await Task.Delay(100, token);
            await udp.SendAsync(announcement, multicast, token);
        }
    }

    public void Dispose() => udp.Dispose();

    private static byte[] DnsName(string name) => [.. name.Split('.').SelectMany(Label), 0];

    private static byte[] Label(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return [(byte)bytes.Length, .. bytes];
    }

    private static byte[] Record(string name, byte type, bool flush, byte[] value) =>
        [.. DnsName(name), 0, type, flush ? (byte)0x80 : (byte)0, 1, 0, 0, 0, 15,
            (byte)(value.Length >> 8), (byte)value.Length, .. value];
}
