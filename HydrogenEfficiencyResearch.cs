namespace SE2TARIAN;

internal readonly record struct HydrogenEfficiencyProgress(int Level, int BonusPercent, double Seconds,
    int TargetSeconds, int NextCheckpoint)
{
    public bool IsMaxLevel => TargetSeconds == 0;
}

internal static class HydrogenEfficiencyResearch
{
    private const string Prefix = "Hydrogen efficiency checkpoint ";
    private const string VerificationPrefix = "Hydrogen efficiency verification ";
    private static readonly int[] TierSeconds = [360, 1080, 2400, 5400];
    private static readonly int[] Bonuses = [5, 8, 12, 16, 20];

    public static string Checkpoint(int number) => Prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static bool IsCheckpoint(string task) => task.StartsWith(Prefix, StringComparison.Ordinal);
    public static string Verification(int level) => VerificationPrefix + level.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static bool IsVerification(string task) => task.StartsWith(VerificationPrefix, StringComparison.Ordinal);

    public static double? FuelSavings(GroundFinding baseline, GroundFinding repeat) =>
        baseline.HydrogenLitres is > 0 && repeat.HydrogenLitres is > 0 && baseline.Seconds > 0 && repeat.Seconds > 0
            ? 1 - (repeat.HydrogenLitres.Value / repeat.Seconds) / (baseline.HydrogenLitres.Value / baseline.Seconds)
            : null;

    public static bool Verifies(double? savings, int bonusPercent) =>
        savings is double measured && Math.Abs(measured - bonusPercent / 100.0) <= 0.01;

    public static HydrogenEfficiencyProgress Read(IReadOnlyList<GroundFinding> findings)
    {
        var baseline = findings.FirstOrDefault(finding => finding.Task == GroundResearch.Lab);
        if (baseline is null)
            return new(0, 0, 0, 0, 1);
        var repeat = findings.FirstOrDefault(finding => finding.Task == GroundResearch.LabVerification);
        if (repeat is null || !Verifies(FuelSavings(baseline, repeat), Bonuses[0]))
            return new(1, Bonuses[0], 0, 0, 1);

        double seconds = 0;
        int next = 1;
        foreach (var finding in findings)
        {
            if (!IsCheckpoint(finding.Task))
                continue;
            if (int.TryParse(finding.Task.AsSpan(Prefix.Length), out int number) && number >= next && number < int.MaxValue)
                next = number + 1;
            if (double.IsFinite(finding.Seconds) && finding.Seconds > 0)
                seconds += Math.Min(finding.Seconds, GroundResearch.BurnDurationSeconds);
        }

        int tier = 0;
        while (tier < TierSeconds.Length && seconds >= TierSeconds[tier])
            seconds -= TierSeconds[tier++];
        return new(tier + 1, Bonuses[tier], seconds, tier < TierSeconds.Length ? TierSeconds[tier] : 0, next);
    }
}
