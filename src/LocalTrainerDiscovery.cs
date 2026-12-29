using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

internal sealed class LocalTrainerDiscovery : IDisposable
{
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    private const string Service = "_wahoo-fitness-tnp._tcp.local";
    private readonly UdpClient udp;
    private readonly byte[] announcement;

    internal LocalTrainerDiscovery(string name, ushort port, bool networkControls = false, bool remote = false)
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
            .Select(nic => nic.GetIPProperties())
            .Where(properties => properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Select(entry => entry.Address)
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new InvalidOperationException("No IPv4 interface with an active network gateway found.");

        announcement = BuildAnnouncement(name, port, address, networkControls, remote);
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
        Console.WriteLine($"mDNS | {name} at {address}, TCP port {port}");
    }

    internal static byte[] BuildAnnouncement(string name, ushort port, IPAddress address, bool networkControls = false, bool remote = false)
    {
        string instance = $"{name}.{Service}";
        string host = remote ? "racer-s-remote.local" : "ftms-simulator.local";
        if (remote)
            return MdnsAnnouncement.Build(Service, instance, host, address, port,
                "ble-service-uuids=0xFC82", "manufacturer-data=4A0908FC82",
                "serial-number=01235", "mac-address=02:00:00:18:FC:82");

        string services = networkControls ? "0x1826,0x1818,0x1816,0xFC82" : "0x1826,0x1818,0x1816";
        return MdnsAnnouncement.Build(Service, instance, host, address, port,
            $"ble-service-uuids={services},{RideRemoteMessages.ServiceUuid}",
            "serial-number=01234", "mac-address=02:00:00:18:26:01");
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
        var multicast = new IPEndPoint(Group, 5353);
        await udp.SendAsync(announcement, multicast, token);
        var receive = udp.ReceiveAsync(token).AsTask();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var tick = timer.WaitForNextTickAsync(token).AsTask();
        var serviceName = MdnsAnnouncement.DnsName(Service);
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
            await udp.SendAsync(announcement, multicast, token);
        }
    }

    public void Dispose() => udp.Dispose();
}
