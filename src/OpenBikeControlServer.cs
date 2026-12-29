using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

internal static class OpenBikeControlServer
{
    private const ushort Port = 36868;
    private const string Service = "_openbikecontrol._tcp.local";
    private const string Name = "Racer S Virtual";
    private const string ServiceUuid = "d273f680-d548-419d-b9d1-fa0472345229";
    private static readonly IPAddress Multicast = IPAddress.Parse("224.0.0.251");

    internal static byte[] BuildAnnouncement(IPAddress address, ushort port = Port) =>
        Discovery.BuildAnnouncement(address, port);

    internal static byte[] DeviceReadyMessage => [0x02, 0xff, 0x01];

    internal static async Task RunAsync(RacerSBike bike, CancellationToken token,
        IProgress<BridgePeerUpdate>? peerUpdates = null)
    {
        var address = GetLocalAddress();
        using var listener = new TcpListener(IPAddress.Any, Port);
        listener.Start();
        using var discovery = new Discovery(address);
        var announcement = discovery.RunAsync(token);
        Console.WriteLine($"OpenBikeControl | {Name} annoncé sur {address}, port TCP {Port}.");

        try
        {
            while (!token.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                Console.WriteLine($"OpenBikeControl | MyWhoosh connecté{(remote is null ? "." : $" depuis {remote}.")}");
                peerUpdates?.Report(new BridgePeerUpdate("application:openbikecontrol",
                    "Application — OpenBikeControl", "Contrôleur OpenBikeControl connecté", ApplicationConnected: true));

                var buttons = Channel.CreateBounded<uint>(new BoundedChannelOptions(8)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false
                });
                bike.RelayOpenBikeControlButton = mask => !token.IsCancellationRequested && buttons.Writer.TryWrite(mask);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
                var stream = client.GetStream();
                var sender = SendButtonsAsync(stream, buttons.Reader, session.Token);
                var receiver = DrainIncomingAsync(stream, session.Token);
                try
                {
                    await Task.WhenAny(sender, receiver);
                    session.Cancel();
                    try { await Task.WhenAll(sender, receiver); }
                    catch (OperationCanceledException) when (session.IsCancellationRequested) { }
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    Console.WriteLine($"OpenBikeControl | Session interrompue : {error.Message}");
                }
                finally
                {
                    bike.RelayOpenBikeControlButton = null;
                    buttons.Writer.TryComplete();
                    Console.WriteLine("OpenBikeControl | MyWhoosh déconnecté.");
                    peerUpdates?.Report(new BridgePeerUpdate("application:openbikecontrol", string.Empty,
                        string.Empty, Remove: true));
                }
            }
        }
        finally
        {
            bike.RelayOpenBikeControlButton = null;
            try { await announcement; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    internal static byte[] EncodeButtonChange(uint mask)
    {
        byte button = (mask & 0x1100) != 0 ? (byte)0x01 : (byte)0x02;
        return [0x01, button, 0x01];
    }

    internal static byte[] EncodeButtonRelease(byte buttonId) => [0x01, buttonId, 0x00];

    internal static async Task SendButtonsAsync(NetworkStream stream, ChannelReader<uint> buttons,
        CancellationToken token)
    {
        await stream.WriteAsync(DeviceReadyMessage, token);
        while (await buttons.WaitToReadAsync(token))
        {
            while (buttons.TryRead(out var mask))
            {
                if (mask == 0)
                    continue;
                byte[] pressed = EncodeButtonChange(mask);
                await stream.WriteAsync(pressed, token);
                await Task.Delay(45, token);
                await stream.WriteAsync(EncodeButtonRelease(pressed[1]), token);
                Console.WriteLine($"OpenBikeControl | Commande virtuelle {pressed[1] switch { 1 => "haut", _ => "bas" }} envoyée.");
            }
        }
    }

    private static async Task DrainIncomingAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] buffer = new byte[64];
        while (await stream.ReadAsync(buffer, token) > 0)
        {
            // OBC app-to-device messages (haptics/app info) are optional for this button-only device.
        }
    }

    private static IPAddress GetLocalAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
        .Select(nic => nic.GetIPProperties())
        .Where(properties => properties.GatewayAddresses.Any(gateway =>
            gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
        .SelectMany(properties => properties.UnicastAddresses)
        .Select(entry => entry.Address)
        .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
        ?? throw new InvalidOperationException("Aucune interface IPv4 avec passerelle réseau active.");

    private sealed class Discovery : IDisposable
    {
        private readonly UdpClient udp;
        private readonly IPAddress address;
        private readonly byte[] announcement;

        internal Discovery(IPAddress address)
        {
            this.address = address;
            announcement = BuildAnnouncement(address, Port);
            udp = new UdpClient(AddressFamily.InterNetwork);
            udp.ExclusiveAddressUse = false;
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
            udp.JoinMulticastGroup(Multicast, address);
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            udp.MulticastLoopback = true;
        }

        internal async Task RunAsync(CancellationToken token)
        {
            var endpoint = new IPEndPoint(Multicast, 5353);
            var serviceName = DnsName(Service);
            await udp.SendAsync(announcement, endpoint, token);
            var receive = udp.ReceiveAsync(token).AsTask();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            var tick = timer.WaitForNextTickAsync(token).AsTask();
            while (!token.IsCancellationRequested)
            {
                if (await Task.WhenAny(receive, tick) == tick)
                {
                    await tick;
                    await udp.SendAsync(announcement, endpoint, token);
                    tick = timer.WaitForNextTickAsync(token).AsTask();
                    continue;
                }

                var packet = await receive;
                receive = udp.ReceiveAsync(token).AsTask();
                if (packet.Buffer.Length >= 12 && (packet.Buffer[2] & 0x80) == 0 &&
                    packet.Buffer.AsSpan(12).IndexOf(serviceName) >= 0)
                    await udp.SendAsync(announcement, endpoint, token);
            }
        }

        public void Dispose() => udp.Dispose();

        internal static byte[] BuildAnnouncement(IPAddress address, ushort port)
        {
            string instance = $"{Name}.{Service}";
            const string host = "racers-virtual-controls.local";
            byte[] portBytes = new byte[6];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(portBytes.AsSpan(4), port);
            byte[] txt = [.. Txt("version=1"), .. Txt("id=racersbridge-racers-virtual"),
                .. Txt($"name={Name}"), .. Txt($"service-uuids={ServiceUuid}"),
                .. Txt("manufacturer=Kettler"), .. Txt("model=Racer S")];
            return [
                0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 3,
                .. Record(Service, 12, false, DnsName(instance)),
                .. Record(instance, 33, true, [.. portBytes, .. DnsName(host)]),
                .. Record(instance, 16, true, txt),
                .. Record(host, 1, true, address.GetAddressBytes())
            ];
        }

        private static byte[] DnsName(string value) => [.. value.Split('.').SelectMany(Txt), 0];
        private static byte[] Txt(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            return [(byte)bytes.Length, .. bytes];
        }

        private static byte[] Record(string name, byte type, bool flush, byte[] value) =>
            [.. DnsName(name), 0, type, flush ? (byte)0x80 : (byte)0, 1, 0, 0, 0, 15,
                (byte)(value.Length >> 8), (byte)value.Length, .. value];
    }
}
