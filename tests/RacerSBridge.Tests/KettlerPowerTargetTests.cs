[TestClass]
public sealed class KettlerPowerTargetTests
{
    [DataRow(100, 85.0, 100, 100)]
    [DataRow(143, 85.0, 143, 143)]
    [DataRow(300, 85.0, 300, 300)]
    [DataRow(650, 85.0, 600, 600)]
    [DataRow(10, 85.0, 25, 25)]
    [TestMethod]
    public void RequestedWattsAreUsedWithinTheBikeLimits(int requested, double rpm, int previous, int expected)
    {
        Assert.AreEqual((expected, expected), KettlerPowerTarget.Calculate(requested, rpm, previous));
    }

    [DataRow(0, 0.75, 30, 25, 25)]
    [DataRow(200, 0.70, 65, 65, 65)]
    [DataRow(-200, 0.75, 35, 25, 25)]
    [DataRow(200, 0.75, 25, 65, 45)]
    [DataRow(400, 0.75, 25, 105, 45)]
    [DataRow(400, 1.67, 100, 165, 120)]
    [DataRow(0, 3.44, 200, 200, 200)]
    [DataRow(0, 4.2308, 251, 251, 251)]
    [DataRow(1000, 4.23, 431, 451, 451)]
    [DataRow(4000, 4.23, 595, 600, 600)]
    [DataRow(0, 5.0, 301, 301, 301)]
    [TestMethod]
    public void RoutePowerDependsOnGradeAndGear(int grade, double ratio, int previous, int target, int next)
    {
        Assert.AreEqual((target, next), KettlerPowerTarget.CalculateRoute(grade, ratio, previous));
    }

    [TestMethod]
    public void RepeatedPowerCommandKeepsTheSameTargetAndRampsTheWrite()
    {
        int? previous = null;
        foreach (int expected in new[] { 25, 45, 65, 85, 105, 125, 143, 143 })
        {
            var (target, next) = KettlerPowerTarget.Calculate(143, 85, previous);
            Assert.AreEqual(143, target);
            Assert.AreEqual(expected, next);
            previous = next;
        }
    }

    [TestMethod]
    public void PowerDropRampsDownAndStoppingUsesMinimumLoad()
    {
        Assert.AreEqual((100, 130), KettlerPowerTarget.Calculate(100, 85, 150));
        Assert.AreEqual((25, 100), KettlerPowerTarget.Calculate(120, 0, 120));
    }
}
