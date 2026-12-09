using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class StorageTrialMonitor
{
    private sealed record Reading(string Key, IReadOnlyDictionary<StorageExperiment, DashboardRow[]> Rows);
    private static Reading? _reading;
    private static Session? _session;
    private static string? _key;
    private static System.Runtime.CompilerServices.ConditionalWeakTable<ResourceContainerComponent, object> _applied = new();
    private static readonly object Applied = new();
    internal static readonly BlockResearch[] Branches = BlockResearch.Catalog.Where(branch => branch.Available.HasValue).ToArray();
    internal static readonly HashSet<string> StationNames = Branches.Select(branch => branch.Station).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static Feature _feature = null!;

    public static void Declare() => _feature = Feature.Define("TARIAN Capacity Research", _ => { });

    public static void Tick(Session server, string key, IReadOnlyDictionary<string, CubeGridComponent?> stations,
        bool partial, IReadOnlyList<GroundFinding> saved) =>
        _feature.Run(() => Sample(server, key, stations, partial, saved));

    public static IReadOnlyList<DashboardRow> Read(string? key, StorageExperiment kind)
    {
        var reading = Volatile.Read(ref _reading);
        if (!_feature.On)
            return [new("Capacity research unavailable")];
        return reading is not null && reading.Key == key && reading.Rows.TryGetValue(kind, out var rows)
            ? rows : [new("Waiting for station readings")];
    }

    private static void Sample(Session server, string key, IReadOnlyDictionary<string, CubeGridComponent?> stations,
        bool partial, IReadOnlyList<GroundFinding> saved)
    {
        if (!ReferenceEquals(server, _session) || _key != key)
        {
            _session = server;
            _key = key;
            _applied = new();
        }
        var rows = new Dictionary<StorageExperiment, DashboardRow[]>();
        var levels = Branches.Select(branch =>
        {
            string id = branch.Available switch
            {
                StorageExperiment.Battery => "battery", StorageExperiment.Hydrogen => "hydrogen-tank", _ => "oxygen-tank"
            };
            return new BlockProgress(SkillTrainingMonitor.Level(key, id, branch.ReadProgress(saved).Level), 0, 0);
        }).ToArray();
        if (levels.Any(level => level.Level > 0))
            ApplyWorldCapacity(server, levels, RewardEligibility.Capture(server, key));
        for (int i = 0; i < Branches.Length; i++)
        {
            var branch = Branches[i];
            var kind = branch.Available!.Value;
            var list = new List<DashboardRow>();
            var progress = levels[i];
            list.Add(new("Research level", $"{progress.Level}/{SkillTree.MaxLevel}"));
            rows[kind] = SampleStation(branch, kind, progress, stations, partial, list);
        }
        Volatile.Write(ref _reading, new Reading(key, rows));
    }

    private static void ApplyWorldCapacity(Session server, IReadOnlyList<BlockProgress> levels, RewardEligibility eligibility)
    {
        foreach (var entity in server.GetEntitiesOfType<ResourceContainerComponent>())
        {
            if (entity.TryGet<ResourceContainerComponent>() is not { } store)
                continue;
            for (int i = 0; i < Branches.Length; i++)
            {
                if (levels[i].Level == 0 || !ResourceTelemetry.Matches(store, Branches[i].Available!.Value))
                    continue;
                if (eligibility.Includes(entity))
                {
                    ApplyCapacity(store, levels[i].Level);
                    _applied.GetValue(store, _ => Applied);
                }
                else if (_applied.Remove(store))
                    ApplyCapacity(store, 0);
                break;
            }
        }
    }

    private static void ApplyCapacity(ResourceContainerComponent store, int level)
    {
        var resource = store.ResourceEntity;
        ref readonly var live = ref resource.GetReadPtr<ResourceContainerComponent.ResourceContainerData>();
        var capacity = (FixedPoint)((double)live.Definition.Value.MaxCapacity * (1 + level * 0.05));
        if (capacity <= 0 || capacity == live.MaxCapacity)
            return;
        ref var data = ref resource.GetWritePtr<ResourceContainerComponent.ResourceContainerData>();
        data.MaxCapacity = capacity;
        data.CurrentChargeValue = FixedPoint.Clamp(data.CurrentChargeValue, 0, capacity);
    }

    private static DashboardRow[] SampleStation(BlockResearch branch, StorageExperiment kind, BlockProgress progress,
        IReadOnlyDictionary<string, CubeGridComponent?> stations, bool partial,
        List<DashboardRow> rows)
    {
        if (partial)
        {
            rows.Add(new("Waiting for station scan"));
            return rows.ToArray();
        }
        if (!stations.TryGetValue(branch.Station, out var grid) || grid is null)
        {
            rows.Add(new("Optional capacity readout", stations.ContainsKey(branch.Station) ? "Multiple matching stations" : "No test station loaded"));
            return rows.ToArray();
        }
        var store = FindStore(grid, kind);
        if (store is null)
        {
            rows.Add(new(kind == StorageExperiment.Battery ? "Commissioning · Enable one battery on this grid"
                : "Commissioning · Enable one matching gas tank on this grid"));
            return rows.ToArray();
        }

        var resourceEntity = store.ResourceEntity;
        var data = resourceEntity.GetReadPtr<ResourceContainerComponent.ResourceContainerData>();
        double stock = (double)data.Definition.Value.MaxCapacity;
        const double kilojoulesPerMWh = 3_600_000;
        double divisor = kind == StorageExperiment.Battery ? kilojoulesPerMWh : 1;
        string unit = kind == StorageExperiment.Battery ? "MWh" : "L";
        rows.Add(new("Stock capacity", $"{stock / divisor:N3} {unit}"));
        rows.Add(new("Live station capacity", $"{(double)store.MaxChargeValue / divisor:N3} {unit}",
            Positive: progress.Level > 0));
        if (progress.Level > 0)
            rows.Add(new("Study report", $"+{progress.Level * 5}% capacity", Positive: true));
        rows.Add(new("Train via Skills"));
        return rows.ToArray();
    }

    internal static ResourceContainerComponent? FindStore(CubeGridComponent grid, StorageExperiment kind)
    {
        ResourceContainerComponent? found = null;
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        if (blocks.Length > 4096)
            return null;
        foreach (var block in blocks)
        {
            if (block is not PowerableBlockComponent { Enabled: true })
                continue;
            foreach (var component in block.Entity.Components)
            {
                if (component is not ResourceContainerComponent store || !ResourceTelemetry.Matches(store, kind))
                    continue;
                if (found is not null)
                    return null;
                found = store;
            }
        }
        return found;
    }
}

