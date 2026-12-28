using System.Net;
using System.Net.Sockets;
using System.Text;

[TestClass]
public sealed class RouvyRemoteTests
{
    [TestMethod]
    public void RemoteAdvertisesOnlyControllerService()
    {
        var packet = LocalTrainerDiscovery.BuildAnnouncement(RideRemoteProtocol.DeviceName, 36867, IPAddress.Loopback, networkControls: true, remote: true);
        string announcement = Encoding.ASCII.GetString(packet);
        StringAssert.Contains(announcement, "Racer S Virtual");
        StringAssert.Contains(announcement, "ble-service-uuids=0xFC82");
        StringAssert.Contains(announcement, "serial-number=01235");
        Assert.IsFalse(announcement.Contains("0x1826"));
    }

    [TestMethod]
    public void RemoteIdentityIncludesFullNameAndControllerType()
    {
        Assert.IsTrue(RideRemoteProtocol.TryRespond([0, 8, 0], out var reply));
        Assert.AreEqual("3C080012150A131A0F52616365722053205669727475616C5008", Convert.ToHexString(reply));
    }

    [TestMethod]
    public void RideOn0201KeepsSeparateRemoteProfile()
    {
        var request = Convert.FromHexString("526964654F6E0201");
        Assert.IsTrue(RideRemoteMessages.TryHandshake(request, out var reply));
        CollectionAssert.AreEqual(request, reply);
        Assert.IsFalse(RideRemoteMessages.UsesZwiftProfile(request));
    }

    [TestMethod]
    [DataRow(2, 16, true)]
    [DataRow(4, 18, true)]
    [DataRow(2, 19, false)]
    [DataRow(0x2ad2, 17, false)]
    public void RemoteFiltersSubscriptions(int characteristic, int length, bool accepted)
    {
        Assert.AreEqual(accepted, RideRemoteProtocol.AllowsRequest(5, (ushort)characteristic, length));
    }

    [TestMethod]
    public async Task SeparateRemoteRelaysPaddlesAfterRideOn0201()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var bike = new RacerSBike();
        var session = DirconSimulator.ServeAsync(peer.GetStream(), bike, false, new Progress<string>(), token,
            isRemote: true);
        var stream = client.GetStream();
        const string input = "0000000219CA465186E5FA29DCDD09D1";
        const string write = "0000000319CA465186E5FA29DCDD09D1";
        const string reply = "0000000419CA465186E5FA29DCDD09D1";
        using var trainer = new TcpClient();
        await trainer.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        using var trainerPeer = await listener.AcceptTcpClientAsync(token);
        var trainerSession = DirconSimulator.ServeAsync(trainerPeer.GetStream(), bike, false, new Progress<string>(), token);
        try
        {
            var trainerStream = trainer.GetStream();
            await trainerStream.WriteAsync(Convert.FromHexString("010501000012" + reply + "0101"), token);
            await trainerStream.WriteAsync(Convert.FromHexString("010402000018" + write + "526964654F6E0201"), token);
            string expected = "010501000010" + reply + "010402000010" + write + "010600000018" + reply + "526964654F6E0201";
            byte[] received = new byte[expected.Length / 2];
            await trainerStream.ReadExactlyAsync(received, token);
            Assert.AreEqual(expected, Convert.ToHexString(received));
            Assert.IsNull(bike.RelayTrainerButton);
            await stream.WriteAsync(Convert.FromHexString("010501000012" + input + "0101"), token);
            await Expect("010501000010" + input);
            await stream.WriteAsync(Convert.FromHexString("010502000012" + reply + "0101"), token);
            await Expect("010502000010" + reply);
            await stream.WriteAsync(Convert.FromHexString("010403000018" + write + "526964654F6E0201"), token);
            await Expect("010403000010" + write);
            await Expect("010600000018" + reply + "526964654F6E0201");
            Assert.IsTrue(bike.RelayNetworkButton?.Invoke(0x100) == true);
            await Expect("010600000017" + input + "2308FFFDFFFF0F");
            await Expect("010600000017" + input + "2308FFFFFFFF0F");
        }
        finally
        {
            client.Close();
            trainer.Close();
            await Task.WhenAll(session, trainerSession).WaitAsync(token);
        }
        Assert.IsNull(bike.RelayNetworkButton);

        async Task Expect(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            await stream.ReadExactlyAsync(bytes, token);
            Assert.AreEqual(hex, Convert.ToHexString(bytes));
        }
    }
}
