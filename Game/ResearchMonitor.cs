using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ResearchMonitor
{
    private sealed record Registry(string Key, IReadOnlyList<ResearchAsset> Assets);
    private sealed record Request(string Key, ResearchRole Role, Entity? ControlledGrid, int? NearbyGrid);
    private sealed record Reading(string Key, double Time, IReadOnlyList<DashboardRow> Rows);
    private sealed record Result(string Key, ResearchAsset? Asset, string? Status);
    private sealed record WorldKey(Session Session, string? Container, string? Key);
    private static Registry? _registry;
    private static Request? _request;
    private static Reading? _reading;
    private static Result? _result;
    private static WorldKey? _worldKey;
    private static double _nextKeyRead;
    private static double _nextScan;
    private static Registry? _lastRegistry;
    private static bool _baseWasLive;

    public static string? ReadWorldKey(Session? session, string? container)
    {
        var world = Volatile.Read(ref _worldKey);
        return world is not null && ReferenceEquals(world.Session, session) && world.Container == container ? world.Key : null;
    }

    public static void SetRegistry(string? key, IReadOnlyList<ResearchAsset> assets)
    {
        var previous = Volatile.Read(ref _registry);
        if (key is null)
            Volatile.Write(ref _registry, null);
        else if (previous?.Key != key || !previous.Assets.SequenceEqual(assets))
            Volatile.Write(ref _registry, new Registry(key, assets.ToArray()));
    }

    public static void Designate(string key, ResearchRole role, Entity? controlledGrid, int? nearbyGrid) =>
        Interlocked.Exchange(ref _request, new Request(key, role, controlledGrid, nearbyGrid));

    public static IReadOnlyList<ResearchAsset> Registered(string key)
    {
        var registry = Volatile.Read(ref _registry);
        return registry?.Key == key ? registry.Assets : [];
    }

    public static (ResearchAsset? Asset, string? Status) TakeResult(string? key)
    {
        var result = Interlocked.Exchange(ref _result, null);
        return result is not null && result.Key == key ? (result.Asset, result.Status) : default;
    }

    public static IReadOnlyList<DashboardRow> Read(string? key, double now)
    {
        var sample = Volatile.Read(ref _reading);
        return sample is not null && sample.Key == key && now - sample.Time < 5
            ? sample.Rows : [];
    }

    // Only the authoritative server scene thread reads the grid and its resources.
    public static void Tick(Session server, string? container, double now)
    {
        var world = Volatile.Read(ref _worldKey);
        if (world is null || !ReferenceEquals(world.Session, server) || world.Container != container)
        {
            Volatile.Write(ref _reading, null);
            _lastRegistry = null;
            _baseWasLive = false;
        }
        if (world is null || !ReferenceEquals(world.Session, server) || world.Container != container ||
            (world.Key is null && now >= _nextKeyRead))
        {
            string? latest = MemoryIdentity.Compose(container);
            _nextKeyRead = now + 1;
            if (world is null || !ReferenceEquals(world.Session, server) || world.Container != container || world.Key != latest)
            {
                world = new WorldKey(server, container, latest);
                Volatile.Write(ref _worldKey, world);
            }
        }
        string? key = world.Key;
        if (key is null)
            return;
        GroundTrialMonitor.Tick(server, key, now);

        var registry = Volatile.Read(ref _registry);
        var request = Interlocked.Exchange(ref _request, null);
        if (request?.Key == key)
        {
            var entity = EngineeringGrid.Validate(server, request.ControlledGrid);
            if (entity is null && request.NearbyGrid is int id)
                entity = Find(server, [id], out _).GetValueOrDefault(id);
            var grid = entity?.TryGet<CubeGridComponent>();
            int gridId = entity is null ? -1 : GridHelper.GetGridId(entity.Data);
            string? name = grid?.DisplayName.EvaluateText();
            var asset = gridId >= 0 && !string.IsNullOrWhiteSpace(name) ? new ResearchAsset(gridId, name, request.Role) : null;
            Volatile.Write(ref _result, new Result(key, asset, asset is null
                ? "Engineer, no eligible named grid was found." : null));
        }

        if (ReferenceEquals(_lastRegistry, registry) && now < _nextScan)
            return;
        if (!ReferenceEquals(_lastRegistry, registry))
            _baseWasLive = false;
        _lastRegistry = registry;
        _nextScan = now + 2;
        if (registry?.Key != key || registry.Assets.Count == 0)
        {
            Volatile.Write(ref _reading, null);
            return;
        }

        var found = Find(server, registry.Assets.Select(asset => asset.GridKey).ToHashSet(), out bool partial);
        var rows = new List<DashboardRow>();
        bool baseLive = false;
        foreach (var asset in registry.Assets.TakeLast(2).OrderByDescending(asset => asset.Role))
        {
            if (!found.TryGetValue(asset.GridKey, out var entity) || entity.TryGet<CubeGridComponent>() is not { } grid)
            {
                rows.Add(new(asset.Name, partial ? "Partial scan" : "Offline", Heading: true));
                continue;
            }
            var resources = ResourceTelemetry.Capture(grid);
            var name = grid.DisplayName.EvaluateText();
            rows.Add(new(name ?? asset.Name, $"{asset.Role} · LIVE", Heading: true, Positive: true));
            if (resources.Partial)
                rows.Add(new("Resource scan incomplete"));
            else
                rows.AddRange(DashboardRow.Resources(resources.BatteryStoredMWh, resources.BatteryCapacityMWh,
                    resources.BatteryChargeMW, resources.BatteryDischargeMW, resources.HydrogenFraction, resources.OxygenFraction));
            baseLive |= asset.Role == ResearchRole.Base;
        }
        if (baseLive && !_baseWasLive)
            Log.Write("Research base monitoring attached to the authoritative grid.");
        _baseWasLive = baseLive;
        Volatile.Write(ref _reading, new Reading(key, now, rows));
    }

    internal static Dictionary<int, Entity> Find(Session server, HashSet<int> ids, out bool partial)
    {
        var found = new Dictionary<int, Entity>();
        partial = false;
        long start = Stopwatch.GetTimestamp();
        int count = 0;
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++count > 4096 || (count % 64 == 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds > 2))
            {
                partial = true;
                break;
            }
            int id = GridHelper.GetGridId(entity.Data);
            if (ids.Contains(id))
                found.TryAdd(id, entity);
            if (found.Count == ids.Count)
                break;
        }
        return found;
    }

}
