[TestClass]
public sealed class RideRemoteProtocolTests
{
    [TestMethod]
    [DataRow("526964654F6E0204", "526964654F6E0201")]
    [DataRow("526964654F6E0201", "526964654F6E0201")]
    [DataRow("526964654F6E", "526964654F6E")]
    [DataRow("526964654F6E02", "")]
    public void NegotiatesRideOn(string request, string expected)
    {
        Assert.AreEqual(expected.Length > 0, VirtualShifting.TryHandshake(Convert.FromHexString(request), out var reply));
        Assert.AreEqual(expected, Convert.ToHexString(reply));
    }

    [TestMethod]
    [DataRow("526964654F6E0204", "0308641050186420642864")]
    [DataRow("526964654F6E0201", "03086410501864")]
    [DataRow("526964654F6E", "03086410501864")]
    public void MeasurementsAreScopedToTheNegotiatedConnection(string request, string expected)
    {
        bool zwift = VirtualShifting.UsesZwiftProfile(Convert.FromHexString(request));
        byte[] ftms = [0x44, 0, 0x68, 1, 160, 0, 100, 0];
        Assert.AreEqual(expected, Convert.ToHexString(VirtualShifting.EncodeMeasurements(ftms, zwift)));
        Assert.AreEqual("03086410501864", Convert.ToHexString(VirtualShifting.EncodeMeasurements(ftms)));
    }

    [TestMethod]
    public void ZwiftSetResponseEchoesMessageIdAndSimulationParameters()
    {
        Assert.IsTrue(VirtualShifting.TrySetResponse(Convert.FromHexString("3F080110800122021064"), out var ack));
        Assert.AreEqual("4008001080011A0412021064", Convert.ToHexString(ack));
        Assert.IsFalse(VirtualShifting.TrySetResponse([0x3f, 8, 1, 16, 1], out _));
    }

    [TestMethod]
    public void TrainerIdentityKeepsRouvyPayloadAndScopesSecondCapabilityToZwift()
    {
        byte[] request = [0, 8, 0];
        Assert.IsTrue(VirtualShifting.TryGetInformation(request, null, out var original));
        Assert.AreEqual("3C0800122B0A290880041204010000001A0E5261636572205320427269646765320530313233343A0131420408011014", Convert.ToHexString(original));
        Assert.IsTrue(VirtualShifting.TryGetInformation(request, null, out var zwift, true));
        StringAssert.Contains(Convert.ToHexString(zwift), "420408011014420408021000");
    }

    [TestMethod]
    public void TrainerOnlyOffersPaddlesForZwift()
    {
        byte[] request = [0, 8, 0x80, 8];
        Assert.IsFalse(VirtualShifting.TryGetInformation(request, null, out _));
        Assert.IsTrue(VirtualShifting.TryGetInformation(request, null, out var info, true));
        Assert.AreEqual("3C08800812050880661000", Convert.ToHexString(info));
    }

    [TestMethod]
    public void RemoteAdvertisesRideLeftSeparatelyFromTrainer()
    {
        var ip = System.Net.IPAddress.Loopback;
        string remote = System.Text.Encoding.ASCII.GetString(LocalTrainerDiscovery.BuildAnnouncement(RideRemoteProtocol.DeviceName, 36867, ip, true));
        string trainer = System.Text.Encoding.ASCII.GetString(LocalTrainerDiscovery.BuildAnnouncement("Racer S Virtual", 36866, ip, false));
        StringAssert.Contains(remote, "racer-s-remote");
        StringAssert.Contains(trainer, "ftms-simulator");
        Assert.IsFalse(remote.Contains("ftms-simulator"));
        Assert.IsFalse(trainer.Contains("racer-s-remote"));
        StringAssert.Contains(remote, "Zwift SF2");
        StringAssert.Contains(trainer, "Racer S Virtual");
        StringAssert.Contains(remote, "manufacturer-data=4A0908FC82");
        StringAssert.Contains(remote, "ble-service-uuids=0xFC82");
        StringAssert.Contains(remote, "mac-address=02:00:00:18:FC:82");
        Assert.IsFalse(remote.Contains("0x1826"));
        Assert.IsFalse(trainer.Contains("manufacturer-data"));
        StringAssert.Contains(trainer, "ble-service-uuids=0x1826,");
    }

