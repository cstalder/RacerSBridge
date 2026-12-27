internal static class KettlerPowerTarget
{
    internal const int MinimumWatts = 25;
    internal const int MaximumWatts = 600;
    internal const int MaxStepWatts = 20;

    internal static double EstimateSpeedKmh(double cadenceRpm) => Math.Max(0, cadenceRpm) * 18 / 85;

    internal static (int Target, int Next) Calculate(
        int requestedWatts, double cadenceRpm, int? previousWatts)
    {
        int target = cadenceRpm > 0 ? Math.Clamp(requestedWatts, MinimumWatts, MaximumWatts) : MinimumWatts;
        return LimitChange(target, previousWatts);
    }

    internal static (int Target, int Next) CalculateRoute(int gradeHundredths, double gearRatio, int? previousWatts)
    {
        const double firstGearRatio = 0.75;
        const double wattsPerRatioUnit = 65;
        const double wattsPerGradePercent = 20;
        double gearDelta = Math.Max(0, gearRatio - firstGearRatio);
        double gradePercent = gradeHundredths / 100.0;
        double watts = MinimumWatts + gearDelta * wattsPerRatioUnit + gradePercent * wattsPerGradePercent;
        int target = (int)Math.Round(Math.Clamp(watts, MinimumWatts, MaximumWatts));
        return LimitChange(target, previousWatts);
    }

    private static (int Target, int Next) LimitChange(int target, int? previousWatts)
    {
        int next = previousWatts is int previous
            ? previous + Math.Clamp(target - previous, -MaxStepWatts, MaxStepWatts)
            : MinimumWatts;
        return (target, next);
    }
}
