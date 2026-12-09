using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class CargoLoading
{
    private const int BatchSeconds = 5;
    private const double BatchKg = 250;

    private sealed record Order(string World, Request Request);
    private sealed record Snapshot(string World, CargoLoadingView View);
    private sealed record Berth(string Id, string Name, CubeGridComponent Station, CubeGridComponent Ship);
    private sealed class Line(ItemDefinition item, FixedPoint wanted)
    {
        public readonly ItemDefinition Item = item;
        public readonly FixedPoint Wanted = wanted;
        public FixedPoint Loaded;
    }
    private sealed class Job(Berth berth, Line[] lines, double next, bool unload = false)
    {
        public readonly string Berth = berth.Id;
        public readonly string Name = berth.Name;
        public readonly Line[] Lines = lines;
        public readonly bool Unload = unload;
        public string Action => Unload ? "Unloading" : "Loading";
        public double Next = next;
        public double CarryKg;
        public bool Finished;
        public double? RateKgPerSecond;
    }

    private static Order? _pending;
    private static Snapshot? _snapshot;
    private static Session? _session;
    private static string? _world;
    private static Job? _job;
    private static string _state = "Dock a ship to a station you own.";
    private static double _nextDiscovery;
    private static List<Berth> _berths = [];

    internal static CargoLoadingView? Read(string key) =>
        Volatile.Read(ref _snapshot) is { } snapshot && snapshot.World == key ? snapshot.View : null;

    internal static CargoLoadingView? ReadAtDock(Session server, Entity station, Entity ship)
    {
        if (!ReferenceEquals(_session, server)) return null;
        var loading = Volatile.Read(ref _snapshot)?.View;
        return loading?.Berth == $"{station.DEntity}/{ship.DEntity}" ? loading : null;
    }

    internal static string Submit(string key, Request request)
    {
        if (request.Action == "StartCargoUnload" && string.IsNullOrWhiteSpace(request.Value))
            return "Select a locked berth to unload to its connected ship.";
        if (request.Action == "StartCargoLoad" && (string.IsNullOrWhiteSpace(request.Value) ||
            request.Manifest is not { Length: > 0 and <= 20 } manifest ||
            manifest.Any(line => line is null || line.Item == Guid.Empty || !double.IsFinite(line.Units) ||
                line.Units is <= 0 or > 100000000 || Math.Round(line.Units, 3) != line.Units) ||
            manifest.Select(line => line.Item).Distinct().Count() != manifest.Length))
            return "Select a docked ship and enter one quantity per item, up to 20 items.";
        return Interlocked.CompareExchange(ref _pending, new Order(key, request), null) is null
            ? "Cargo request submitted." : "Wait for the previous cargo request.";
    }

    internal static void Tick(Session server, string key, double now)
    {
        if (!ReferenceEquals(_session, server) || _world != key)
        {
            _session = server;
            _world = key;
            _job = null;
            _berths = [];
            _nextDiscovery = 0;
            _state = "Dock a ship to a station you own.";
        }
        var request = Interlocked.Exchange(ref _pending, null);
        if (request is null && !CompanionBridge.IsActive && _job is not { Finished: false }) return;
        bool ready = _job is { Finished: false } && _job.Next <= now;
        if (request is null && !ready && now < _nextDiscovery) return;
        var player = RewardEligibility.Capture(server, key).Player;
        _berths = FindBerths(server, player);
        _nextDiscovery = now + (CompanionBridge.IsActive || _job is { Finished: false } ? 2 : 10);

        if (request?.World == key)
        {
            if (request.Request.Action == "CancelCargoLoad")
            {
                if (_job is { Finished: false } running &&
                    (request.Request.Value is null || request.Request.Value == running.Berth))
                {
                    running.Finished = true;
                    SetState($"{running.Action} cancelled. Transferred cargo stays aboard.");
                }
            }
            else if (_job is { Finished: false })
                SetState("A cargo job is already active. Cancel it before starting another.");
            else if (_berths.FirstOrDefault(berth => berth.Id == request.Request.Value) is not { } berth)
                SetState("Connect and lock the ship to your station before transferring cargo.");
            else if (!PortRules.Read(berth.Station).CargoService)
                SetState("This port does not offer cargo transfer.");
            else if (ColonyManagement.BerthPowerLost(server, berth.Station.Entity))
                SetState("Berth power lost. Cargo transfer is unavailable until power returns.");
            else if (request.Request.Action == "StartCargoUnload")
                StartUnload(berth, player, now);
            else
                Start(berth, request.Request.Manifest!, now);
        }
        if (_job is { Finished: false } current)
        {
            var dock = _berths.FirstOrDefault(berth => berth.Id == current.Berth);
            if (dock is null)
            {
                current.Next = now + BatchSeconds;
                current.CarryKg = 0;
                current.RateKgPerSecond = null;
                SetState($"{current.Action} paused. Reconnect the same ship to the same station.");
            }
            else if (!PortRules.Read(dock.Station).CargoService)
            {
                current.Finished = true;
                current.RateKgPerSecond = null;
                SetState("Cargo transfer stopped. This port does not offer cargo service.");
            }
            else if (ColonyManagement.BerthPowerLost(server, dock.Station.Entity))
            {
                current.Next = now + BatchSeconds;
                current.CarryKg = 0;
                current.RateKgPerSecond = null;
                SetState($"{current.Action} paused. Berth power lost.");
            }
            else if (now >= current.Next)
            {
                current.Next = now + BatchSeconds;
                Load(current, dock, player);
            }
            else if (_state.StartsWith($"{current.Action} paused", StringComparison.Ordinal))
                SetState($"Berth available. {current.Action} resumes on the next pass.");
        }
        Volatile.Write(ref _snapshot, new Snapshot(key, new CargoLoadingView(
            _berths.Select(berth => new Choice(berth.Id, berth.Name)).ToArray(), _job?.Berth, _state,
            _job?.Lines.Select(line => new CargoLoadProgress(line.Item.Guid, FactoryProduction.ItemLabel(line.Item),
                (double)line.Wanted, (double)line.Loaded)).ToArray() ?? [], _job is { Finished: false },
            _job?.Lines.Sum(line => (double)(line.Wanted - line.Loaded) * (double)line.Item.MassPerUnit),
            _job?.RateKgPerSecond, _job?.Unload == true)));
    }

    private static List<Berth> FindBerths(Session server, IdentityId player)
    {
        var berths = new Dictionary<string, Berth>();
        if ((long)player == 0) return [];
        foreach (var entity in server.GetEntitiesOfType<ConnectorComponent>())
        {
            if (entity.TryGet<ConnectorComponent>() is not { IsConnected: true, ConnectedEntity: { } other } ||
                other.TryGet<ConnectorComponent>() is not { IsConnected: true } ||
                entity.TryGet<CubeBlockComponent>()?.Grid is not { } ship ||
                other.TryGet<CubeBlockComponent>()?.Grid is not { } station ||
                ReferenceEquals(ship, station) ||
                ship.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Dynamic ||
                station.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
                continue;
            string id = $"{station.Entity.DEntity}/{ship.Entity.DEntity}";
            if (berths.ContainsKey(id) || ShipyardRegistry.Owner(ship) != player || ShipyardRegistry.Owner(station) != player)
                continue;
            berths.Add(id, new Berth(id,
                $"{ship.DisplayName.EvaluateText()} at {PortRules.Read(station).Name}", station, ship));
        }
        return berths.Values.OrderBy(berth => berth.Name).ToList();
    }

    private static void Start(Berth berth, CargoLoadLine[] manifest, double now)
    {
        var definitions = Singleton<DefinitionManager>.Instance;
        var lines = new List<Line>();
        foreach (var entry in manifest)
        {
            if (!definitions.TryGetDefinition<ItemDefinition>(entry.Item, out var item) || item.MassPerUnit <= 0 ||
                ((!item.IsDivisible || !item.IsStackable) && entry.Units != Math.Truncate(entry.Units)))
            {
                SetState("The manifest contains an unavailable item or a fractional quantity for a whole item.");
                return;
            }
            lines.Add(new Line(item, (FixedPoint)entry.Units));
        }
        _job = new Job(berth, [.. lines], now + BatchSeconds);
        SetState($"Loading {berth.Name}. First pass in {BatchSeconds}s.");
    }

    private static void StartUnload(Berth berth, IdentityId player, double now)
    {
        var totals = new Dictionary<ItemDefinition, FixedPoint>();
        foreach (var source in Storage(berth.Station, player))
            foreach (var stack in source.Items)
                if (stack.Amount > 0 && stack.Definition.MassPerUnit > 0)
                    totals[stack.Definition] = totals.GetValueOrDefault(stack.Definition) + stack.Amount;

        _job = new Job(berth, totals.Select(entry => new Line(entry.Key, entry.Value)).ToArray(),
            now + BatchSeconds, unload: true);
        _job.Finished = _job.Lines.Length == 0;
        SetState(_job.Finished ? "Station cargo containers are empty or have no transferable cargo."
            : $"Unloading station containers to {berth.Ship.DisplayName.EvaluateText()}. First pass in {BatchSeconds}s.");
    }

    private static void Load(Job job, Berth dock, IdentityId player)
    {
        job.RateKgPerSecond = null;
        var sources = Storage(dock.Station, player);
        var destinations = Storage(dock.Ship, player);
        if (sources.Count == 0 || destinations.Count == 0)
        {
            job.CarryKg = 0;
            SetState("Waiting for an owned cargo container on both the station and the ship.");
            return;
        }
        double budget = BatchKg + job.CarryKg;
        job.CarryKg = 0;
        double movedKg = 0;
        string? waiting = null;
        bool heavy = false;
        foreach (var line in job.Lines)
        {
            if (line.Loaded >= line.Wanted) continue;
            double mass = (double)line.Item.MassPerUnit;
            bool whole = !line.Item.IsDivisible || !line.Item.IsStackable;
            string label = FactoryProduction.ItemLabel(line.Item);
            if (whole && budget < mass && sources.Any(source => source.CountItem(line.Item) > 0))
            {
                if (movedKg == 0) heavy = true;
                waiting ??= $"Preparing to lift {label}.";
                continue;
            }
            FixedPoint movedForLine = 0;
            bool found = false;
            foreach (var source in sources)
            {
                for (int slot = source.Items.Length - 1; slot >= 0 && budget > .0001 && line.Loaded < line.Wanted; slot--)
                {
                    var stack = source.Items[slot];
                    if (stack.Definition != line.Item) continue;
                    found = true;
                    double allowance = budget / mass;
                    if (whole) allowance = Math.Floor(allowance);
                    else allowance = Math.Floor(allowance * 1000) / 1000;
                    FixedPoint take = (FixedPoint)Math.Min(allowance,
                        Math.Min((double)(line.Wanted - line.Loaded), (double)stack.Amount));
                    foreach (var destination in destinations)
                    {
                        if (take <= 0) break;
                        var moved = source.TransferByIdx(destination, slot, null, take, allowPartial: true);
                        take -= moved;
                        line.Loaded += moved;
                        movedForLine += moved;
                        double kg = (double)moved * mass;
                        movedKg += kg;
                        budget = Math.Max(0, budget - kg);
                    }
                }
            }
            if (movedForLine > 0)
                Log.Write($"Cargo {job.Action.ToLowerInvariant()} · {job.Name} · {(double)movedForLine:N3} × {label}");
            else if (budget > .0001)
                waiting ??= found ? $"Ship storage is full or rejects {label}." : $"Waiting for {label} in station storage.";
        }
        if (job.Lines.All(line => line.Loaded >= line.Wanted))
        {
            job.Finished = true;
            SetState($"{job.Action} complete · {job.Name}.");
        }
        else if (movedKg > 0)
        {
            job.RateKgPerSecond = movedKg / BatchSeconds;
            SetState($"{job.Action} · {movedKg:N1} kg transferred this pass. Passes run every {BatchSeconds}s.");
        }
        else
        {
            if (heavy) job.CarryKg = budget;
            SetState(waiting ?? "Waiting for cargo or space.");
        }
    }

    private static List<InventoryComponent> Storage(CubeGridComponent grid, IdentityId player)
    {
        var storage = new List<InventoryComponent>();
        var gridOwner = grid.Entity.TryGet<OwnershipComponent>()?.Owner ?? player;
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is not FunctionalBlockComponent ||
                (block.Entity.TryGet<OwnershipComponent>()?.Owner ?? gridOwner) != player ||
                block.EffectiveBuildProgress < 1f)
                continue;
            string name = block.Definition.DebugNameShort;
            if (!name.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains("Crate", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains("Barrel", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var component in block.Entity.Components)
                if (component is InventoryComponent inventory) storage.Add(inventory);
        }
        return storage;
    }

    private static void SetState(string state)
    {
        if (_state == state) return;
        _state = state;
        Log.Write($"Cargo manifest · {state}");
    }
}
