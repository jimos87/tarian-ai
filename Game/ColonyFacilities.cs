using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.Respawn;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ColonyFacilities
{
    internal sealed record Facility(ResearchRole Role, string Label);
    internal static readonly Facility[] Roles =
    [
        new(ResearchRole.PowerPlant, "Power plant"),
        new(ResearchRole.CommsStation, "Comms station"),
        new(ResearchRole.SupplyDepot, "Supply depot"),
        new(ResearchRole.CivilianShelter, "Civilian shelter"),
        new(ResearchRole.ColonyOutpost, "Research outpost")
    ];

    private sealed record Snapshot(string Key, DashboardRow[] Rows);
    private static Snapshot? _snapshot;
    private static Feature _feature = null!;
    private sealed record Request(string Key, GridContact Grid, ResearchRole Role, string? Container);
    internal sealed record Result(string Key, ResearchAsset? Asset, string Message);
    private static Request? _request;
    private static Result? _result;

    public static void Designate(string key, GridContact grid, ResearchRole role, string? container) =>
        Interlocked.Exchange(ref _request, new Request(key, grid, role, container));

    public static Result? TakeResult() => Interlocked.Exchange(ref _result, null);

    public static void Declare() => _feature = Feature.Define("TARIAN Colony Facilities", _ => { });

    public static GridContact[] Nearby(Session? client) =>
        ((Awareness.Read(client, HudMode.OnFoot) ?? Awareness.Read(client, HudMode.Cockpit))?.Contacts ?? [])
        .Where(contact => contact.IsStatic && contact.GridId >= 0 && contact.Metres <= 50).ToArray();

    public static IReadOnlyList<DashboardRow> Read(string key)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        return snapshot?.Key == key ? snapshot.Rows : [];
    }

    public static void Tick(Session server, string key) => _feature.Run(() =>
    {
        var assets = ResearchMonitor.Registered(key).Where(asset => Roles.Any(role => role.Role == asset.Role)).ToArray();
        var request = Interlocked.Exchange(ref _request, null);
        var ids = assets.Select(asset => asset.GridKey).ToHashSet();
        if (request?.Key == key)
            ids.Add(request.Grid.GridId);
        if (ids.Count == 0)
        {
            Volatile.Write(ref _snapshot, new Snapshot(key, []));
            return;
        }
        var grids = ResearchMonitor.Find(server, ids, out bool partial);
        if (request?.Key == key)
        {
            var entity = grids.GetValueOrDefault(request.Grid.GridId);
            var grid = entity?.TryGet<CubeGridComponent>();
            var physics = entity?.Components.OfType<GridPhysicsComponent>().FirstOrDefault();
            var asset = grid is not null && physics?.GridMotionType == BodyArgs.Motion.Static
                ? new ResearchAsset(request.Grid.GridId, request.Grid.Name, request.Role, request.Container) : null;
            Volatile.Write(ref _result, new Result(key, asset, asset is null ? "Grid unavailable. Move closer and rescan." : "Saving designation…"));
        }
        var rows = new List<DashboardRow>();
        foreach (var asset in assets)
        {
            string role = Roles.First(item => item.Role == asset.Role).Label;
            if (!grids.TryGetValue(asset.GridKey, out var entity) || entity.TryGet<CubeGridComponent>() is not { } grid)
            {
                rows.Add(new($"{asset.Name} · {role}", partial ? "Scan incomplete" : "Grid unavailable"));
                continue;
            }

            string status = Inspect(grid, asset);
            rows.Add(new($"{grid.DisplayName.EvaluateText()} · {role}", status));
        }
        Volatile.Write(ref _snapshot, new Snapshot(key, rows.ToArray()));
    });

    private static string Inspect(CubeGridComponent grid, ResearchAsset asset)
    {
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        if (blocks.Length > 4096)
            return "Grid exceeds equipment scan limit";

        int generators = 0, batteries = 0, antennas = 0, respawn = 0, containers = 0;
        foreach (var block in blocks)
        {
            if (block is null)
                continue;
            var entity = block.Entity;
            if (asset.Role == ResearchRole.SupplyDepot && asset.Container is { } name &&
                block is FunctionalBlockComponent functional &&
                string.Equals(functional.DisplayName.RawText?.Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                entity.FirstOrDefault<InventoryComponent>() is not null)
                containers++;
            if (entity.TryGet<WindTurbineComponent>() is not null || entity.TryGet<SolarGeneratorComponent>() is not null)
                generators++;
            if (entity.TryGet<AntennaComponent>() is not null)
                antennas++;
            if (entity.TryGet<RespawnPointComponent>() is not null)
                respawn++;
            foreach (var component in entity.Components)
                if (component is ResourceContainerComponent store && ResourceTelemetry.Matches(store, StorageExperiment.Battery))
                    batteries++;
        }

        return asset.Role switch
        {
            ResearchRole.PowerPlant when generators == 0 => "Add a solar panel or wind turbine",
            ResearchRole.PowerPlant when batteries == 0 => "Add a battery",
            ResearchRole.PowerPlant => $"Equipment detected · {generators} generators · {batteries} batteries",
            ResearchRole.CommsStation => antennas > 0 ? $"Equipment detected · {antennas} antennas" : "Add an antenna",
            ResearchRole.CivilianShelter => respawn > 0 ? "Respawn equipment detected" : "Add survival equipment with respawn support",
            ResearchRole.SupplyDepot => containers switch
            {
                1 => $"Assigned · {asset.Container}",
                > 1 => $"Use a unique block name · {asset.Container}",
                _ => $"Inventory block missing · {asset.Container ?? "assign a named container"}"
            },
            _ => "Registered"
        };
    }
}
