namespace SE2TARIAN;

internal sealed record Skill(string Id, string Name, string Group, string Reward, bool Live = false,
    string? Requires = null, int RequiredLevel = 0, bool Advanced = false,
    string? AlsoRequires = null, int AlsoRequiredLevel = 0);

internal sealed record TrainingEntry(string Skill, int Level);
internal sealed record JobProfile(string Name, string Skill, int Level, string Work);

internal sealed record TrainingState(int Revision, Dictionary<string, int> Levels,
    Dictionary<string, double> Progress, List<TrainingEntry> Queue, bool Paused = false, string? StartingTrait = null)
{
    public static TrainingState Empty() => new(0, new(), new(), []);
}

internal static class SkillTree
{
    internal const int MaxLevel = 10;

    internal static TrainingState ApplyBackground(TrainingState state, string? trait)
    {
        if (state.StartingTrait is not null || CharacterBackground.Find(trait) is not { } background)
            return state;

        var levels = new Dictionary<string, int>(state.Levels);
        foreach (var grant in background.Grants)
            levels[grant.Skill] = Math.Max(levels.GetValueOrDefault(grant.Skill), grant.Rank);
        var queue = state.Queue.Where(entry => entry.Level > levels.GetValueOrDefault(entry.Skill)).ToList();
        var progress = new Dictionary<string, double>(state.Progress);
        foreach (var grant in background.Grants)
            for (int rank = 1; rank <= grant.Rank; rank++)
                progress.Remove($"{grant.Skill}:{rank}");
        return state with { Levels = levels, Queue = queue, Progress = progress, StartingTrait = background.Name };
    }

    internal static TrainingState RemoveRetiredColonyTraining(TrainingState state)
    {
        static bool Retired(string skill) => skill is "settlement-survey" or "colony-charter" or
            "colony-habitation" or "colony-utilities" or "colony-farm" or "colony-commerce";
        if (!state.Queue.Any(entry => Retired(entry.Skill))) return state;
        return state with { Queue = state.Queue.Where(entry => !Retired(entry.Skill)).ToList() };
    }

    internal static int TrainingBonus(TrainingState state, Skill target) => Math.Min(20,
        Catalog.Where(skill => IsSupport(skill) && skill.Group == target.Group && skill.Id != target.Id)
            .Sum(skill => Math.Clamp(Level(state, skill.Id), 0, MaxLevel)));

    internal static bool IsSupport(Skill skill) => !skill.Live;
    internal static string Benefit(Skill skill) => IsSupport(skill)
        ? $"+1% training speed per rank for other {skill.Group} skills (20% combined cap)"
        : skill.Reward;

    internal const int HandDrillRadiusPercent = 5;
    internal const int GridDrillRadiusPercent = 10;
    internal const int DrillYieldPercent = 5;
    internal const int BackpackPercentPerLevel = 10;

