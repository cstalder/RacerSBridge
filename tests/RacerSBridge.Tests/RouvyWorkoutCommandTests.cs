[TestClass]
public sealed class RouvyWorkoutCommandTests
{
    [DataRow("3F0801100122021064", 100)]
    [DataRow("3F080110022202106A", 106)]
    [DataRow("3F080110072203108901", 137)]
    [DataRow("3F0801100A2203108F01", 143)]
    [DataRow("04188A01", 138)]
    [DataRow("3F08011001220310D804", 600)]
    [TestMethod]
    public void DecodesPowerTarget(string hex, int watts)
    {
        Assert.IsTrue(RideRemoteMessages.TryDecodeCommand(Convert.FromHexString(hex), out var command));
        Assert.AreEqual(watts, command.Watts);
        Assert.IsNull(command.Grade);
        Assert.IsNull(command.GearRatio);
    }

    [DataRow("3F08011002220B200028840340C81D609003", 194)]
    [DataRow("3F08011033220B200028DE0440B60D609003", 303)]
    [DataRow("3F0801100122022801", -1)]
    [TestMethod]
    public void DecodesRouteGradient(string hex, int grade)
    {
        Assert.IsTrue(RideRemoteMessages.TryDecodeCommand(Convert.FromHexString(hex), out var command));
        Assert.AreEqual(grade, command.Grade);
        Assert.IsNull(command.Watts);
    }

    [DataRow("3F08011003220438BC8201", 1.67)]
    [DataRow("3F08011034220438D8CC01", 2.62)]
    [TestMethod]
    public void DecodesRouteGearRatio(string hex, double ratio)
    {
        Assert.IsTrue(RideRemoteMessages.TryDecodeCommand(Convert.FromHexString(hex), out var command));
        Assert.AreEqual(ratio, command.GearRatio);
        Assert.IsNull(command.Watts);
    }

    [TestMethod]
    public void AcceptsPhysicalParametersWithoutChangingPower()
    {
        Assert.IsTrue(RideRemoteMessages.TryDecodeCommand(Convert.FromHexString("3F08011001220650EE0558943C"), out var command));
        Assert.AreEqual(default(RideRemoteMessages.Command), command);
    }
    [DataRow("3F0801100A2203108F")]
    [DataRow("3F0802100122021064")]
    [DataRow("3F08011001220310D904")]
    [TestMethod]
    public void RejectsInvalidOrUnsupportedWorkoutCommand(string hex)
    {
        Assert.IsFalse(RideRemoteMessages.TryDecodeCommand(Convert.FromHexString(hex), out _));
    }
    [DataRow("3F08011001220410646801", true, 100)]
    [DataRow("3F080110012208106450EE0558943C", false, 100)]
    [DataRow("0418643001", true, 100)]
    [TestMethod]
    public void ReportsUnknownFieldsAndStillDecodesKnownPower(string hex, bool expectedUnknown, int watts)
    {
        Assert.IsTrue(RideRemoteMessages.TryDecodeCommand(
            Convert.FromHexString(hex), out var command, out bool hasUnknownFields));
        Assert.AreEqual(expectedUnknown, hasUnknownFields);
        Assert.AreEqual(watts, command.Watts);
    }

}
