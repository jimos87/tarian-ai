namespace SE2TARIAN;

internal sealed record GroundFinding(string Task, int GridId, int Samples, double Seconds,
    double? AirDensity, double? GravityG, double? HydrogenLitres, double? ThrustNewtons,
    double? HydrogenCapacityLitres = null)
{
    public double? EstimatedFullTankSeconds =>
        HydrogenCapacityLitres is > 0 && HydrogenLitres is > 0 && Seconds > 0
            ? HydrogenCapacityLitres * Seconds / HydrogenLitres
            : null;
}

internal sealed class GroundResearch
{
    public const string Temperate = "Temperate Station";
    public const string Mountain = "Mountain Station";
    public const string Lab = "Jet Propulsion Lab";
    public const string LabVerification = "Jet Propulsion Lab reward check";
    public const string LabHalfThrottle = "Hydrogen · Half throttle";
    public const int BurnDurationSeconds = 120;
    public const int HydrogenSavingsPercent = 5;
    public static readonly IReadOnlyList<string> Names = [Temperate, Mountain, Lab];

    private readonly Dictionary<string, AirRun> _air = new(StringComparer.Ordinal);
    private BurnRun? _burn;
    private BurnRun? _armed;
    private string? _restartReason;
    public double? BurnSecondsRemaining => _burn is { } burn
        ? Math.Max(0, BurnDurationSeconds - (burn.Last - burn.Start)) : null;
    public double? BurnHydrogenUsed => _burn is { } burn ? burn.Initial - burn.Litres : null;
    private sealed record AirRun(int Grid, double Start, double Last, int Count, double Air, double Gravity);
    private sealed record BurnRun(int Grid, double Start, double Last, double Capacity, double Initial,
        double Litres, double Force, int Count);

    public static bool Qualified(IEnumerable<GroundFinding> findings) =>
        Names.All(name => findings.Any(finding => finding.Task == name));

    public static bool IsPropulsionTrial(string task) =>
        task is Lab or LabVerification or LabHalfThrottle || HydrogenEfficiencyResearch.IsCheckpoint(task)
        || HydrogenEfficiencyResearch.IsVerification(task);

    public void Pause(string name)
    {
        _air.Remove(name);
        if (name == Lab)
        {
            _burn = null;
            _armed = null;
            _restartReason = null;
        }
    }

    public (string Status, GroundFinding? Finding) ObserveAtmosphere(string name, int grid, double time,
        double air, double gravity)
    {
        if (!double.IsFinite(air) || !double.IsFinite(gravity) || air < 0 || gravity < 0)
        {
            Pause(name);
            return ("Atmospheric telemetry unavailable", null);
        }
        if (!_air.TryGetValue(name, out var run) || run.Grid != grid || time - run.Last > 4 || time < run.Last)
            run = new AirRun(grid, time, time, 1, air, gravity);
        else if (time - run.Last >= 0.9)
            run = run with { Last = time, Count = run.Count + 1, Air = run.Air + air, Gravity = run.Gravity + gravity };
        _air[name] = run;
        if (time - run.Start < 9 || run.Count < 10)
            return ($"Collecting atmosphere · {Math.Min(run.Count, 10)}/10 readings", null);
        return ("Atmosphere measured", new GroundFinding(name, grid, run.Count, time - run.Start,
            run.Air / run.Count, run.Gravity / run.Count, null, null));
    }

    public (string Status, GroundFinding? Finding) ObserveBurn(int grid, double time, double capacity,
        double litres, bool atTarget, double force, bool requireArmed = false,
        bool halfThrottle = false, bool idle = true)
    {
        string target = halfThrottle ? "50% thrust override" : "full thrust override";
        if (!double.IsFinite(capacity) || !double.IsFinite(litres) || capacity <= 0 || litres < 0 || litres > capacity)
        {
            Pause(Lab);
            return ("Hydrogen tank reading unavailable", null);
        }
        if (_burn is { } previous)
        {
            if (previous.Grid != grid || Math.Abs(capacity - previous.Capacity) > 0.01)
                return InterruptBurn("Test hardware changed");
            if (time - previous.Last > 4 || time < previous.Last)
                return InterruptBurn("Telemetry interrupted");
            if (litres > previous.Litres + 0.01)
                return InterruptBurn("Tank refilled during the burn");
        }
        if (_burn is null)
        {
            if (!atTarget || !double.IsFinite(force) || force <= 0)
            {
                if (litres <= 0)
                {
                    _armed = null;
                    return ("Add hydrogen to the isolated tank", null);
                }
                if (!idle)
                    return (_restartReason ?? (_armed is null ? $"Switch off thrust before setting {target}" : $"Set {target}"), null);
                _restartReason = null;
                _armed = new BurnRun(grid, time, time, capacity, litres, litres, 0, 0);
                return ($"Tank ready · set {target}", null);
            }
            if (_restartReason is { } reason)
                return (reason, null);
            if (_armed is { } armed && armed.Grid == grid && armed.Capacity == capacity && time >= armed.Last &&
                time - armed.Last <= 4 && litres > 0 && litres <= armed.Initial)
                _burn = armed with { Last = time, Litres = litres, Force = force, Count = 1 };
            else if (requireArmed && litres > 0)
                return ($"Switch off thrust briefly, then set {target}", null);
            else if (litres > 0)
                _burn = new BurnRun(grid, time, time, capacity, litres, litres, force, 1);
            else
                return ("Add hydrogen to the isolated tank", null);
            _armed = null;
            return ("Burn started", null);
        }

        var run = _burn;
        double elapsed = time - run.Start;
        bool depleted = litres <= 0.001;
        if (elapsed >= 10 && run.Initial - litres <= 0.01)
            return InterruptBurn("No hydrogen drain detected · check the generator and tank");
        if (!depleted && (!atTarget || !double.IsFinite(force) || force < run.Force * 0.95 || force > run.Force * 1.05))
        {
            return InterruptBurn("Thrust changed during the burn");
        }
        if (depleted || elapsed >= BurnDurationSeconds)
        {
            Pause(Lab);
            double consumed = run.Initial - litres;
            if (run.Count < 3 || consumed <= 0)
                return InterruptBurn("No valid fuel measurement");
            return ("Burn complete", new GroundFinding(Lab, grid, run.Count + 1, elapsed,
                null, null, consumed, run.Force, run.Capacity));
        }
        if (time > run.Last)
            _burn = run with { Last = time, Litres = litres, Count = run.Count + 1 };
        return ($"Burn running · {litres / capacity:P1} H2 · {elapsed:0}/{BurnDurationSeconds} s", null);
    }

    private (string Status, GroundFinding? Finding) InterruptBurn(string reason)
    {
        Pause(Lab);
        _restartReason = $"{reason} · switch off thrust to retry";
        return (_restartReason, null);
    }
}