    internal static double BackpackCapacity(double stockCapacity, int level) =>
        stockCapacity + stockCapacity * (BackpackPercentPerLevel * Math.Clamp(level, 0, MaxLevel)) / 100;
    private static readonly int[] RenewableOutputBonuses = [0, 25, 40, 55, 70, 85, 90, 95, 100, 105, 110];
    internal static int RenewableOutputPercent(int level) => RenewableOutputBonuses[Math.Clamp(level, 0, MaxLevel)];
    private static readonly string RenewableOutputReward = "+" + string.Join(" / +", RenewableOutputBonuses.Skip(1).Select(percent => percent + "%")) + " output at L1–10";
    private static readonly int[] BasicSeconds = [600, 1200, 2400, 4800, 9600];
    private static readonly int[] AdvancedSeconds = [21600, 43200, 86400, 172800, 345600];
    public static readonly Skill[] Catalog =
    [
        new("thrust", "Thruster Output", "Propulsion", "+5% thrust / level", true),
        new("hydrogen", "Hydrogen Efficiency", "Propulsion", "5–30% less hydrogen", true),
        new("atmospheric", "Atmospheric Efficiency", "Propulsion", "5–30% less electrical draw", true),
        new("ion", "Ion Efficiency", "Propulsion", "5–30% less electrical draw", true, Requires: "atmospheric", RequiredLevel: 2),
        new("heavy-lift", "Heavy Lift Operations", "Propulsion", "Heavy freight qualification", Requires: "thrust", RequiredLevel: 2, Advanced: true),
        new("battery", "Battery Capacity", "Power", "+5% capacity / level", true),
        new("reactor", "Reactor Efficiency", "Power", "−5% fuel / level"),
        new("wind", "Wind Output", "Power", RenewableOutputReward, true),
        new("solar", "Solar Output", "Power", RenewableOutputReward, true),
        new("gas-generator", "O₂/H₂ Generator Output", "Power", "+5% gas output / level", true),
        new("grid-power", "Power Systems Engineering", "Power", "Advanced station power services", Requires: "battery", RequiredLevel: 3, Advanced: true),
        new("cargo", "Cargo Capacity", "Storage", "+7.5% capacity / level"),
        new("hydrogen-tank", "Hydrogen Tank Capacity", "Storage", "+5% capacity / level", true),
        new("oxygen-tank", "Oxygen Tank Capacity", "Storage", "+5% capacity / level", true),
        new("suit", "Suit Logistics", "Storage", $"+{BackpackPercentPerLevel}% backpack capacity / level", true),
        new("freight", "Freight Operations", "Storage", "Scheduled freight and passenger routes", Requires: "cargo", RequiredLevel: 2, Advanced: true),
        new("detector", "Ore Detection", "Mining", "+5% range / level"),
        new("grid-drill", "Grid Drilling", "Mining", $"+{GridDrillRadiusPercent}% cut radius and +{DrillYieldPercent}% ore yield / level", true),
        new("production", "Production Efficiency", "Production", "−3% eligible recipe inputs / level", true),
        new("bulk", "Bulk Manufacturing", "Production", "+2% production speed per rank on eligible machines", true, Requires: "production", RequiredLevel: 3, Advanced: true),
        new("smelting", "Smelting Throughput", "Production", "+4% ore refining speed per rank on eligible machines", true, Requires: "production", RequiredLevel: 2),
        new("shipyard", "Shipyard Engineering", "Production", "Larger blueprint construction jobs", Requires: "bulk", RequiredLevel: 2, Advanced: true),
        new("hand-drill", "Hand Drill", "Hand tools", $"+{HandDrillRadiusPercent}% cut radius and +{DrillYieldPercent}% ore yield / level", true),
        new("hand-welder", "Hand Welder", "Hand tools", "+5% work per tick / level", true),
        new("hand-grinder", "Hand Grinder", "Hand tools", "+5% work per tick / level", true),
        new("weapons", "Weapons Range", "Defence", "+5% in-game range / level"),
        new("defence", "Defence Operations", "Defence", "Multi-site readiness and defence contracts", Requires: "weapons", RequiredLevel: 2, Advanced: true),
        new("survey", "Surface Observation", "Space agency", "Commission weather and survey stations"),
        new("comms", "Communications", "Space agency", "Commission colony relays"),
        new("air", "Atmospheric Operations", "Space agency", "Certify atmospheric routes", Requires: "survey", RequiredLevel: 2),
        new("space", "Space Agency Operations", "Space agency", "Certify launches and satellite services", Requires: "air", RequiredLevel: 3, Advanced: true),
        new("orbital", "Orbital Networks", "Space agency", "Operate backup relays and orbital freight", Requires: "space", RequiredLevel: 2, Advanced: true),
        new("flight-controls", "Flight Control", "Propulsion", "Tune attitude and braking response", Requires: "thrust", RequiredLevel: 2),
        new("precision-flight", "Precision Flight", "Propulsion", "Qualify precision docking and payload handoffs", Requires: "flight-controls", RequiredLevel: 3, Advanced: true, AlsoRequires: "heavy-lift", AlsoRequiredLevel: 1),
        new("charge-systems", "Charge Systems", "Power", "Increased battery charge input", Requires: "battery", RequiredLevel: 2),
        new("reserve-management", "Reserve Management", "Power", "Backup power dispatch and reserve automation", Requires: "grid-power", RequiredLevel: 2, Advanced: true, AlsoRequires: "charge-systems", AlsoRequiredLevel: 3),
        new("renewables", "Renewable Systems", "Power", "Redundant solar and wind generation services", Requires: "solar", RequiredLevel: 3, Advanced: true, AlsoRequires: "wind", AlsoRequiredLevel: 3),
        new("gas-handling", "Gas Handling", "Storage", "Improved gas transfer throughput", Requires: "hydrogen-tank", RequiredLevel: 2, AlsoRequires: "oxygen-tank", AlsoRequiredLevel: 2),
        new("warehouse", "Warehouse Operations", "Storage", "Reserve and stage cargo for concurrent orders", Requires: "cargo", RequiredLevel: 3),
        new("distribution", "Distribution Networks", "Storage", "Inter-depot scheduling and stock guarantees", Requires: "freight", RequiredLevel: 2, Advanced: true, AlsoRequires: "warehouse", AlsoRequiredLevel: 3),
        new("prospecting", "Resource Surveying", "Mining", "Commission deposit surveys", Requires: "detector", RequiredLevel: 2),
        new("deep-extraction", "Deep Extraction", "Mining", "Qualify deep mining rigs", Requires: "grid-drill", RequiredLevel: 3, Advanced: true, AlsoRequires: "prospecting", AlsoRequiredLevel: 3),
        new("salvage", "Industrial Salvage", "Production", "Improved material recovery from salvage", Requires: "hand-grinder", RequiredLevel: 2),
        new("fabrication", "Specialist Fabrication", "Production", "+4% component production speed per rank on eligible machines", true, Requires: "bulk", RequiredLevel: 3, Advanced: true, AlsoRequires: "production", AlsoRequiredLevel: 4),
        new("yard-logistics", "Yard Logistics", "Production", "Operate concurrent shipyard berths", Requires: "shipyard", RequiredLevel: 2, Advanced: true, AlsoRequires: "warehouse", AlsoRequiredLevel: 3),
        new("field-repair", "Field Repair", "Hand tools", "Improve remote repair throughput", Requires: "hand-welder", RequiredLevel: 3, AlsoRequires: "suit", AlsoRequiredLevel: 2),
        new("recovery-ops", "Field Recovery", "Hand tools", "Qualify large salvage and recovery jobs", Requires: "hand-grinder", RequiredLevel: 3, Advanced: true, AlsoRequires: "field-repair", AlsoRequiredLevel: 2),
        new("tracking", "Target Tracking", "Defence", "Improve in-game turret tracking", Requires: "weapons", RequiredLevel: 2),
        new("defence-logistics", "Defence Logistics", "Defence", "Maintain reserves across defended sites", Requires: "defence", RequiredLevel: 2, Advanced: true, AlsoRequires: "warehouse", AlsoRequiredLevel: 2),
        new("weather", "Atmospheric Surveying", "Space agency", "Qualify a network of weather stations", Requires: "survey", RequiredLevel: 3),
        new("payloads", "Payload Engineering", "Space agency", "Commission mapping and atmospheric payloads", Requires: "space", RequiredLevel: 2, Advanced: true, AlsoRequires: "production", AlsoRequiredLevel: 3),
        new("relay-engineering", "Relay Engineering", "Space agency", "Certify backup ground and satellite links", Requires: "comms", RequiredLevel: 3, Advanced: true, AlsoRequires: "battery", AlsoRequiredLevel: 3),
        new("orbital-logistics", "Orbital Logistics", "Space agency", "Commission stations on orbital supply routes", Requires: "orbital", RequiredLevel: 3, Advanced: true, AlsoRequires: "freight", AlsoRequiredLevel: 2)
    ];
    public static readonly IReadOnlyDictionary<string, string[]> Plans = new Dictionary<string, string[]>
    {
        ["Freight Pilot"] = ["thrust", "thrust", "battery", "cargo", "cargo", "freight", "heavy-lift"],
        ["Industrialist"] = ["production", "production", "production", "battery", "bulk", "bulk", "shipyard"],
        ["Prospector"] = ["detector", "hand-drill", "grid-drill", "cargo"],
        ["Construction Engineer"] = ["hand-welder", "hand-grinder", "suit", "production"],
        ["Port Controller"] = ["comms", "comms", "survey", "survey", "air", "air"],
        ["Mining Crew"] = ["hand-drill", "hand-drill", "grid-drill", "grid-drill", "grid-drill"],
        ["Power Engineer"] = ["solar", "battery", "wind", "solar", "wind", "battery", "gas-generator"],
        ["Yard Technician"] = ["hand-welder", "hand-welder", "hand-welder", "suit", "suit", "production", "production"],
        ["Defence Contractor"] = ["weapons", "weapons", "battery", "defence"],
        ["Space Agency"] = ["survey", "survey", "air", "air", "air", "comms", "space", "space", "orbital"]
    };
    public static readonly JobProfile[] Jobs =
    [
        new("Freight pilot", "thrust", 1, "Cargo and passenger routes"),
        new("Industrialist", "production", 1, "Bulk production orders"),
        new("Prospector", "detector", 1, "Ore surveys and supply orders"),
        new("Construction engineer", "hand-welder", 1, "Repair and yard work"),
        new("Port controller", "comms", 2, "Berth coordination and flight communications"),
        new("Mining crew", "grid-drill", 3, "Extraction and ore deliveries"),
        new("Power engineer", "battery", 2, "Reserve power and vessel servicing"),
        new("Yard technician", "hand-welder", 3, "Hull repairs and yard servicing"),
        new("Defence contractor", "weapons", 1, "Patrol and defence orders"),
        new("Agency pilot", "air", 1, "Flight qualification and payload service")
    ];
    public static Skill? Find(string id) => Catalog.FirstOrDefault(skill => skill.Id == id);
    public static int Seconds(Skill skill, int level)
    {
        if (level <= 3)
            return BasicSeconds[level - 1];
        var schedule = skill.Advanced ? AdvancedSeconds : BasicSeconds;
        int seconds = level <= schedule.Length ? schedule[level - 1]
            : schedule[^1] + (level - schedule.Length) * (schedule[^1] / 2);
        return skill.Id is "solar" or "wind" ? seconds * 2 : seconds;
    }
    public static int Level(TrainingState state, string id) => state.Levels.GetValueOrDefault(id);
    public static IEnumerable<TrainingEntry> Requirements(Skill skill)
    {
        if (skill.Requires is { } first) yield return new(first, skill.RequiredLevel);
        if (skill.AlsoRequires is { } second) yield return new(second, skill.AlsoRequiredLevel);
    }
    public static bool CanTrain(TrainingState state, Skill skill) =>
        Requirements(skill).All(requirement => Level(state, requirement.Skill) >= requirement.Level);
    public static int EfficiencyPercent(int level) => level switch { 1 => 5, 2 => 8, 3 => 12, 4 => 16, 5 => 20, >= 6 => 20 + (Math.Min(level, MaxLevel) - 5) * 2, _ => 0 };

