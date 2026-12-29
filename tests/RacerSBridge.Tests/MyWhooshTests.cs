using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

[TestClass]
public sealed class MyWhooshTests
{
    [TestMethod]
    public void AdvertisesOpenBikeControlControllerOnTheLocalNetwork()
    {
        byte[] announcement = OpenBikeControlServer.BuildAnnouncement(IPAddress.Loopback);
        string text = Encoding.ASCII.GetString(announcement);
        string hex = Convert.ToHexString(announcement);

        StringAssert.Contains(text, "_openbikecontrol");
        StringAssert.Contains(text, "_tcp");
        StringAssert.Contains(text, "local");
        StringAssert.Contains(text, "Racer S Virtual");
        StringAssert.Contains(text, "version=1");
        StringAssert.Contains(text, "id=racersbridge-racers-virtual");
        StringAssert.Contains(text, "service-uuids=d273f680-d548-419d-b9d1-fa0472345229");
        StringAssert.Contains(text, "manufacturer=Kettler");
        StringAssert.Contains(text, "model=Racer S");
        StringAssert.Contains(hex, "000000009004"); // TCP port 36868 in the SRV record.
    }

    [TestMethod]
    [DataRow(0x0100u, "010101")]
    [DataRow(0x1000u, "010101")]
    [DataRow(0x0200u, "010201")]
    [DataRow(0x2000u, "010201")]
    public void EncodesPhysicalPaddlesAsVirtualGearChanges(uint mask, string expected)
    {
        Assert.AreEqual(expected, Convert.ToHexString(OpenBikeControlServer.EncodeButtonChange(mask)));
    }

    [TestMethod]
    [DataRow(0x01, "010100")]
    [DataRow(0x02, "010200")]
    public void EncodesGearButtonRelease(int buttonId, string expected)
    {
        Assert.AreEqual(expected, Convert.ToHexString(OpenBikeControlServer.EncodeButtonRelease((byte)buttonId)));
    }

    [TestMethod]
    public async Task SendsReadyStateThenButtonPressAndRelease()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var app = new TcpClient();
        await app.ConnectAsync((IPEndPoint)listener.LocalEndpoint, timeout.Token);
        using var device = await listener.AcceptTcpClientAsync(timeout.Token);
        var buttons = Channel.CreateBounded<uint>(4);
        Task sender = OpenBikeControlServer.SendButtonsAsync(device.GetStream(), buttons.Reader, timeout.Token);
        var stream = app.GetStream();

        await Expect("02FF01");
        Assert.IsTrue(buttons.Writer.TryWrite(0x1000));
        await Expect("010101");
        await Expect("010100");

        timeout.Cancel();
        try
        {
            await sender;
            Assert.Fail("The sender should stop when the session is cancelled.");
        }
        catch (OperationCanceledException)
        {
        }

        async Task Expect(string expected)
        {
            byte[] message = new byte[expected.Length / 2];
            await stream.ReadExactlyAsync(message, timeout.Token);
            Assert.AreEqual(expected, Convert.ToHexString(message));
        }
    }
}
