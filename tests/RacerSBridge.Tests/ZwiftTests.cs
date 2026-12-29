using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

[TestClass]
public sealed class ZwiftTests
{
    [TestMethod]
    public void AdvertisesIntegratedControlsWithTrainer()
    {
        var packet = LocalTrainerDiscovery.BuildAnnouncement("Racer S Virtual", 36866, IPAddress.Loopback, true);
        string announcement = System.Text.Encoding.ASCII.GetString(packet);
        StringAssert.Contains(announcement, "Racer S Virtual");
        StringAssert.Contains(announcement, "_wahoo-fitness-tnp");
        StringAssert.Contains(announcement, "ble-service-uuids=0x1826,0x1818,0x1816,0xFC82,00000001-19ca-4651-86e5-fa29dcdd09d1");
    }

    [TestMethod]
    public async Task PairsIntegratedControlsAndKeepsPaddlesAlive()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var bike = new RacerSBike();
        var session = DirconSimulator.ServeAsync(peer.GetStream(), bike, false, new Progress<string>(), token);
        var stream = client.GetStream();
        byte sequence = 0;
        const string input = "0000000219CA465186E5FA29DCDD09D1";
        const string write = "0000000319CA465186E5FA29DCDD09D1";
        const string reply = "0000000419CA465186E5FA29DCDD09D1";
        const string fc82 = "0000FC8200001000800000805F9B34FB";
        const string legacy = "0000000119CA465186E5FA29DCDD09D1";
        const string released = "2308FFFFFFFF0F";
        try
        {
            await Request(1, "", "0000182600001000800000805F9B34FB0000181800001000800000805F9B34FB0000181600001000800000805F9B34FB" + legacy + fc82);
            foreach (string service in new[] { legacy, fc82 })
                await Request(2, service, service + write + "02" + input + "04" + reply + "04");
            await Request(2, "0000181600001000800000805F9B34FB", "0000181600001000800000805F9B34FB00002A5B00001000800000805F9B34FB0400002A5C00001000800000805F9B34FB01");
            foreach (string id in new[] { "2AD2", "2AD9", "2ADA", "2A63", "2A5B" })
            {
                string uuid = "0000" + id + "00001000800000805F9B34FB";
                await Request(5, uuid + "01", uuid);
            }
            foreach (string uuid in new[] { input, reply, input, reply })
                await Request(5, uuid + "01", uuid);

            await Exchange("526964654F6E0204", "526964654F6E0201");
            await Exchange("000800", "3C080012110A0F088104420408011014420408021000");
            await Exchange("00088008", "3C08800812050880661000");
            await Exchange("00088306", "3C08830612080800106418002000");

            foreach (var (left, right, packet) in new[] {
                (1, 0, "2308FFFDFFFF0F"), (-1, 0, "2308FFFBFFFF0F"),
                (0, 1, "2308FFDFFFFF0F"), (0, -1, "2308FFBFFFFF0F") })
            {
                Assert.IsTrue(bike.RelayTrainerButton?.Invoke(RideRemoteProtocol.ButtonMask(left, right)) == true);
                await Expect(6, 0, input + packet);
                await Expect(6, 0, input + released);
            }
            var idle = Stopwatch.StartNew();
            await Expect(6, 0, input + released);
            Assert.IsTrue(idle.Elapsed.TotalSeconds is >= 4.5 and < 7, idle.Elapsed.ToString());
            await Request(5, input + "00", input);
            Assert.IsFalse(bike.RelayTrainerButton!(0x100));
        }
        finally
        {
            client.Close();
            await session.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Assert.IsNull(bike.RelayTrainerButton);

        async Task Exchange(string command, string response)
        {
            await Request(4, write + command, write);
            await Expect(6, 0, reply + response);
        }

        async Task Request(byte type, string payload, string expected)
        {
            byte[] frame = [1, type, ++sequence, 0, 0, 0, ..Convert.FromHexString(payload)];
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), (ushort)(frame.Length - 6));
            await stream.WriteAsync(frame, token);
            await Expect(type, sequence, expected);
        }

        async Task Expect(byte type, byte seq, string expected)
        {
            byte[] header = new byte[6];
            while (true)
            {
                await stream.ReadExactlyAsync(header, token);
                byte[] body = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4))];
                await stream.ReadExactlyAsync(body, token);
                string hex = Convert.ToHexString(body);
                // Periodic measurements share this stream with the control replies.
                if (header[1] == 6 && (hex.StartsWith("00002AD2") || hex.StartsWith("00002A63") || hex.StartsWith("00002A5B") ||
                    hex.StartsWith(input + "03")))
                    continue;
                CollectionAssert.AreEqual(new byte[] { 1, type, seq, 0 }, header[..4]);
                Assert.AreEqual(expected, hex);
                return;
            }
        }
    }

    [TestMethod]
    public async Task RelaysNativeCscMeasurementBytesWithoutRebuildingThem()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var bike = new RacerSBike();
        var session = DirconSimulator.ServeAsync(peer.GetStream(), bike, false, new Progress<string>(), token);
        var stream = client.GetStream();
        const string cscUuid = "00002A5B00001000800000805F9B34FB";
        try
        {
            byte[] subscribe = [1, 5, 1, 0, 0, 17, ..Convert.FromHexString(cscUuid), 1];
            await stream.WriteAsync(subscribe, token);
            byte[] reply = new byte[22];
            await stream.ReadExactlyAsync(reply, token);
            Assert.AreEqual("010501000010" + cscUuid, Convert.ToHexString(reply));

            const string featureUuid = "00002A5C00001000800000805F9B34FB";
            byte[] readFeature = [1, 3, 2, 0, 0, 16, ..Convert.FromHexString(featureUuid)];
            await stream.WriteAsync(readFeature, token);
            byte[] featureReply = new byte[24];
            await stream.ReadExactlyAsync(featureReply, token);
            Assert.AreEqual("010302000012" + featureUuid + "0300", Convert.ToHexString(featureReply));

            byte[] nativeMeasurement = [0x03, 0x00, 0x78, 0x56, 0x34, 0x12, 0xab, 0xcd, 0x34, 0x12, 0x78, 0x56];
            bike.PublishCscMeasurement(nativeMeasurement);

            byte[] header = new byte[6];
            await stream.ReadExactlyAsync(header, token);
            Assert.AreEqual("01060000001C", Convert.ToHexString(header));
            byte[] data = new byte[28];
            await stream.ReadExactlyAsync(data, token);
            CollectionAssert.AreEqual(Convert.FromHexString(cscUuid + Convert.ToHexString(nativeMeasurement)), data);
        }
        finally
        {
            client.Close();
            await session.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [TestMethod]
    public void RideOn0204SelectsZwiftMeasurements()
    {
        var request = Convert.FromHexString("526964654F6E0204");
        Assert.IsTrue(RideRemoteMessages.TryHandshake(request, out var reply));
        Assert.AreEqual("526964654F6E0201", Convert.ToHexString(reply));
        bool zwift = RideRemoteMessages.UsesZwiftProfile(request);
        Assert.IsTrue(zwift);
        byte[] ftms = [0x44, 0, 0x68, 1, 160, 0, 100, 0];
        Assert.AreEqual("0308641050186420642864", Convert.ToHexString(RideRemoteMessages.EncodeMeasurements(ftms, zwift)));
        Assert.AreEqual("03086410501864", Convert.ToHexString(RideRemoteMessages.EncodeMeasurements(ftms)));
    }

    // Responses recorded during successful pairing on 2026-12-28.
    [TestMethod]
    [DataRow("000800", "3C080012110A0F088104420408011014420408021000")]
    [DataRow("00088008", "3C08800812050880661000")]
    [DataRow("00088306", "3C08830612080800106418002000")]
    public void ReturnsPairingPage(string request, string expected)
    {
        Assert.IsTrue(RideRemoteMessages.TryGetInformation(Convert.FromHexString(request), null, out var reply, zwift: true));
        Assert.AreEqual(expected, Convert.ToHexString(reply));
    }

    [TestMethod]
    public void ZwiftSetResponseEchoesMessageIdAndSimulationParameters()
    {
        Assert.IsTrue(RideRemoteMessages.TrySetResponse(Convert.FromHexString("3F080110800122021064"), out var ack));
        Assert.AreEqual("4008001080011A0412021064", Convert.ToHexString(ack));
        Assert.IsFalse(RideRemoteMessages.TrySetResponse([0x3f, 8, 1, 16, 1], out _));
    }
}
