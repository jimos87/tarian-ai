namespace SE2TARIAN;

internal enum StorageExperiment { Battery, Hydrogen, Oxygen }
internal readonly record struct BlockProgress(int Level, double Seconds, int NextCheckpoint);

internal sealed record BlockResearch(ResearchSection Section, string Name, string Station, string Reward,
    StorageExperiment? Available = null)
{
    public static readonly IReadOnlyList<BlockResearch> Catalog =
    [
        new(ResearchSection.Propulsion, "Hydrogen efficiency", "Jet Propulsion Lab", "Less hydrogen"),
        new(ResearchSection.Propulsion, "Hydrogen thrust", "Jet Propulsion Lab", "More thrust"),
        new(ResearchSection.Propulsion, "Atmospheric efficiency", "Atmospheric Flight Lab", "Less power"),
        new(ResearchSection.Propulsion, "Atmospheric thrust", "Atmospheric Flight Lab", "More thrust"),
        new(ResearchSection.Propulsion, "Ion efficiency", "Ion Propulsion Lab", "Less power"),
        new(ResearchSection.Power, "Batteries", "Battery Test Station", "+5% stored energy / level", StorageExperiment.Battery),
        new(ResearchSection.Power, "Reactors", "Reactor Test Station", "−5% fuel use / level"),
        new(ResearchSection.Power, "Wind turbines", "Wind Turbine Test Station", "+5% output / level"),
        new(ResearchSection.Power, "Solar panels", "Solar Test Station", "+5% output / level"),
        new(ResearchSection.Storage, "Cargo containers", "Cargo Test Station", "+7.5% capacity / level"),
        new(ResearchSection.Storage, "Hydrogen tanks", "Hydrogen Tank Test Station", "+5% capacity / level", StorageExperiment.Hydrogen),
        new(ResearchSection.Storage, "Oxygen tanks", "Oxygen Tank Test Station", "+5% capacity / level", StorageExperiment.Oxygen),
        new(ResearchSection.Mining, "Ore detectors", "Ore Detector Test Station", "+5% detection range / level"),
        new(ResearchSection.Mining, "Drills", "Excavation Lab", "+10% cutting radius / level"),
        new(ResearchSection.Production, "Production blocks", "Production Test Station", "−3% recipe input / level"),
        new(ResearchSection.Weapons, "Weapons", "Weapons Test Station", "+5% in-game range / level")
    ];

    public static readonly int[] LevelSeconds = [120, 360, 1080, 2400, 5400];
    public string Checkpoint(int number) => $"Equipment trial · {Name} · {number}";

    public BlockProgress ReadProgress(IReadOnlyList<GroundFinding> findings)
    {
        string prefix = $"Equipment trial · {Name} · ";
        double seconds = 0;
        int next = 1;
        foreach (var finding in findings)
        {
            if (!finding.Task.StartsWith(prefix, StringComparison.Ordinal) ||
                !int.TryParse(finding.Task.AsSpan(prefix.Length), out int checkpoint) ||
                checkpoint < 1 || checkpoint == int.MaxValue ||
                !double.IsFinite(finding.Seconds) || finding.Seconds <= 0)
                continue;
            next = Math.Max(next, checkpoint + 1);
            seconds += Math.Min(finding.Seconds, 120);
        }
        int level = 0;
        while (level < LevelSeconds.Length && seconds >= LevelSeconds[level])
            seconds -= LevelSeconds[level++];
        return new(level, seconds, next);
    }
}