    public static TrainingState Enqueue(TrainingState state, string id)
    {
        if (state.Queue.Count >= 30 || Find(id) is not { } skill)
            return state;
        foreach (var requirement in Requirements(skill))
            while (PlannedLevel(state, requirement.Skill) < requirement.Level)
            {
                var next = Enqueue(state, requirement.Skill);
                if (next == state)
                    return state;
                state = next;
            }
        int level = PlannedLevel(state, id) + 1;
        if (state.Queue.Count >= 30)
            return state;
        return level <= MaxLevel ? state with { Queue = [.. state.Queue, new(id, level)] } : state;
    }

    public static TrainingState EditQueue(TrainingState state, int index, int movement)
    {
        if (index < 0 || index >= state.Queue.Count || movement != 0 &&
            (index + movement < 0 || index + movement >= state.Queue.Count))
            return state;
        var queue = state.Queue.ToList();
        var entry = queue[index];
        queue.RemoveAt(index);
        if (movement != 0)
            queue.Insert(index + movement, entry);
        var forecast = state with { Levels = new Dictionary<string, int>(state.Levels) };
        foreach (var queued in queue)
        {
            if (Find(queued.Skill) is not { } skill || !CanTrain(forecast, skill) || Level(forecast, queued.Skill) + 1 != queued.Level)
                return state;
            forecast.Levels[queued.Skill] = queued.Level;
        }
        return state with { Queue = queue };
    }

