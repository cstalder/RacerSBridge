using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

/// <summary>
/// Accepts a single DIRCON client at a time and manages its TCP connection lifecycle.
/// </summary>
internal static class DirconServer
{
    /// <summary>
    /// Accepts clients from this computer and, when enabled, from the local IPv4 subnet.
    /// Additional clients are closed while the current client is being served.
    /// </summary>
    /// <param name="listener">The started TCP listener for this DIRCON endpoint.</param>
    /// <param name="name">The endpoint name used in logs and connection status updates.</param>
    /// <param name="allowLan">Whether clients on the listener's local subnet may connect.</param>
    /// <param name="serve">Handles the accepted client's DIRCON stream.</param>
    /// <param name="token">Cancels the listener and the active client session.</param>
    /// <param name="peerUpdates">Receives application and device connection status changes.</param>
    internal static async Task RunAsync(TcpListener listener, string name, bool allowLan,
        Func<NetworkStream, IPAddress, CancellationToken, Task> serve, CancellationToken token,
        IProgress<BridgePeerUpdate>? peerUpdates = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task activeSession = Task.CompletedTask;

        try
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stop.Token);
                // The physical trainer and its remote control each have one active DIRCON client.
                if (!activeSession.IsCompleted || stop.IsCancellationRequested)
                {
                    client.Dispose();
                    continue;
                }

                activeSession = ServeClientAsync(client, name, allowLan, serve, stop.Token, peerUpdates);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            stop.Cancel();
            await activeSession;
        }
    }

    private static async Task ServeClientAsync(TcpClient client, string name, bool allowLan,
        Func<NetworkStream, IPAddress, CancellationToken, Task> serve, CancellationToken token,
        IProgress<BridgePeerUpdate>? peerUpdates)
    {
        using (client)
        {
            try
            {
                IPAddress localAddress = GetAddress(client.Client.LocalEndPoint);
                IPAddress remoteAddress = GetAddress(client.Client.RemoteEndPoint);
                if (!IsAllowedClient(localAddress, remoteAddress, allowLan))
                    return;

                client.NoDelay = true;
                ReportConnected(name, remoteAddress, peerUpdates);

                try
                {
                    await serve(client.GetStream(), remoteAddress, token);
                }
                finally
                {
                    ReportDisconnected(name, remoteAddress, peerUpdates);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                Console.WriteLine($"DIRCON | {name} : {error.Message}");
            }
        }
    }

    private static IPAddress GetAddress(EndPoint? endpoint) =>
        endpoint is IPEndPoint address
            ? address.Address
            : throw new IOException("Adresse réseau du client indisponible.");

    private static bool IsAllowedClient(IPAddress localAddress, IPAddress remoteAddress, bool allowLan)
    {
        // A loopback client is local even when LAN access is disabled.
        if (localAddress.Equals(remoteAddress))
            return true;

        return allowLan && IsSameSubnet(localAddress, remoteAddress);
    }

    private static void ReportConnected(string name, IPAddress remoteAddress,
        IProgress<BridgePeerUpdate>? peerUpdates)
    {
        Console.WriteLine($"DIRCON | {name} connecté depuis {remoteAddress}");
        string clientKey = $"application:{name}:{remoteAddress}";
        peerUpdates?.Report(new BridgePeerUpdate(clientKey, $"Application — {name}",
            $"Connexion réseau établie depuis {remoteAddress}", ApplicationConnected: false));

        if (name == "Racer S Virtual")
            ReportPhysicalBikeAwaitingHandshake(peerUpdates);
    }

    private static void ReportDisconnected(string name, IPAddress remoteAddress,
        IProgress<BridgePeerUpdate>? peerUpdates)
    {
        Console.WriteLine($"DIRCON | {name} déconnecté");
        string clientKey = $"application:{name}:{remoteAddress}";
        peerUpdates?.Report(new BridgePeerUpdate(clientKey, $"Application — {name}",
            $"Déconnectée ({remoteAddress})", RemoveKeyPrefix: $"paired:{name}:{remoteAddress}:",
            ApplicationConnected: false));

        if (name == "Racer S Virtual")
            ReportPhysicalBikeAwaitingHandshake(peerUpdates);

        if (name is "Racer S Virtual" or "Racer S Virtual Remote")
            peerUpdates?.Report(new BridgePeerUpdate("bike-commands", "Commandes du Racer S",
                "En attente de l’application", HardwareOn: true, ApplicationConnected: false));
    }

    private static void ReportPhysicalBikeAwaitingHandshake(IProgress<BridgePeerUpdate>? peerUpdates) =>
        peerUpdates?.Report(new BridgePeerUpdate("physical-bike", string.Empty, string.Empty,
            ApplicationConnected: false));

    private static bool IsSameSubnet(IPAddress localAddress, IPAddress remoteAddress)
    {
        // The listener is bound to all interfaces, so use the local address's interface mask.
        localAddress = ToIPv4(localAddress);
        remoteAddress = ToIPv4(remoteAddress);
        if (localAddress.AddressFamily != AddressFamily.InterNetwork ||
            remoteAddress.AddressFamily != AddressFamily.InterNetwork)
            return false;

        IPAddress? mask = FindIPv4Mask(localAddress);
        if (mask is null)
            return false;

        uint localBits = BinaryPrimitives.ReadUInt32BigEndian(localAddress.GetAddressBytes());
        uint remoteBits = BinaryPrimitives.ReadUInt32BigEndian(remoteAddress.GetAddressBytes());
        uint maskBits = BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
        return (localBits & maskBits) == (remoteBits & maskBits);
    }

    private static IPAddress ToIPv4(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static IPAddress? FindIPv4Mask(IPAddress localAddress)
    {
        foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up)
                continue;

            foreach (UnicastIPAddressInformation address in network.GetIPProperties().UnicastAddresses)
            {
                if (!address.Address.Equals(localAddress))
                    continue;

                IPAddress? mask = address.IPv4Mask;
                return mask is null || mask.Equals(IPAddress.Any) ? null : mask;
            }
        }

        return null;
    }
}
