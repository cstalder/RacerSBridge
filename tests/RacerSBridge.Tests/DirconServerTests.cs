using System.Net;
using System.Net.Sockets;

[TestClass]
public sealed class DirconServerTests
{
    [TestMethod]
    public async Task TrainerAndRemoteAcceptOneClientEachAndCancelPendingReads()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var trainer = new TcpListener(IPAddress.Loopback, 0);
        using var remote = new TcpListener(IPAddress.Loopback, 0);
        trainer.Start();
        remote.Start();
        var servers = Task.WhenAll(
            DirconServer.RunAsync(trainer, "Trainer", false,
                (stream, _, token) => EchoAsync(stream, token), stop.Token),
            DirconServer.RunAsync(remote, "Remote", false,
                (stream, _, token) => EchoAsync(stream, token), stop.Token));
        try
        {
            using var bike = new TcpClient();
            using var buttons = new TcpClient();
            await bike.ConnectAsync((IPEndPoint)trainer.LocalEndpoint, timeout.Token);
            await buttons.ConnectAsync((IPEndPoint)remote.LocalEndpoint, timeout.Token);
            await Task.WhenAll(CheckAsync(bike, 1), CheckAsync(buttons, 2));

            using var duplicate = new TcpClient();
            await duplicate.ConnectAsync((IPEndPoint)remote.LocalEndpoint, timeout.Token);
            Assert.AreEqual(0, await duplicate.GetStream().ReadAsync(new byte[1], timeout.Token));
            await CheckAsync(buttons, 3);
            stop.Cancel();
            await servers.WaitAsync(timeout.Token);
            Assert.AreEqual(0, await bike.GetStream().ReadAsync(new byte[1], timeout.Token));
            Assert.AreEqual(0, await buttons.GetStream().ReadAsync(new byte[1], timeout.Token));
        }
        finally
        {
            stop.Cancel();
            await servers.WaitAsync(timeout.Token);
        }

        async Task CheckAsync(TcpClient client, byte value)
        {
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { value }, timeout.Token);
            byte[] reply = new byte[1];
            await stream.ReadExactlyAsync(reply, timeout.Token);
            Assert.AreEqual(value, reply[0]);
        }

        static async Task EchoAsync(NetworkStream stream, CancellationToken token)
        {
            byte[] buffer = new byte[1];
            while (await stream.ReadAsync(buffer, token) > 0)
                await stream.WriteAsync(buffer, token);
        }
    }
}