    public static TrainingState QueuePlan(TrainingState state, IReadOnlyList<string> plan)
    {
        var targets = new Dictionary<string, int>();
        foreach (string id in plan)
        {
            int target = targets.GetValueOrDefault(id) + 1;
            targets[id] = target;
            if (PlannedLevel(state, id) < target)
                state = Enqueue(state, id);
        }
        return state;
    }

    private static int PlannedLevel(TrainingState state, string id) => Math.Max(Level(state, id),
        state.Queue.Where(entry => entry.Skill == id).Select(entry => entry.Level).DefaultIfEmpty().Max());

    public static TrainingState Advance(TrainingState state, double seconds)
    {
        if (state.Paused || state.Queue.FirstOrDefault() is not { } entry ||
            Find(entry.Skill) is not { } skill || !CanTrain(state, skill) || seconds <= 0)
            return state;
        var levels = new Dictionary<string, int>(state.Levels);
        var progress = new Dictionary<string, double>(state.Progress);
        string key = $"{entry.Skill}:{entry.Level}";
        double total = progress.GetValueOrDefault(key) + seconds * (100 + TrainingBonus(state, skill)) / 100;
        if (total < Seconds(skill, entry.Level))
        {
            progress[key] = total;
            return state with { Progress = progress };
        }
        progress.Remove(key);
        levels[entry.Skill] = Math.Max(levels.GetValueOrDefault(entry.Skill), entry.Level);
        return state with { Levels = levels, Progress = progress, Queue = state.Queue.Skip(1).ToList() };
    }
}


