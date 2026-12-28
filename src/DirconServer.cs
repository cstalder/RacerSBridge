using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

internal static class DirconServer
{
    internal static async Task RunAsync(TcpListener listener, string name, bool allowLan,
        Func<NetworkStream, CancellationToken, Task> serve, CancellationToken token)
        => await RunAsync(listener, name, allowLan,
            (stream, _, clientToken) => serve(stream, clientToken), token);

    internal static async Task RunAsync(TcpListener listener, string name, bool allowLan,
        Func<NetworkStream, IPAddress, CancellationToken, Task> serve, CancellationToken token,
        IProgress<BridgePeerUpdate>? peerUpdates = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task session = Task.CompletedTask;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (!session.IsCompleted || stop.IsCancellationRequested)
                {
                    client.Dispose();
                    continue;
                }
                session = ServeClientAsync(client);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            stop.Cancel();
            await session;
        }

        async Task ServeClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var local = ((IPEndPoint)client.Client.LocalEndPoint!).Address;
                    var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                    if (!local.Equals(remote) && (!allowLan || !IsSameSubnet(local, remote)))
                        return;

                    client.NoDelay = true;
                    Console.WriteLine($"DIRCON | {name} connecté depuis {remote}");
                    string clientKey = $"application:{name}:{remote}";
                    peerUpdates?.Report(new BridgePeerUpdate(clientKey, $"Application — {name}",
                        $"Connexion réseau établie depuis {remote}", ApplicationConnected: false));
                    if (name == "Racer S Virtual")
                        peerUpdates?.Report(new BridgePeerUpdate("physical-bike", string.Empty, string.Empty,
                            ApplicationConnected: false));
                    try { await serve(client.GetStream(), remote, stop.Token); }
                    finally
                    {
                        Console.WriteLine($"DIRCON | {name} déconnecté");
                        peerUpdates?.Report(new BridgePeerUpdate(clientKey, $"Application — {name}",
                            $"Déconnectée ({remote})", RemoveKeyPrefix: $"paired:{name}:{remote}:",
                            ApplicationConnected: false));
                        if (name == "Racer S Virtual")
                            peerUpdates?.Report(new BridgePeerUpdate("physical-bike", string.Empty, string.Empty,
                                ApplicationConnected: false));
                        if (name is "Racer S Virtual" or "Racer S Virtual Remote")
                            peerUpdates?.Report(new BridgePeerUpdate("bike-commands", "Commandes du Racer S",
                                "En attente de l’application", HardwareOn: true, ApplicationConnected: false));
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception error) { Console.WriteLine($"DIRCON | {name} : {error.Message}"); }
            }
        }
    }

    private static bool IsSameSubnet(IPAddress local, IPAddress remote)
    {
        if (local.IsIPv4MappedToIPv6)
            local = local.MapToIPv4();
        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();
        if (local.AddressFamily != AddressFamily.InterNetwork || remote.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var address = NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(entry => entry.Address.Equals(local));
        if (address?.IPv4Mask is not IPAddress mask || mask.Equals(IPAddress.Any))
            return false;

        uint localBits = BinaryPrimitives.ReadUInt32BigEndian(local.GetAddressBytes());
        uint remoteBits = BinaryPrimitives.ReadUInt32BigEndian(remote.GetAddressBytes());
        uint maskBits = BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
        return (localBits & maskBits) == (remoteBits & maskBits);
    }
}