    [TestMethod]
    public void RemoteRejectsTrainerWritesAndReturnsControllerIdentity()
    {
        Assert.IsTrue(RideRemoteProtocol.AllowsRequest(5, 2, 17));
        Assert.IsFalse(RideRemoteProtocol.AllowsRequest(4, 0x2ad9, 19));
        Assert.IsFalse(RideRemoteProtocol.TryRespond([0x04, 0x18, 100], out _));
        Assert.IsTrue(RideRemoteProtocol.TryRespond([0, 8, 0], out var identity));
        Assert.AreEqual((byte)8, identity[^1]);
    }

    [TestMethod]
    public void RemoteReportsAllFourPaddlesAndNoAnalogInputs()
    {
        Assert.IsTrue(RideRemoteProtocol.TryRespond(Convert.FromHexString("00088008"), out var reply));
        Assert.AreEqual("3C08800812050880661000", Convert.ToHexString(reply));
        uint supported = (uint)((reply[7] & 0x7f) | (reply[8] << 7));
        Assert.AreEqual(RideRemoteProtocol.ButtonMask(1, 1) | RideRemoteProtocol.ButtonMask(-1, -1), supported);
        Assert.IsFalse(RideRemoteProtocol.TryRespond([0, 8, 0x81, 8], out _));
    }

    [TestMethod]
    public void OnlyTrainerConfirmsGearRatioForConfigurationPage()
    {
        byte[] request = Convert.FromHexString("00088004");
        Assert.IsTrue(RideRemoteProtocol.TryRespond(request, out var remote));
        Assert.AreEqual("3C08800412020A00", Convert.ToHexString(remote));
        Assert.IsTrue(VirtualShifting.TryGetInformation(request, 1.0, out var trainer));
        Assert.AreEqual("3C08800412050A0340904E", Convert.ToHexString(trainer));
    }

    [TestMethod]
    public void RemoteReportsNoSecondaryControllerForPairingPage()
    {
        byte[] request = Convert.FromHexString("000880E003");
        Assert.IsTrue(RideRemoteProtocol.TryRespond(request, out var reply));
        Assert.AreEqual("3C0880E003120408001000", Convert.ToHexString(reply));
        Assert.IsFalse(RideRemoteProtocol.TryRespond(request.AsSpan(0, 4), out _));
        Assert.IsFalse(RideRemoteProtocol.TryRespond([0, 8, 0x81, 0xe0, 3], out _));
    }

    [TestMethod]
    public void DirconUsesMeasurementUuidAndSeparateRelease()
    {
        const string uuid = "0000000219CA465186E5FA29DCDD09D1";
        var mask = RideRemoteProtocol.ButtonMask(0, 1);
        Assert.AreEqual(uuid + "2308FFDFFFFF0F", Convert.ToHexString(RideRemoteProtocol.DirconButtonPayload(mask)));
        Assert.AreEqual(uuid + "2308FFFFFFFF0F", Convert.ToHexString(RideRemoteProtocol.DirconButtonPayload(0)));
    }

    [TestMethod]
    [DataRow(1, 0, "2308FFFDFFFF0F")]
    [DataRow(-1, 0, "2308FFFBFFFF0F")]
    [DataRow(0, 1, "2308FFDFFFFF0F")]
    [DataRow(0, -1, "2308FFBFFFFF0F")]
    [DataRow(0, 0, "2308FFFFFFFF0F")]
    public void EncodesTheFourShiftersAndRelease(int left, int right, string expected)
    {
        var packet = RideRemoteProtocol.EncodeButtons(RideRemoteProtocol.ButtonMask(left, right));
        Assert.AreEqual(expected, Convert.ToHexString(packet));
    }
}
