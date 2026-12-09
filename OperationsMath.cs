namespace SE2TARIAN;

internal static class RefiningAllocation
{
    internal static int ShareRuns(int remainingRuns, int workersLeft) =>
        remainingRuns > 0 && workersLeft > 0 ? 1 + (remainingRuns - 1) / workersLeft : 0;
}

internal readonly record struct StockBalance(double Storage, double AssemblerOutput, double Scheduled = 0)
{
    public double OnHand => Storage + AssemblerOutput;
    public double Missing(double target) => Math.Max(0, target - OnHand);
    public double NotYetQueued(double target) => Math.Max(0, target - OnHand - Scheduled);
}

internal static class OperationsMath
{
    public static double RecipeInput(double amount, int level) => amount * (100 - 3 * Math.Clamp(level, 0, 5)) / 100;

    public static double GasGeneratorThroughput(double baseline, int level) =>
        baseline * (100 + 5 * Math.Clamp(level, 0, 5)) / 100;

    public static string LiftStatus(double? ratio) => ratio switch
    {
        < 1 => "TOO HEAVY",
        < 1.25 => "LOW LIFT RESERVE",
        >= 1.25 => "LIFT OK",
        _ => "LIFT READING UNAVAILABLE"
    };
}
