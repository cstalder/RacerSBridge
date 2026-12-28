[TestClass]
public sealed class RideRemoteProtocolTests
{
    [TestMethod]
    [DataRow("526964654F6E0201", "526964654F6E0201")]
    [DataRow("526964654F6E", "526964654F6E")]
    [DataRow("526964654F6E02", "")]
    public void NegotiatesRideOn(string request, string expected)
    {
        Assert.AreEqual(expected.Length > 0, RideRemoteMessages.TryHandshake(Convert.FromHexString(request), out var reply));
        Assert.AreEqual(expected, Convert.ToHexString(reply));
    }

    [TestMethod]
    [DataRow("526964654F6E0201", "03086410501864")]
    [DataRow("526964654F6E", "03086410501864")]
    public void MeasurementsAreScopedToTheNegotiatedConnection(string request, string expected)
    {
        bool zwift = RideRemoteMessages.UsesZwiftProfile(Convert.FromHexString(request));
        byte[] ftms = [0x44, 0, 0x68, 1, 160, 0, 100, 0];
        Assert.AreEqual(expected, Convert.ToHexString(RideRemoteMessages.EncodeMeasurements(ftms, zwift)));
        Assert.AreEqual("03086410501864", Convert.ToHexString(RideRemoteMessages.EncodeMeasurements(ftms)));
    }

    [TestMethod]
    public void TrainerIdentityKeepsRouvyPayload()
    {
        byte[] request = [0, 8, 0];
        Assert.IsTrue(RideRemoteMessages.TryGetInformation(request, null, out var original));
        Assert.AreEqual("3C0800122B0A290880041204010000001A0E5261636572205320427269646765320530313233343A0131420408011014", Convert.ToHexString(original));
    }

    [TestMethod]
    public void DefaultProfileOmitsIntegratedControls()
    {
        byte[] request = [0, 8, 0x80, 8];
        Assert.IsFalse(RideRemoteMessages.TryGetInformation(request, null, out _));
        Assert.IsFalse(RideRemoteMessages.TryGetInformation([0, 8, 0x83, 6], null, out _));
    }

    [TestMethod]
    public void TrainerAdvertisesControlsOnlyWhenEnabled()
    {
        var ip = System.Net.IPAddress.Loopback;
        string enabled = System.Text.Encoding.ASCII.GetString(LocalTrainerDiscovery.BuildAnnouncement("Racer S Virtual", 36866, ip, true));
        string disabled = System.Text.Encoding.ASCII.GetString(LocalTrainerDiscovery.BuildAnnouncement("Racer S Virtual", 36866, ip, false));
        StringAssert.Contains(enabled, "ble-service-uuids=0x1826,0x1818,0x1816,0xFC82,");
        StringAssert.Contains(disabled, "ble-service-uuids=0x1826,0x1818,0x1816,");
        Assert.IsFalse(disabled.Contains("0xFC82"));
        Assert.IsFalse(enabled.Contains("manufacturer-data"));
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
        Assert.IsTrue(RideRemoteMessages.TryGetInformation(request, 1.0, out var trainer));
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
