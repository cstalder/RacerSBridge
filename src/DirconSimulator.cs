using System.Net;
using System.Net.Sockets;

internal static class DirconSimulator
{
    private const ushort Port = 36866;
    private const string Name = "Racer S Virtual";

    internal static async Task RunAsync(RacerSBike bike, bool traceRouvy, bool allowLan, CancellationToken token, IProgress<string> progress,
        IProgress<string> measurements, IProgress<BridgePeerUpdate>? peerUpdates = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var trainer = ListenAsync(false);
        var remote = bike.UseNetworkButtons ? ListenAsync(true) : Task.CompletedTask;
        var openBikeControl = bike.UseNetworkButtons ? ListenOpenBikeControlAsync() : Task.CompletedTask;
        try { await trainer; }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(remote, openBikeControl); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        async Task ListenAsync(bool isRemote)
        {
            try
            {
                await RunEndpointAsync(bike, traceRouvy, allowLan, stop.Token, progress, measurements, isRemote, peerUpdates);
            }
            catch (Exception ex) when (isRemote)
            {
                Console.WriteLine($"{RideRemoteProtocol.DeviceName} | Télécommande indisponible : {ex.Message}");
            }
        }

        async Task ListenOpenBikeControlAsync()
        {
            try { await OpenBikeControlServer.RunAsync(bike, stop.Token, peerUpdates); }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                Console.WriteLine($"OpenBikeControl | Contrôleur indisponible : {ex.Message}");
            }
        }
    }

    private static async Task RunEndpointAsync(RacerSBike bike, bool traceRouvy, bool allowLan, CancellationToken token,
        IProgress<string> progress, IProgress<string> measurements, bool isRemote, IProgress<BridgePeerUpdate>? peerUpdates)
    {
        string name = isRemote ? RideRemoteProtocol.RemoteInstance : Name;
        ushort port = isRemote ? (ushort)(Port + 1) : Port;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        using var discovery = new LocalTrainerDiscovery(name, port, bike.UseNetworkButtons, isRemote);
        if (isRemote)
            Console.WriteLine($"DIRCON | Chercher {name} dans Remote control.");
        else
        {
            Console.WriteLine(allowLan
                ? $"DIRCON | Chercher {Name} dans Smart trainer sur le PC ou sur le réseau local."
                : $"DIRCON | Chercher {Name} dans Smart trainer sur ce PC.");
            progress.Report($"Vélo connecté. Sélectionnez {Name} dans le simulateur.");
        }

        var server = DirconServer.RunAsync(listener, name, allowLan,
            (stream, remoteAddress, ct) => ServeAsync(stream, bike, traceRouvy, measurements, ct,
                isRemote, peerUpdates, remoteAddress), stop.Token, peerUpdates);
        var announcements = discovery.RunAsync(stop.Token);
        await Task.WhenAny(server, announcements);
        stop.Cancel();
        try { await Task.WhenAll(server, announcements); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal static async Task ServeAsync(NetworkStream stream, RacerSBike bike, bool traceRouvy,
        IProgress<string> measurements, CancellationToken stopping, bool isRemote = false,
        IProgress<BridgePeerUpdate>? peerUpdates = null, IPAddress? clientAddress = null)
    {
        using var session = new DirconSession(stream, bike, traceRouvy, measurements, stopping,
            isRemote, peerUpdates, clientAddress);
        await session.RunAsync();
    }
}
