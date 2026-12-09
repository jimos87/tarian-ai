using System.Collections.Concurrent;
using Keen.Game2.Client.UI.TerminalScreen;
using Keen.Game2.Simulation.StreamedUI.Terminal;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class FactoryProduction
{
    internal const int BatchTarget = 500;
    internal sealed record Recipe(Guid Id, string Name, int BatchRuns, string BatchOutput, string BatchInputs, string BatchTime,
        Guid OutputItem, string OutputName, double BatchUnits, double OnHand,
        double InStorage = 0, double InOutput = 0, double Scheduled = 0, string? Savings = null)
    {
        public override string ToString() => Name;
    }
    internal sealed record FactoryView(Guid Id, string Name, string Status, Recipe[] Recipes, string[] Orders,
        string? Site = null, string[]? Storage = null, int Grid = -1, bool IsSmelter = false)
    {
        public override string ToString() => Name;
    }
    internal sealed record ScreenData(string Key, int NearbyMachines, FactoryView[] Factories, string Notice, string[] Scan,
        BlueprintProduction.Preview? Construction, string[] MiningTargets, string[] OreTargets, int? DeliveryGrid,
        string? DeliveryStatus, YardView[] Shipyards, string[] IffContacts, YardQuote? Quote, YardBuild? Build, double? WalletCredits,
        YardLoan? Loan = null, MiningWorkOrder? MiningOrder = null, bool CanCommission = false);
    internal sealed record YardView(int Slot, int Grid, string Name, string Antenna, bool Online);
    internal sealed record YardQuote(int Grid, BlueprintProduction.WeldTarget Target, BlueprintProduction.Preview Materials,
        ShipyardPricing Pricing, double DryKg, BlueprintProduction.HullValue Hull, YardMaterialValue MaterialValue);
    internal sealed record YardBuild(int Grid, string Ship, ShipyardPricing Pricing, int Welded, int Total,
        int NextPass, string Status, int ReadyParts, int RequiredParts, string PaymentReceipt);
    internal enum ActionKind { Batch, Stock, Project, Clear, ScanConstruction, ScanRepairs, QuoteConstruction, QueueConstruction, StartDelivery, CancelDelivery, SortCargo, RepayYardLoan }
    internal sealed record Command(ActionKind Kind, Guid Factory = default, Guid Recipe = default, int Quantity = 0,
        BlueprintProduction.WeldTarget? Delivery = null, int Shipyard = 0,
        string? ShipClass = null, string? ShipName = null, YardPayment Payment = YardPayment.Standard);
    private sealed record WorldState(string Key, IndustryState State);
    private sealed record Converter(string Name, ItemConverterComponent Component, bool IsSmelter);
    private const string FactoryTag = "[Factory]";
    private const string SmelterTag = "[Smelter]";
    private const string OreStorageTag = "[Ore]";
    private const string IngotStorageTag = "[Ingots]";
    private const int RefiningRunsPerMachine = 20;
    private const string StorageTag = InventorySorter.ComponentsTag;
    private const double CargoSortIntervalSeconds = 60;

    private static readonly ConcurrentQueue<(string Key, Command Command)> Requests = new();
    private static Feature _feature = null!;
    private static WorldState? _saved;
    private static WorldState? _pending;
    private static ScreenData? _screen;
    private static string? _discoveryKey;
    private sealed record TerminalGrid(Session Session, int Grid);
    private static TerminalGrid? _terminal;
    private static string[] _lastScan = [];
    private static BlueprintProduction.Preview? _construction;
    private static int? _constructionYard;
    private static YardQuote? _quote;
    private static BlueprintProduction.WeldTarget? _highlightTarget;
    private static YardBuild? _yardBuild;
    private static ConstructionDelivery? _delivery;
    private static ConstructionDelivery? _sampledDelivery;
    private static MiningWorkOrder? _miningOrder;
    private static double _nextMaterialsScan;
    private static int? _lastDeliveryGrid;
    private static string? _lastDeliveryStatus;
    private static Session? _deliverySession;
    private static int _scanRequested;
    private static readonly HashSet<int> NearbyGrids = [];
    private static string? _world;
    private static string _notice = "";
    private static double _nextCargoSort;
    private static double _nextIffScan;
    private static string[] _iffContacts = [];

    public static void Declare()
    {
        _feature = Feature.Define("TARIAN Factory Production", _ => { });
        Feature.Define("TARIAN Factory Terminal Context", feature => feature.Postfix(
            typeof(TerminalScreenViewModel), ".ctor", typeof(FactoryProduction), nameof(RememberTerminal)));
    }

    private static void RememberTerminal(InteractionInfo __1, Session __2)
    {
        var interacted = __1.InteractedEntity.Value;
        var grid = interacted?.TryGet<CubeBlockComponent>()?.Grid ??
            interacted?.GetTopLevelParent().TryGet<CubeGridComponent>();
        if (grid is null)
            return;
        int id = GridHelper.GetGridId(grid.Entity.Data);
        if (id >= 0)
            Volatile.Write(ref _terminal, new TerminalGrid(__2, id));
    }
    public static void Submit(string key, Command command) => Requests.Enqueue((key, command));
    public static void RequestDiscovery() => Interlocked.Exchange(ref _scanRequested, 1);

    public static void SetSaved(string key, IndustryState? state)
    {
        Volatile.Write(ref _saved, new WorldState(key, state ?? IndustryState.Empty()));
        var pending = Volatile.Read(ref _pending);
        if (pending?.Key == key && state?.Revision >= pending.State.Revision &&
            ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, pending), pending))
            Log.Write($"Factory records saved · {state.Factories.Count} machines.");
    }

    public static IndustryState? Pending(string? key)
    {
        var pending = Volatile.Read(ref _pending);
        return pending?.Key == key ? pending?.State : null;
    }

    public static ScreenData? Read(string key)
    {
        var screen = Volatile.Read(ref _screen);
        return screen?.Key == key ? screen : null;
    }

    public static void Tick(Session server, string key, double now) => _feature.Run(() => Sample(server, key, now));

    private static void Sample(Session server, string key, double now)
    {
        var saved = Volatile.Read(ref _saved);
        if (saved?.Key != key)
            return;
        if (!ReferenceEquals(_deliverySession, server))
        {
            _deliverySession = server;
            _nextIffScan = 0;
            _iffContacts = [];
            _nextCargoSort = now + CargoSortIntervalSeconds;
            _delivery = null;
            _sampledDelivery = null;
            _miningOrder = null;
            _lastDeliveryGrid = null;
            _lastDeliveryStatus = null;
            _construction = null;
            _constructionYard = null;
            _quote = null;
            _highlightTarget = null;
            _yardBuild = null;
        }
        if (_world != key)
        {
            _world = key;
            _nextIffScan = 0;
            _iffContacts = [];
            _nextCargoSort = now + CargoSortIntervalSeconds;
            _notice = "";
            _discoveryKey = null;
            _lastScan = [];
            _construction = null;
            _constructionYard = null;
            _quote = null;
            _highlightTarget = null;
            _yardBuild = null;
            _delivery = null;
            _lastDeliveryGrid = null;
            _lastDeliveryStatus = null;
            NearbyGrids.Clear();
        }

        var pending = Pending(key);
        var state = pending ?? saved.State;
        var eligibility = RewardEligibility.Capture(server, key);
        var player = eligibility.Player;
        if (ColonyManagement.ReadYardLoan(server, key) is { WorkStarted: false } unusedLoan &&
            unusedLoan.Player == (long)player && unusedLoan.Id != _delivery?.Loan)
            ColonyManagement.CancelUnusedYardLoan(unusedLoan.Id);
        if ((long)player != 0 && now >= _nextCargoSort)
        {
            _nextCargoSort = now + CargoSortIntervalSeconds;
            foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (entity.TryGet<CubeGridComponent>() is not { } grid)
                    continue;
                string result = InventorySorter.Sort(grid, player, taggedSourcesOnly: true, out int moved);
                if (moved > 0)
                    Log.Write($"Automatic cargo sort · {grid.DisplayName.EvaluateText()} · {result}");
            }
        }
        bool discover = Interlocked.Exchange(ref _scanRequested, 0) != 0;
        var terminal = Volatile.Read(ref _terminal);
        int? terminalId = terminal is not null && ReferenceEquals(terminal.Session, Sessions.Client) ? terminal.Grid : null;
        bool InDiscoveryScope(int grid) => grid == terminalId || NearbyGrids.Contains(grid);
        if (discover)
        {
            NearbyGrids.Clear();
            foreach (var character in server.GetEntitiesOfType<CharacterComponent>())
            {
                if ((long)player == 0 || character.TryGet<OwnershipComponent>()?.Owner != player)
                    continue;
                var position = character.Data.GetWorldTransform().Position;
                foreach (var entity in server.GetEntitiesOfType<ItemConverterComponent>()
                    .Concat(server.GetEntitiesOfType<AutoItemConverterComponent>()))
                {
                    if (entity.TryGet<CubeBlockComponent>() is not { } block ||
                        (entity.Data.GetWorldTransform().Position - position).LengthSquared() > 2500)
                        continue;
                    int id = GridHelper.GetGridId(block.Grid.Entity.Data);
                    if (id >= 0)
                        NearbyGrids.Add(id);
                }
            }
        }
        var yards = state.Shipyards?.ToList() ?? [];
        var antennas = PhysicalShipyard.Find(server, player, out var markers);
        bool autoAssigned = false;
        foreach (var (grid, marker) in markers.OrderBy(entry => entry.Key))
        {
            int index = yards.FindIndex(yard => yard.Grid == grid);
            if (index >= 0 && yards[index].Name == marker.GridName) continue;
            if (index >= 0)
                yards[index] = yards[index] with { Name = marker.GridName };
            else
                yards.Add(new(yards.Select(yard => yard.Slot).DefaultIfEmpty(0).Max() + 1, grid, marker.GridName));
            autoAssigned = true;
        }
        var ships = state.Ships?.ToList() ?? [];
        var ids = state.Factories.Select(factory => factory.Grid).Concat(NearbyGrids)
            .ToHashSet();
        ids.UnionWith(markers.Keys);
        if (_delivery is { } activeDelivery)
            ids.Add(activeDelivery.ShipyardGrid);
        if (terminalId is int terminalGrid)
            ids.Add(terminalGrid);
        var grids = ids.Count == 0 ? [] : ResearchMonitor.Find(server, ids, out _);
        var machines = new Dictionary<(int Grid, string Block), Converter>();
        var storage = new Dictionary<int, List<(string Name, InventoryComponent Inventory)>>();
        var oreStorage = new Dictionary<int, List<InventoryComponent>>();
        var ingotStorage = new Dictionary<int, List<InventoryComponent>>();
        var yardStorage = new Dictionary<int, List<(string Name, InventoryComponent Inventory)>>();
        var yardIds = yards.Select(yard => yard.Grid).ToHashSet();
        var taggedScan = new List<string>();
        var untaggedScan = new List<string>();
        if (discover)
            taggedScan.Add(terminalId is int selected && grids.TryGetValue(selected, out var terminalEntity)
                ? $"Terminal grid · {terminalEntity.TryGet<CubeGridComponent>()?.DisplayName.EvaluateText()}"
                : terminalId.HasValue ? "Terminal grid unavailable on server · using nearby machines"
                    : "Nearby machine scan · open a block terminal to select its grid");
        foreach (var (id, entity) in grids)
        {
            if (entity.TryGet<CubeGridComponent>() is not { } grid)
                continue;
            bool isShipyard = yardIds.Contains(id);
            var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
            foreach (var block in blocks)
            {
                if (block is not FunctionalBlockComponent functional)
                    continue;
                var display = functional.DisplayName;
                var name = (display.EvaluateText() ?? display.RawText)?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var converter = block.Entity.TryGet<ItemConverterComponent>() ?? block.Entity.TryGet<AutoItemConverterComponent>();
                var inventory = block.Entity.FirstOrDefault<InventoryComponent>();
                var owner = block.Entity.TryGet<OwnershipComponent>()?.Owner ?? entity.TryGet<OwnershipComponent>()?.Owner;
                bool accessible = (long)player != 0 && (owner is null || (long)owner.Value == 0 || owner.Value.Equals(player));
                if (isShipyard && accessible && converter is null)
                {
                    string definition = block.Definition.DebugNameShort;
                    if (definition.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) ||
                        definition.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
                        definition.Contains("Barrel", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var component in block.Entity.Components)
                            if (component is InventoryComponent cargo)
                            {
                                if (!yardStorage.TryGetValue(id, out var containers))
                                    yardStorage.Add(id, containers = []);
                                containers.Add((string.IsNullOrWhiteSpace(name) ? definition : name, cargo));
                            }
                    }
                }
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                if (accessible && converter is null && inventory is not null)
                {
                    TrackStorage(oreStorage, OreStorageTag);
                    TrackStorage(ingotStorage, IngotStorageTag);
                }
                void TrackStorage(Dictionary<int, List<InventoryComponent>> byGrid, string tag)
                {
                    if (!name.Contains(tag, StringComparison.OrdinalIgnoreCase)) return;
                    if (!byGrid.TryGetValue(id, out var bins)) byGrid.Add(id, bins = []);
                    bins.Add(inventory!);
                }

                bool smelterTag = name.Contains(SmelterTag, StringComparison.OrdinalIgnoreCase);
                bool machineTag = smelterTag || name.Contains(FactoryTag, StringComparison.OrdinalIgnoreCase);
                bool storageTag = name.Contains(StorageTag, StringComparison.OrdinalIgnoreCase);
                if (!machineTag && !storageTag)
                {
                    if (discover && InDiscoveryScope(id) && untaggedScan.Count < 10 && (converter is not null || inventory is not null))
                        untaggedScan.Add($"{SafeName(name)} · no factory tag");
                    continue;
                }
                if (!accessible)
                {
                    Report("ownership check failed");
                    continue;
                }
                if (machineTag)
                {
                    if (converter is null)
                    {
                        Report("no production converter");
                        continue;
                    }
                    if (!block.Entity.Data.TryGet<RelativeTransform>(out var transform))
                    {
                        Report("block position unavailable");
                        continue;
                    }
                    var cell = Vector3I.Round(transform.Position / 0.25f);
                    var blockKey = FormattableString.Invariant($"{cell.X},{cell.Y},{cell.Z}/{block.Definition.Guid}");
                    var label = Untag(name);
                    var machine = new Converter(label.Length == 0 ? block.Definition.DebugNameShort : label, converter, smelterTag);
                    Report(machines.TryAdd((id, blockKey), machine)
                        ? smelterTag ? "smelter accepted" : "production accepted"
                        : "duplicate block position");
                }
                else if (converter is null && inventory is not null)
                {
                    if (!storage.TryGetValue(id, out var containers))
                        storage.Add(id, containers = []);
                    containers.Add((name, inventory));
                    Report("storage accepted");
                }
                else
                {
                    Report("needs a non-production inventory");
                }

                void Report(string status)
                {
                    if (discover && InDiscoveryScope(id) && taggedScan.Count < 21)
                        taggedScan.Add($"{SafeName(name)} · {status}");
                }
            }
        }

        var factories = state.Factories.ToList();
        bool changed = autoAssigned;
        if (pending is null)
        {
            foreach (var ((grid, block), machine) in machines)
            {
                int index = factories.FindIndex(factory => factory.Grid == grid && factory.BlockKey == block);
                if (index < 0 && machines.Count(entry => entry.Key.Grid == grid && entry.Value.Name == machine.Name) == 1)
                    index = factories.FindIndex(factory => factory.Grid == grid && factory.BlockKey is null &&
                        Untag(factory.Machine).Equals(machine.Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    var updated = factories[index] with { BlockKey = block, Name = machine.Name, Machine = machine.Name };
                    if (updated != factories[index])
                    {
                        factories[index] = updated;
                        changed = true;
                    }
                }
                else if (InDiscoveryScope(grid))
                {
                    factories.Add(new FactoryRecord(Guid.NewGuid(), grid, machine.Name, machine.Name, null, [], block));
                    changed = true;
                    Log.Write($"Factory tag discovered · {(machine.IsSmelter ? "Smelter" : "Factory")} · {machine.Name} · grid {grid}");
                }
            }
        }
        if (pending is null && Requests.TryDequeue(out var request) && request.Key == key)
        {
            var previousDelivery = _delivery;
            changed |= Handle(request.Command);
            if (request.Command.Kind == ActionKind.StartDelivery && ReferenceEquals(previousDelivery, _delivery))
                Log.Write($"Shipyard commission rejected · {request.Command.Payment} · {_notice}");
        }
        var smelters = machines.Where(entry => entry.Value.IsSmelter)
            .ToLookup(entry => entry.Key.Grid, entry => entry.Value.Component);
        var refining = new Dictionary<(int Grid, Guid Output), StockBalance>();
        var sharedOrders = factories.SelectMany(factory =>
            machines.GetValueOrDefault((factory.Grid, factory.BlockKey ?? "")) is { IsSmelter: true } source
                ? factory.Targets.Where(target => !target.Complete && !target.Construction)
                    .Select(target => (Grid: factory.Grid, Target: target, Recipe: Recipes(source.Component).GetValueOrDefault(target.Recipe)))
                : []).Where(order => order.Recipe is not null && IsRefining(order.Recipe))
            .GroupBy(order => (order.Grid, order.Recipe!.Outputs[0].Item.Guid));
        foreach (var pool in sharedOrders)
        {
            var order = pool.MaxBy(entry => entry.Target.Quantity);
            var item = order.Recipe!.Outputs[0].Item;
            var workers = smelters[order.Grid].Select(machine => (Machine: machine, Recipe: Recipes(machine).Values
                .Where(candidate => IsRefining(candidate) && candidate.Outputs[0].Item.Guid == item.Guid)
                .OrderByDescending(candidate => candidate.Guid == order.Recipe.Guid).ThenBy(candidate => candidate.Guid)
                .FirstOrDefault())).Where(worker => worker.Recipe is not null).ToArray();
            double warehouse = (ingotStorage.GetValueOrDefault(order.Grid) ?? [])
                .Concat((storage.GetValueOrDefault(order.Grid) ?? []).Select(bin => bin.Inventory))
                .Distinct().Sum(bin => (double)bin.CountItem(item));
            double output = smelters[order.Grid].Sum(machine => (double)machine.OutputInventory.CountItem(item));
            double scheduled = smelters[order.Grid].Sum(machine => QueuedOutput(machine, item));
            double deficit = Math.Max(0, order.Target.Quantity - warehouse - output - scheduled);
            int idleWorkers = workers.Count(worker => ReadyToQueue(worker.Machine));
            foreach (var (machine, candidate) in workers)
            {
                var recipe = candidate!;
                double units = OutputAmount(machine, recipe, item);
                if (pending is null && idleWorkers > 0 && ReadyToQueue(machine))
                {
                    int runs = units > 0 ? (int)Math.Min(RefiningRunsPerMachine, Math.Ceiling(deficit / (units * idleWorkers))) : 0;
                    idleWorkers--;
                    if (runs > 0 && machine.TryEnqueueRecipe(recipe, runs))
                    {
                        deficit = Math.Max(0, deficit - runs * units);
                        scheduled += runs * units;
                        Log.Write($"Shared refining · grid {order.Grid} · {ItemLabel(item)} · {runs} runs queued on {machine.Entity.DEntity}");
                    }
                }
            }
            refining[pool.Key] = new StockBalance(warehouse, output, scheduled);
        }
        foreach (var gridPool in smelters)
        {
            if (!oreStorage.TryGetValue(gridPool.Key, out var ore)) continue;
            var activeRefiners = gridPool.Where(machine =>
                    machine.Entity.TryGet<PowerableBlockComponent>() is { Enabled: true, Functional: true })
                .Select(machine => (Machine: machine, Job: FirstRefiningJob(machine)))
                .Where(worker => worker.Job.HasValue && IsRefining(worker.Job.Value.Recipe.Value))
                .GroupBy(worker => worker.Job!.Value.Recipe.Value.Inputs.First(input => (input.Item.Type & ItemTypes.Ore) != 0).Item.Guid);
            foreach (var feedGroup in activeRefiners)
            {
                int workersLeft = feedGroup.Count();
                foreach (var (machine, job) in feedGroup)
                    FeedOre(machine, job!.Value.Recipe.Value, ore,
                        Math.Min(RefiningRunsPerMachine, job.Value.Times), workersLeft--);
            }
        }

        var views = new List<FactoryView>();
        int? deliverySupplyGrid = _delivery is { } currentDelivery
            ? factories.FirstOrDefault(factory => factory.Id == currentDelivery.Factory)?.Grid ?? currentDelivery.ShipyardGrid
            : null;
        bool trackConstruction = _delivery is not null || factories.Any(factory => factory.Targets.Any(target => target.Construction && !target.Complete));
        var remainingParts = new List<BlueprintProduction.Part>();
        var miningRoutes = new Dictionary<Guid, BlueprintProduction.Route>();
        for (int i = 0; i < factories.Count; i++)
        {
            var factory = factories[i];
            if (machines.GetValueOrDefault((factory.Grid, factory.BlockKey ?? "")) is not { } machine)
            {
                views.Add(new(factory.Id, factory.Name, "Machine unavailable or missing [Factory] or [Smelter] tag.", [], []));
                continue;
            }
            var converter = machine.Component;
            var recipes = Recipes(converter);
            if (trackConstruction && (deliverySupplyGrid is null || factory.Grid == deliverySupplyGrid))
                foreach (var recipe in recipes.Values)
                {
                    var outputItem = recipe.Outputs[0].Item;
                    miningRoutes.TryAdd(outputItem.Guid, ConstructionRoute(converter, recipe));
                }
            var stock = storage.GetValueOrDefault(factory.Grid) ?? [];
            var orders = new List<string>();
            var targets = factory.Targets.ToList();
            var projectLines = targets.Where(target => target.Project && !target.Construction).ToArray();
            bool projectSupplied = pending is null && projectLines.Any(target => !target.Complete) &&
                projectLines.All(target => recipes.TryGetValue(target.Recipe, out var recipe) &&
                    (machine.IsSmelter && IsRefining(recipe) && refining.TryGetValue((factory.Grid, recipe.Outputs[0].Item.Guid), out var pool)
                        ? pool.OnHand : OnHand(converter, stock, recipe.Outputs[0].Item)) >= target.Quantity);
            if (projectSupplied)
            {
                changed = true;
                Log.Write($"Factory project supplied: {factory.Name} · {projectLines.Length} requirements.");
            }
            for (int j = 0; j < targets.Count; j++)
            {
                var target = targets[j];
                if (!recipes.TryGetValue(target.Recipe, out var recipe))
                {
                    orders.Add("Recipe unavailable");
                    continue;
                }
                var output = recipe.Outputs[0];
                double warehouse = Stored(stock, output.Item);
                double outputStock = (double)converter.OutputInventory.CountItem(output.Item);
                bool shared = machine.IsSmelter && !target.Construction && IsRefining(recipe);
                var balance = shared && refining.TryGetValue((factory.Grid, output.Item.Guid), out var sharedBalance)
                    ? sharedBalance : new StockBalance(warehouse, outputStock);
                double have = balance.OnHand;
                if (target.Project && !target.Construction && projectSupplied)
                    target = targets[j] = target with { Complete = true };
                if (target.Construction && !target.Complete && have >= target.Quantity && pending is null)
                {
                    target = targets[j] = target with { Complete = true, ConstructionRunsRemaining = 0 };
                    changed = true;
                    Log.Write($"Construction order supplied · {factory.Name} · {target.Quantity} × {ItemLabel(output.Item)}");
                }
                if (target.Construction && !target.Complete && have < target.Quantity)
                    remainingParts.Add(new(output.Item.Guid, ItemLabel(output.Item), (int)Math.Ceiling(target.Quantity - have)));
                if (!shared && !target.Complete && pending is null && (!changed || target.Construction))
                {
                    double expected = QueuedOutput(converter, output.Item);
                    double perRun = OutputAmount(converter, recipe, output.Item);
                    var scheduledBalance = balance with { Scheduled = expected };
                    int deficit = perRun > 0 ? (int)Math.Clamp(Math.Ceiling(scheduledBalance.NotYetQueued(target.Quantity) / perRun), 0, int.MaxValue) : 0;
                    int limit = target.Construction ? target.ConstructionRunsRemaining ?? deficit : deficit;
                    int runs = Math.Min(1000, Math.Min(deficit, limit));
                    bool accepted = runs > 0 && converter.TryEnqueueRecipe(recipe, runs);
                    if (target.Construction && (accepted || target.ConstructionRunsRemaining is null))
                    {
                        int remaining = limit - (accepted ? runs : 0);
                        targets[j] = target with { ConstructionRunsRemaining = remaining };
                        changed = true;
                        Log.Write($"Construction production · {factory.Name} · {ItemLabel(output.Item)} · " +
                            $"{(accepted ? runs : 0)} runs queued · {remaining} runs left to submit · " +
                            $"{have:0.##} on hand + {expected:0.##} already scheduled / {target.Quantity} required");
                    }
                }
                double stillToMake = target.Complete ? 0 : balance.Missing(target.Quantity);
                string title = target.Construction ? "Shipyard supply" : target.Project ? "Project" : "Stock";
                orders.Add($"{(shared ? "Shared " : "")}{title} · {ItemLabel(output.Item)} · {have:0.##} on hand · To make {stillToMake:0.##}");
            }
            factories[i] = factory with { Targets = targets };
            string status = Status(converter);
            views.Add(new(factory.Id, factory.Name, status,
                recipes.Values.Select(recipe =>
                {
                    var item = recipe.Outputs[0].Item;
                    double warehouse = Stored(stock, item), output = (double)converter.OutputInventory.CountItem(item);
                    if (machine.IsSmelter && IsRefining(recipe) && refining.TryGetValue((factory.Grid, item.Guid), out var balance))
                        return DescribeRecipe(converter, recipe) with { OnHand = balance.OnHand, InStorage = balance.Storage,
                            InOutput = balance.AssemblerOutput, Scheduled = balance.Scheduled };
                    return DescribeRecipe(converter, recipe) with
                        { OnHand = warehouse + output, InStorage = warehouse, InOutput = output, Scheduled = QueuedOutput(converter, item) };
                }).OrderBy(recipe => recipe.Name).ToArray(),
                orders.ToArray(), grids[factory.Grid].TryGet<CubeGridComponent>()?.DisplayName.EvaluateText(),
                stock.Select(container => container.Name.Replace(StorageTag, "", StringComparison.OrdinalIgnoreCase).Trim()).ToArray(),
                factory.Grid, machine.IsSmelter));
        }

        int available = machines.Keys.Count(machine => InDiscoveryScope(machine.Grid));
        if (discover)
        {
            int scannedGrids = grids.Keys.Count(InDiscoveryScope);
            string summary = $"Factory scan · {scannedGrids} grids in discovery scope · {available} tagged machines · {storage.Values.Sum(list => list.Count)} tagged storage blocks.";
            _lastScan = taggedScan.Concat(untaggedScan).ToArray();
            string fingerprint = summary + string.Join("\n", _lastScan);
            if (_discoveryKey != fingerprint)
            {
                _discoveryKey = fingerprint;
                Log.Write(summary);
                foreach (var line in _lastScan)
                    Log.Write($"Factory scan · {line}");
            }
        }
        string[] mining = [];
        if (remainingParts.Count > 0)
        {
            var parts = remainingParts.GroupBy(part => part.Item)
                .Select(group => group.First() with { Units = group.Sum(part => part.Units) }).ToArray();
            var estimate = BlueprintProduction.Estimate(new("Construction orders", 0, 0, parts, ""), miningRoutes, _ => 0);
            mining = estimate.Unresolved.Length == 0 ? estimate.Ore : [.. estimate.Ore, "Some ore requirements are unknown"];
        }
        if (_delivery is null && (Read(key) is not { } previous || !previous.MiningTargets.SequenceEqual(mining)))
            if (mining.Length > 0)
                Log.Write($"Construction mining targets · {string.Join(" · ", mining)}");
        string[] oreTargets = mining;
        if (_delivery is null)
        {
            _sampledDelivery = null;
            _miningOrder = null;
        }
        if (_delivery is { } delivery)
        {
            var factory = factories.FirstOrDefault(record => record.Id == delivery.Factory);
            _lastDeliveryGrid = delivery.ShipyardGrid;
            var inventories = (yardStorage.GetValueOrDefault(delivery.ShipyardGrid) ?? [])
                .DistinctBy(container => container.Inventory).ToArray();
            int supplyGrid = factory?.Grid ?? delivery.ShipyardGrid;
            var outputs = machines.Where(machine => machine.Key.Grid == supplyGrid)
                .Select(machine => machine.Value.Component.OutputInventory).Distinct().ToArray();
            var origin = antennas.GetValueOrDefault(delivery.ShipyardGrid)?.Data.GetWorldTransform().Position;
            var (status, complete) = delivery.Loan is Guid outstanding && delivery.WorkStarted &&
                ColonyManagement.ReadYardLoan(server, key) is { WorkStarted: false } activeLoan && activeLoan.Id == outstanding &&
                !ColonyManagement.MarkYardLoanStarted(outstanding)
                ? ("Delivery paused · financing record could not be saved", false)
                : delivery.Tick(server, eligibility, origin, inventories, outputs);
            if (delivery.Loan is Guid loanId && delivery.WorkStarted &&
                ColonyManagement.ReadYardLoan(server, key) is { WorkStarted: false } pendingLoan && pendingLoan.Id == loanId &&
                !ColonyManagement.MarkYardLoanStarted(loanId))
            {
                status = "Delivery paused · financing record could not be saved";
                complete = false;
            }
            if (complete)
            {
                if (!delivery.ReachedCompletion && !delivery.WorkStarted)
                    status += Refund(delivery);
                if (delivery.ShipClass is { } shipClass && delivery.ReachedCompletion)
                {
                    int priorCount = ships.Count;
                    var record = delivery.CompletedShip is { } ship
                        ? ShipyardRegistry.Complete(server, player, ship, delivery.ShipyardGrid, yards, ships, shipClass, delivery.ShipName)
                        : null;
                    string registration = record is null ? "Registration skipped · completed target was not a single owned mobile grid"
                        : $"Registered {record.Name} · {record.Class} · {record.RegistryId}";
                    status += $"\n{registration}";
                    Log.Write(registration);
                    changed |= ships.Count != priorCount;
                    _nextIffScan = 0;
                }
                _delivery = null;
            }
            _lastDeliveryStatus = status;
            int readyParts = _yardBuild?.ReadyParts ?? 0;
            if (complete || !ReferenceEquals(_sampledDelivery, delivery) || now >= _nextMaterialsScan)
            {
                _sampledDelivery = delivery;
                _nextMaterialsScan = now + 3;
                var materialBins = inventories.Select(bin => bin.Inventory).Concat(outputs).ToHashSet();
                var availableParts = ReadStock(materialBins);
                var remaining = delivery.RemainingMaterials();
                int missingParts = remaining.Parts.Sum(part => part.Units -
                    (int)Math.Clamp(availableParts.GetValueOrDefault(part.Item), 0, part.Units));
                readyParts = delivery.ReachedCompletion ? delivery.InitialParts : Math.Clamp(delivery.InitialParts - missingParts, 0, delivery.InitialParts);
                if (!complete && !delivery.IsRepair)
                {
                    var resources = materialBins.Concat(oreStorage.GetValueOrDefault(supplyGrid) ?? [])
                        .Concat(ingotStorage.GetValueOrDefault(supplyGrid) ?? []).Distinct();
                    var stock = ReadStock(resources);
                    var estimate = BlueprintProduction.Estimate(remaining, miningRoutes, item => stock.GetValueOrDefault(item),
                        creditIntermediateStock: true);
                    if (_miningOrder is null || !_miningOrder.Ore.SequenceEqual(estimate.Ore) ||
                        _miningOrder.Partial != (estimate.Unresolved.Length > 0))
                        Log.Write($"Shipyard mining order · {delivery.TargetName} · {string.Join(" · ", estimate.Ore)}" +
                            (estimate.Unresolved.Length > 0 ? " · some requirements unknown" : ""));
                    _miningOrder = new(delivery.TargetName, yards.FirstOrDefault(yard => yard.Grid == delivery.ShipyardGrid)?.Name ?? "Shipyard",
                        estimate.Ore, estimate.Unresolved.Length > 0);
                }
                else _miningOrder = null;
            }
            _yardBuild = new YardBuild(delivery.ShipyardGrid, delivery.TargetName, delivery.Pricing,
                delivery.WeldedBlocks, delivery.TotalBlocks, complete ? 0 : delivery.SecondsToPass, status,
                readyParts, delivery.InitialParts, delivery.PaymentReceipt);
            _notice = status;
            mining = [status];
        }
        if (changed)
            Volatile.Write(ref _pending, new WorldState(key, new IndustryState(state.Revision + 1, factories, yards, ships)));
        ShipyardHighlight.Update(server, _highlightTarget);
        if (now >= _nextIffScan)
        {
            _nextIffScan = now + 2;
            var origins = yards.Where(yard => antennas.ContainsKey(yard.Grid))
                .Select(yard => antennas[yard.Grid].Data.GetWorldTransform().Position).ToArray();
            _iffContacts = ShipyardRegistry.Contacts(server, player, origins, ships);
        }
        Volatile.Write(ref _screen, new ScreenData(key, available, views.ToArray(),
            pending is not null || changed ? "Saving factory records…" : _notice, _lastScan, _construction, mining, oreTargets,
            _lastDeliveryGrid, _lastDeliveryStatus, yards.Where(yard => markers.ContainsKey(yard.Grid))
                .Select(yard => new YardView(yard.Slot, yard.Grid, yard.Name, markers[yard.Grid].AntennaName, antennas.ContainsKey(yard.Grid)))
                .ToArray(), _iffContacts, _quote, _yardBuild, (double?)PhysicalShipyard.Wallet(server, player)?.Credits,
            ColonyManagement.ReadYardLoan(server, key) is { } borrowerLoan && borrowerLoan.Player == (long)player ? borrowerLoan : null, _miningOrder,
            CanCommission(key)));

        bool Handle(Command command)
        {
            if (command.Kind == ActionKind.RepayYardLoan)
                return Reject(ColonyManagement.RepayYardLoan(server, player));
            if (command.Kind == ActionKind.SortCargo)
            {
                int? sortGrid = terminalId ?? factories.FirstOrDefault(factory => factory.Id == command.Factory)?.Grid;
                if ((long)player == 0 || sortGrid is not int gridId)
                    return Reject("Open a cargo terminal or select a factory to choose a grid.");
                var loaded = ResearchMonitor.Find(server, new HashSet<int> { gridId }, out _);
                if (loaded.GetValueOrDefault(gridId)?.TryGet<CubeGridComponent>() is not { } grid)
                    return Reject("The cargo grid is unavailable.");
                string result = InventorySorter.Sort(grid, player, taggedSourcesOnly: false, out _);
                Log.Write(result);
                return Reject(result);
            }
            if (command.Kind == ActionKind.CancelDelivery)
            {
                if (_delivery is { WorkStarted: true, Loan: Guid startedLoan } &&
                    ColonyManagement.ReadYardLoan(server, key) is { WorkStarted: false } debt && debt.Id == startedLoan &&
                    !ColonyManagement.MarkYardLoanStarted(startedLoan))
                    return Reject("Delivery cannot close until the financing record saves.");
                string refund = _delivery is { WorkStarted: false } cancelled ? Refund(cancelled) : "";
                _delivery = null;
                _lastDeliveryStatus = "Delivery cancelled" + refund;
                if (_yardBuild is { } cancelledBuild)
                    _yardBuild = cancelledBuild with { NextPass = 0, Status = _lastDeliveryStatus };
                return Reject(_lastDeliveryStatus);
            }
            if (command.Kind == ActionKind.StartDelivery &&
                !CanCommission(key))
                return Reject("Automated yard work requires Shipyard Engineering I. You can still scan and get a quote.");
            if (command.Kind == ActionKind.StartDelivery)
            {
                if (_delivery is not null)
                    return Reject("Cancel the active delivery before starting another.");
                if (command.Delivery is not { } target ||
                    _construction?.Build.WeldTargets?.Any(candidate => ReferenceEquals(candidate, target)) != true)
                    return Reject("Scan construction and select a delivery target.");
                var yard = yards.FirstOrDefault(record => record.Slot == command.Shipyard);
                if (yard is null || !antennas.TryGetValue(yard.Grid, out var antenna))
                    return Reject("Select a shipyard with a powered, finished [Shipyard] antenna.");
                if (yardStorage.GetValueOrDefault(yard.Grid) is not { Count: > 0 })
                    return Reject("Add accessible cargo storage to the selected shipyard grid.");
                var deliveryFactory = factories.FirstOrDefault(record => record.Id == command.Factory &&
                    machines.ContainsKey((record.Grid, record.BlockKey ?? ""))) ??
                    factories.FirstOrDefault(record => record.Grid == yard.Grid &&
                        machines.ContainsKey((record.Grid, record.BlockKey ?? "")));
                if (_constructionYard != yard.Grid)
                    return Reject("Scan around the selected shipyard before starting delivery.");
                if (_quote is not { } quote || quote.Grid != yard.Grid || !ReferenceEquals(quote.Target, target))
                    return Reject("Select the target again to get a current quote.");
                var origin = antenna.Data.GetWorldTransform().Position;
                var live = FindLiveTarget(target, origin);
                if (live is null)
                    return Reject("The selected construction is finished or no longer in range. Scan again.");
                if (live.Grid is { } yardTarget && yards.Any(record => record.Grid == GridHelper.GetGridId(yardTarget.Entity.Data)))
                    return Reject("Select a ship separate from the physical shipyard.");
                if (!PhysicalShipyard.IsInside(server, live, origin))
                    return Reject("The whole ship must fit within 500 m of the shipyard antenna.");
                var liveParts = BlueprintProduction.ForDelivery(_construction!.Build, live).Parts;
                var materialValue = YardMaterialValue.From(liveParts.Select(part => (part.Item, part.Units)));
                var standard = PhysicalShipyard.Price(live, materialValue, out _);
                if (standard != quote.Pricing || !liveParts.SequenceEqual(quote.Materials.Build.Parts) ||
                    live.ProjectedCount != target.ProjectedCount ||
                    !live.Blocks.ToHashSet().SetEquals(target.Blocks) ||
                    !live.Projections.SelectMany(projection => projection.Keys.Select(key => (projection.Source, key))).ToHashSet()
                        .SetEquals(target.Projections.SelectMany(projection => projection.Keys.Select(key => (projection.Source, key)))))
                {
                    _quote = null;
                    Log.Write($"Shipyard start rejected · {target.Name} changed · " +
                        $"quoted {target.ProjectedCount} projected / {target.Blocks.Length} unfinished / {quote.Pricing.Credits} CR / {quote.Pricing.Seconds}s · " +
                        $"live {live.ProjectedCount} projected / {live.Blocks.Length} unfinished / {standard.Credits} CR / {standard.Seconds}s");
                    return Reject("The ship changed after quoting. Get a fresh quote before paying.");
                }
                string? shipClass = live.Repair || command.ShipClass is null ? null : ShipyardRegistry.CleanName(command.ShipClass);
                if (shipClass is not null && live.Grid is { } targetGrid &&
                    yards.Any(record => record.Grid == GridHelper.GetGridId(targetGrid.Entity.Data)))
                    return Reject("Select a ship separate from the shipyard for registration.");
                bool financed = command.Payment == YardPayment.Loan;
                var wallet = financed ? null : PhysicalShipyard.Wallet(server, player);
                var price = standard.ForPayment(command.Payment);
                var debit = (FixedPoint)(double)price.Credits;
                if (!financed && (wallet is null || wallet.Credits < debit))
                {
                    string reason = wallet is null ? "Credit balance unavailable." :
                        $"Insufficient credits. Need {price.Credits:N0} CR · available {(double)wallet.Credits:N2} CR.";
                    Log.Write($"Shipyard payment refused · {live.Name} · {reason}");
                    return Reject(reason);
                }
                Guid? loan = financed ? Guid.NewGuid() : null;
                var delivery = new ConstructionDelivery(deliveryFactory?.Id ?? Guid.Empty, yard.Grid, live, price,
                    shipClass == "" ? "Ship" : shipClass, ShipyardRegistry.CleanName(command.ShipName), loan,
                    financed ? standard.Credits : 0);
                if (loan is Guid loanId)
                {
                    if (!ColonyManagement.OpenYardLoan(server, key,
                        new YardLoan(loanId, (long)player, live.Name, standard.Credits, standard.LoanTotal)))
                        return Reject($"{YardLoan.Lender} financing unavailable. Settle the existing loan or retry.");
                }
                wallet?.ModifyCredits(-debit);
                _delivery = delivery;
                Log.Write($"Shipyard payment · {(live.Repair ? "repair" : "build")} · {delivery.PaymentReceipt} · {live} · {price.Seconds}s");
                return deliveryFactory is null ? Reject(loan.HasValue ? $"Job financed by {YardLoan.Lender} and queued using yard storage."
                    : "Shipyard job paid and queued using yard storage.") :
                    ScanConstruction(ActionKind.QueueConstruction, target, deliveryFactory.Id, command.Shipyard);
            }
            if (command.Kind is ActionKind.ScanConstruction or ActionKind.ScanRepairs or ActionKind.QuoteConstruction or ActionKind.QueueConstruction)
                return ScanConstruction(command.Kind, command.Delivery, command.Factory, command.Shipyard);
            int index = factories.FindIndex(factory => factory.Id == command.Factory);
            if (index < 0)
                return Reject("Choose a registered factory.");
            var factory = factories[index];
            if (command.Kind == ActionKind.Clear)
            {
                factories[index] = factory with { Targets = [] };
                if (machines.GetValueOrDefault((factory.Grid, factory.BlockKey ?? "")) is { IsSmelter: true })
                    RemoveSharedTargets(factory.Grid, target => !target.Construction);
                _notice = "Targets cleared. Queued machine jobs will still run.";
                return true;
            }
            var machine = machines.GetValueOrDefault((factory.Grid, factory.BlockKey ?? ""));
            var converter = machine?.Component;
            if (converter is null ||
                !Recipes(converter).TryGetValue(command.Recipe, out var recipe))
                return Reject("Choose an available factory recipe.");
            if (command.Kind == ActionKind.Batch)
            {
                var batch = DescribeRecipe(converter, recipe);
                if (batch.BatchRuns <= 0)
                    return Reject("This recipe cannot make a bulk batch.");
                long requestedRuns = (long)batch.BatchRuns * Math.Clamp(command.Quantity, 1, 100);
                if (requestedRuns > int.MaxValue)
                    return Reject("The order has too many recipe runs.");
                int runs = (int)requestedRuns;
                if (machine?.IsSmelter == true && IsRefining(recipe))
                {
                    var workers = machines.Where(entry => entry.Key.Grid == factory.Grid && entry.Value.IsSmelter &&
                        entry.Value.Component.Entity.TryGet<PowerableBlockComponent>() is { Enabled: true, Functional: true } &&
                        Recipes(entry.Value.Component).ContainsKey(recipe.Guid))
                        .Select(entry => entry.Value.Component).OrderBy(worker => QueuedOutput(worker, recipe.Outputs[0].Item)).ToArray();
                    int left = runs, used = 0;
                    for (int i = 0; i < workers.Length && left > 0; i++)
                    {
                        int share = RefiningAllocation.ShareRuns(left, workers.Length - i);
                        if (!workers[i].TryEnqueueRecipe(recipe, share)) continue;
                        left -= share;
                        used++;
                        Log.Write($"Shared refining batch · {ItemLabel(recipe.Outputs[0].Item)} · {share} runs · {workers[i].Entity.DEntity}");
                    }
                    return Reject(used == 0 ? "No compatible [Smelter] could accept the batch on this grid."
                        : $"Queued {runs - left:N0} of {runs:N0} refining runs across {used:N0} smelter(s).");
                }
                if (!converter.TryEnqueueRecipe(recipe, runs))
                    return Reject("Machine queue is full.");
                _notice = $"Queued {Math.Max(1, command.Quantity)} batch(es) · {batch.BatchOutput} per batch.";
                Log.Write($"Factory batch queued: {factory.Name} · {runs} runs · {batch.BatchOutput} per batch · {batch.BatchTime} estimated time per batch.");
                return false;
            }
            var recipeBatch = DescribeRecipe(converter, recipe);
            double targetUnits = Math.Ceiling(command.Quantity * recipeBatch.BatchUnits);
            if (command.Quantity is < 1 or > 100 || targetUnits <= 0 || targetUnits > int.MaxValue)
                return Reject("Enter a target from 1 to 100 batches.");
            bool project = command.Kind == ActionKind.Project;
            var catalog = Recipes(converter);
            var targets = factory.Targets
                .Where(target => target.Project != project ||
                    !catalog.TryGetValue(target.Recipe, out var other) || other.Outputs[0].Item != recipe.Outputs[0].Item)
                .Select(target => project && target.Project ? target with { Complete = false } : target).ToList();
            if (targets.Count >= 40)
                return Reject("This factory already has 40 targets.");
            targets.Add(new FactoryTarget(recipe.Guid, (int)targetUnits, project));
            factories[index] = factory with { Targets = targets };
            if (machine?.IsSmelter == true && IsRefining(recipe))
            {
                RemoveSharedTargets(factory.Grid, target => !target.Construction && target.Project == project, recipe.Outputs[0].Item.Guid);
                // Add the replacement after removing superseded targets across the pool.
                factories[index] = factories[index] with { Targets = [.. factories[index].Targets, new(recipe.Guid, (int)targetUnits, project)] };
                _notice = "Shared refining target saved for this grid.";
            }
            else _notice = project ? "Project requirement saved." : "Stock target saved.";
            return true;
        }

        void RemoveSharedTargets(int grid, Func<FactoryTarget, bool> remove, Guid? output = null)
        {
            for (int i = 0; i < factories.Count; i++)
            {
                var record = factories[i];
                if (record.Grid != grid || machines.GetValueOrDefault((record.Grid, record.BlockKey ?? "")) is not { IsSmelter: true } worker)
                    continue;
                var recipes = Recipes(worker.Component);
                factories[i] = record with { Targets = record.Targets.Where(target => !remove(target) ||
                    !recipes.TryGetValue(target.Recipe, out var recipe) || !IsRefining(recipe) ||
                    (output.HasValue && recipe.Outputs[0].Item.Guid != output.Value)).ToList() };
            }
        }

        string Refund(ConstructionDelivery delivery)
        {
            if (delivery.Loan is Guid loanId)
                return ColonyManagement.CancelUnusedYardLoan(loanId) ? "\nUnused financing cancelled." :
                    "\nFinancing cancellation will be retried when the yard refreshes.";
            var wallet = PhysicalShipyard.Wallet(server, player);
            if (wallet is null)
                return "\nRefund unavailable · credit balance could not be read.";
            wallet.ModifyCredits((FixedPoint)(double)delivery.Pricing.Credits);
            Log.Write($"Shipyard refund · {delivery.Pricing.Credits:N0} CR · balance {wallet.Credits}");
            return $"\nRefunded {delivery.Pricing.Credits:N0} CR before welding.";
        }

        BlueprintProduction.WeldTarget? FindLiveTarget(BlueprintProduction.WeldTarget target, Vector3D origin)
        {
            var scan = target.Repair ? BlueprintProduction.ScanRepairs(server, eligibility, origin, yards) :
                BlueprintProduction.Scan(server, eligibility, origin, collectParts: false);
            return scan.WeldTargets?.FirstOrDefault(target.SameProjectAs);
        }

        bool ScanConstruction(ActionKind action, BlueprintProduction.WeldTarget? target, Guid selectedFactory, int slot)
        {
            bool queue = action == ActionKind.QueueConstruction;
            bool quoteOnly = action == ActionKind.QuoteConstruction;
            var factoryRecord = factories.FirstOrDefault(factory => factory.Id == selectedFactory);
            if (queue && factoryRecord is null)
                return Reject("Select a supply factory in Production.");
            var yard = yards.FirstOrDefault(record => record.Slot == slot);
            if (yard is null || !antennas.TryGetValue(yard.Grid, out var antenna))
                return Reject("Build and power a [Shipyard] antenna before scanning.");
            var origin = antenna.Data.GetWorldTransform().Position;
            long scanStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            Log.Write($"Factory construction scan started · {BlueprintProduction.ScanRadiusMetres} m · {(queue ? "queue recheck" : "preview")}");
            BlueprintProduction.Manifest blueprint;
            if ((queue || quoteOnly) && target is not null)
            {
                if (_constructionYard != yard.Grid || _construction?.Build is not { } scan ||
                    scan.WeldTargets?.Any(candidate => ReferenceEquals(candidate, target)) != true)
                    return Reject("Scan again to choose the construction project.");
                if (quoteOnly)
                {
                    var fresh = FindLiveTarget(target, origin);
                    if (fresh is null)
                    {
                        _quote = null;
                        return Reject("The project is finished, moved to another grid, or left shipyard range. Scan builds again.");
                    }
                    scan = scan with { WeldTargets = scan.WeldTargets!.Select(candidate =>
                        ReferenceEquals(candidate, target) ? fresh : candidate).ToArray() };
                    _construction = _construction! with { Build = scan };
                    target = fresh;
                    _highlightTarget = target;
                }
                blueprint = BlueprintProduction.ForDelivery(scan, target);
                if (!PhysicalShipyard.IsInside(server, target, origin))
                {
                    _quote = null;
                    return Reject("The whole ship must fit within 500 m of the shipyard antenna.");
                }
            }
            else if (quoteOnly)
                return Reject("Select a construction target.");
            else
            {
                var construction = BlueprintProduction.Scan(server, eligibility, origin);
                var repairs = BlueprintProduction.ScanRepairs(server, eligibility, origin, yards);
                var builds = (construction.WeldTargets ?? []).Where(candidate => candidate.Grid is not { } grid ||
                    !yards.Any(yard => yard.Grid == GridHelper.GetGridId(grid.Entity.Data))).ToArray();
                var workGrids = builds.Where(candidate => candidate.Grid is not null).Select(candidate => candidate.Grid).ToHashSet();
                var repairTargets = (repairs.WeldTargets ?? []).Where(candidate => !workGrids.Contains(candidate.Grid)).ToArray();
                blueprint = construction with
                {
                    Diagnostics = $"{construction.Diagnostics}\n{repairs.Diagnostics}",
                    WeldTargets = action == ActionKind.ScanRepairs ? [.. repairTargets, .. builds] : [.. builds, .. repairTargets]
                };
                _highlightTarget = null;
            }
            var options = new Dictionary<Guid, (int Factory, ItemConverterComponent Converter, ItemRecipeDefinition Recipe)>();
            var catalogs = new Dictionary<int, Dictionary<Guid, ItemRecipeDefinition>>();
            var routes = new Dictionary<Guid, BlueprintProduction.Route>();
            var inventories = (yardStorage.GetValueOrDefault(yard.Grid) ?? []).Select(entry => entry.Inventory).ToHashSet();
            int supplyGrid = factoryRecord?.Grid ?? yard.Grid;
            for (int i = 0; i < factories.Count; i++)
            {
                var factory = factories[i];
                if (queue && target is not null && factory.Grid != factoryRecord?.Grid)
                    continue;
                var machine = machines.GetValueOrDefault((factory.Grid, factory.BlockKey ?? ""));
            var converter = machine?.Component;
                if (converter is null)
                    continue;
                var recipes = Recipes(converter);
                catalogs.Add(i, recipes);
                if (factory.Grid == supplyGrid) inventories.Add(converter.OutputInventory);
                foreach (var recipe in recipes.Values)
                {
                    var item = recipe.Outputs[0].Item;
                    if (!options.TryAdd(item.Guid, (i, converter, recipe)))
                        continue;
                    routes.Add(item.Guid, ConstructionRoute(converter, recipe));
                }
            }
            var inStock = new Dictionary<Guid, double>();
            foreach (var inventory in inventories)
                foreach (var stack in inventory.Items)
                    inStock[stack.Definition.Guid] = inStock.GetValueOrDefault(stack.Definition.Guid) + (double)stack.Amount;
            var preview = BlueprintProduction.Estimate(blueprint, routes, item => inStock.GetValueOrDefault(item));
            if (quoteOnly && target is not null)
            {
                var materialValue = YardMaterialValue.From(blueprint.Parts.Select(part => (part.Item, part.Units)));
                var price = PhysicalShipyard.Price(target, materialValue, out var dryKg);
                _quote = new YardQuote(yard.Grid, target, preview, price, dryKg, BlueprintProduction.ValueHull(target), materialValue);
                Log.Write($"Shipyard quote · {target.Name} · {dryKg / 1000:N2} t · {price.Credits:N0} CR · {price.Seconds}s");
                return Reject("Shipyard quote updated.");
            }
            if (!queue)
                _quote = null;
            _construction = preview;
            _constructionYard = yard.Grid;
            double elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(scanStarted).TotalMilliseconds;
            Log.Write($"Factory construction scan timing · {elapsedMs:F1} ms");
            Log.Write($"Factory construction scan · {blueprint.Projections} projected · {blueprint.Unfinished} unfinished · " +
                $"{blueprint.Parts.Length} part types · {options.Count} factory outputs · {blueprint.Diagnostics.Replace("\n", " · ")}");
            if (!queue)
                return Reject(blueprint.WeldTargets is { Length: > 0 }
                    ? "Select a ship or hologram for a quote and world highlight."
                    : "No unfinished ships, damaged ships or holograms in shipyard range.");

            int assigned = 0;
            var unassigned = new List<string>();
            foreach (var part in blueprint.Parts)
            {
                if (part.Units <= inStock.GetValueOrDefault(part.Item))
                    continue;
                if (!options.TryGetValue(part.Item, out var option))
                {
                    unassigned.Add($"{part.Units - inStock.GetValueOrDefault(part.Item):N0} × {part.Name} (no recipe on supply grid)");
                    continue;
                }
                var factory = factories[option.Factory];
                var stock = storage.GetValueOrDefault(factory.Grid) ?? [];
                double localStock = OnHand(option.Converter, stock, option.Recipe.Outputs[0].Item);
                int unitsNeededHere = checked((int)Math.Ceiling(part.Units - inStock.GetValueOrDefault(part.Item) + localStock));
                var existing = factory.Targets.Where(target => target.Construction &&
                    catalogs[option.Factory].TryGetValue(target.Recipe, out var candidate) &&
                    candidate.Outputs[0].Item.Guid == part.Item).ToArray();
                var remaining = factory.Targets.Except(existing).ToList();
                if (remaining.Count >= 40)
                {
                    unassigned.Add($"{part.Name} (factory target list full)");
                    continue;
                }
                remaining.Add(new FactoryTarget(option.Recipe.Guid, unitsNeededHere, Project: true, Construction: true));
                factories[option.Factory] = factory with { Targets = remaining };
                assigned++;
            }

            if (assigned == 0 && unassigned.Count == 0)
                return Reject("No component shortages.");
            string missing = unassigned.Count == 0 ? "" : $" · supply manually: {string.Join(", ", unassigned)}";
            _notice = $"Shipyard supply · {assigned} lines queued{missing}";
            Log.Write(_notice);
            return assigned > 0;
        }

        bool Reject(string notice)
        {
            _notice = notice;
            return false;
        }
    }

    private static bool CanCommission(string key) =>
        SkillTrainingMonitor.Level(key, "shipyard") >= ShipyardPricing.RequiredResearchRank;

    private static bool IsRefining(ItemRecipeDefinition recipe) =>
        ((recipe.Outputs[0].Item.Type & ItemTypes.Material) != 0 || IndustrialRecipeTiming.IsOverhaulBar(recipe.Outputs[0].Item.Guid)) &&
        recipe.Inputs.Any(input => (input.Item.Type & ItemTypes.Ore) != 0);

    private static Dictionary<Guid, double> ReadStock(IEnumerable<InventoryComponent> inventories)
    {
        var stock = new Dictionary<Guid, double>();
        foreach (var inventory in inventories)
            foreach (var stack in inventory.Items)
                stock[stack.Definition.Guid] = stock.GetValueOrDefault(stack.Definition.Guid) + (double)stack.Amount;
        return stock;
    }

    private static ItemConverterComponent.ConversionQueueItem? FirstRefiningJob(ItemConverterComponent machine)
    {
        if (machine.Data.TryGet<ItemConverterComponent.ConversionQueueItem>(out var current) && current.Times > 0)
            return current;
        return machine.Data.TryGet<ItemConverterComponent.ConversionQueueData>(out var queue) && queue.ConversionQueue.Count > 0
            ? queue.ConversionQueue[0] : null;
    }

    private static bool ReadyToQueue(ItemConverterComponent machine) =>
        machine.Entity.TryGet<PowerableBlockComponent>() is { Enabled: true, Functional: true } &&
        FirstRefiningJob(machine) is null;

    private static void FeedOre(ItemConverterComponent machine, ItemRecipeDefinition recipe, List<InventoryComponent> ore, int runs, int workersRemaining)
    {
        if (runs <= 0 || ore.Count == 0) return;
        var destination = machine.InputInventory;
        foreach (var input in ProductionResearch.Inputs(machine, recipe))
        {
            if ((input.Item.Type & ItemTypes.Ore) == 0) continue;
            var left = (FixedPoint)((double)input.Amount * runs) - destination.CountItem(input.Item);
            // Share a scarce stockpile among the remaining machines without splitting a recipe input.
            double available = ore.Sum(source => (double)source.CountItem(input.Item));
            double perMachine = Math.Max((double)input.Amount, available / workersRemaining);
            left = (FixedPoint)Math.Min((double)left, perMachine);
            foreach (var source in ore)
                for (int slot = source.Items.Length - 1; slot >= 0 && left > 0; slot--)
                    if (source.Items[slot].Definition.Guid == input.Item.Guid)
                        left -= source.TransferByIdx(destination, slot, null, left, allowPartial: true);
        }
    }

    internal static void SupplyColonyMarket(ItemConverterComponent machine, InventoryComponent[] stock, InventoryComponent[] feed)
    {
        if (machine.Entity.TryGet<PowerableBlockComponent>() is not { Enabled: true, Functional: true }) return;
        var output = machine.OutputInventory;
        for (int slot = output.Items.Length - 1; slot >= 0; slot--)
        {
            var item = output.Items[slot];
            if (!Manufactured(item.Definition)) continue;
            var left = item.Amount;
            double room = StockRoom(item.Definition);
            if (room <= 0) continue;
            if (room < (double)left) left = (FixedPoint)room;
            if (left <= 0) continue;
            foreach (var destination in stock)
            {
                left -= output.TransferByIdx(destination, slot, null, left, allowPartial: true);
                if (left <= 0) break;
            }
        }
        if (!ReadyToQueue(machine) || output.Items.Length > 0) return;

        var input = machine.InputInventory;
        foreach (var recipe in Recipes(machine).Values
            .Where(recipe => recipe.Outputs.All(item => Manufactured(item.Item) &&
                StockRoom(item.Item) >= OutputAmount(machine, recipe, item.Item)))
            .Where(recipe => recipe.Inputs.Any(item => (item.Item.Type & (ItemTypes.Ore | ItemTypes.Material)) != 0))
            .OrderBy(recipe => stock.Sum(bin => (double)bin.CountItem(recipe.Outputs[0].Item)) /
                Math.Max(1, OutputAmount(machine, recipe, recipe.Outputs[0].Item))))
        {
            var needed = ProductionResearch.Inputs(machine, recipe).GroupBy(part => part.Item)
                .Select(group => (Item: group.Key, Units: group.Sum(part => (double)part.Amount)))
                .Where(part => part.Units > 0).ToArray();
            if (needed.Length == 0 || needed.Any(part => Available(part.Item, part.Units) < part.Units)) continue;
            foreach (var part in needed)
            {
                double missing = Math.Max(0, part.Units - (double)input.CountItem(part.Item));
                missing = Feed(feed, part.Item, missing);
                if (missing > 0)
                    Feed(stock, part.Item, Math.Min(missing, MarketAvailable(part.Item, part.Units)));
            }
            if (needed.All(part => (double)input.CountItem(part.Item) >= part.Units))
                machine.TryEnqueueRecipe(recipe, 1);
            break;
        }

        double Available(ItemDefinition item, double batch) =>
            (double)input.CountItem(item) + feed.Sum(bin => (double)bin.CountItem(item)) + MarketAvailable(item, batch);
        double MarketAvailable(ItemDefinition item, double batch)
        {
            double units = stock.Sum(bin => (double)bin.CountItem(item));
            // Leave one recipe's worth of refined material available for sale.
            return (item.Type & ItemTypes.Material) != 0 ? Math.Max(0, units - batch) : units;
        }
        double StockRoom(ItemDefinition item)
        {
            double kg = (double)item.MassPerUnit;
            return (kg > 0 ? (double)ColonyTrade.MaxStockKg / kg : ColonyTrade.QuantityLimit) -
                stock.Sum(bin => (double)bin.CountItem(item));
        }
        double Feed(InventoryComponent[] sources, ItemDefinition item, double missing)
        {
            var left = (FixedPoint)missing;
            foreach (var source in sources)
                for (int slot = source.Items.Length - 1; slot >= 0 && left > 0; slot--)
                    if (source.Items[slot].Definition.Guid == item.Guid)
                        left -= source.TransferByIdx(input, slot, null, left, allowPartial: true);
            return (double)left;
        }
        static bool Manufactured(ItemDefinition item) =>
            (item.Type & (ItemTypes.Material | ItemTypes.Component)) != 0 &&
            ColonyManagement.MarketPrice(item) is not null;
    }

    private static Dictionary<Guid, ItemRecipeDefinition> Recipes(ItemConverterComponent converter)
    {
        var result = new Dictionary<Guid, ItemRecipeDefinition>();
        foreach (var category in converter.Definition.RecipeDefinitions)
        foreach (var group in category.Value)
        foreach (var recipe in group.Recipes)
            if (recipe.Outputs.Length > 0 && recipe.Outputs[0].Amount > 0)
                result.TryAdd(recipe.Guid, recipe);
        return result;
    }

    private static BlueprintProduction.Route ConstructionRoute(ItemConverterComponent converter, ItemRecipeDefinition recipe)
    {
        var output = recipe.Outputs[0].Item;
        return new(output.Guid, OutputAmount(converter, recipe, output),
            ProductionResearch.Inputs(converter, recipe).Select(input => new BlueprintProduction.Input(input.Item.Guid, ItemLabel(input.Item),
                (double)input.Amount, (input.Item.Type & ItemTypes.Ore) != 0,
                (input.Item.Type & ItemTypes.Material) != 0 || IndustrialRecipeTiming.IsOverhaulBar(input.Item.Guid))).ToArray());
    }

    private static string RecipeLabel(ItemRecipeDefinition recipe) =>
        string.Join(" + ", recipe.Outputs.Select(output => ItemLabel(output.Item)));

    internal static string ItemLabel(ItemDefinition item)
    {
        string localized = item.DisplayName.EvaluateText();
        if (!string.IsNullOrWhiteSpace(localized) && localized != item.DisplayName.TextId.ToString())
            return localized;

        string name = item.DebugNameShort.Split(' ', 2)[0];
        if (name.StartsWith("Item", StringComparison.Ordinal) && name.Length > 4)
            name = name[4..];
        if (name.EndsWith("Item", StringComparison.Ordinal) && name.Length > 4)
            name = name[..^4];
        return System.Text.RegularExpressions.Regex.Replace(name.Replace('_', ' '), "(?<=[a-z0-9])(?=[A-Z])", " ");
    }

    private static Recipe DescribeRecipe(ItemConverterComponent converter, ItemRecipeDefinition recipe)
    {
        double primary = OutputAmount(converter, recipe, recipe.Outputs[0].Item);
        double required = primary > 0 ? Math.Ceiling(BatchTarget / primary) : double.PositiveInfinity;
        if (!double.IsFinite(required) || required > 100_000)
            return new Recipe(recipe.Guid, RecipeLabel(recipe), 0, "", "", "",
                recipe.Outputs[0].Item.Guid, ItemLabel(recipe.Outputs[0].Item), 0, 0);

        int runs = Math.Max(1, (int)required);
        double efficiency = (double)converter.Definition.EfficiencyMultiplier;
        string output = string.Join(" + ", recipe.Outputs.Select(item =>
            $"{(double)item.Amount * efficiency * runs:#,0.##} {ItemLabel(item.Item)}"));
        var adjusted = ProductionResearch.Inputs(converter, recipe);
        string inputs = string.Join(" + ", adjusted.Select(item =>
            $"{(double)item.Amount * runs:#,0.##} {ItemLabel(item.Item)}"));
        var savings = adjusted.Zip(recipe.Inputs).Where(pair => pair.First.Amount != pair.Second.Amount)
            .Select(pair => $"{ItemLabel(pair.First.Item)} {pair.Second.Amount} → {pair.First.Amount} per run").ToArray();
        double speed = converter.Definition.SpeedMultiplier;
        if (converter.Data.TryGet<ItemConverterComponent.StaticItemConverterData>(out var live))
            speed = live.SpeedMultiplier;
        double seconds = recipe.TimeToConvert.TotalSeconds * runs / (speed * ProductionResearch.Speed(converter, recipe));
        string time = double.IsFinite(seconds) && seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(Math.Ceiling(seconds)).ToString("g") : "unknown";
        return new Recipe(recipe.Guid, RecipeLabel(recipe), runs, output, inputs, time,
            recipe.Outputs[0].Item.Guid, ItemLabel(recipe.Outputs[0].Item), primary * runs, 0,
            Savings: savings.Length > 0 ? string.Join(" · ", savings) : null);
    }

    private static string Untag(string name) => name.Replace(FactoryTag, "", StringComparison.OrdinalIgnoreCase)
        .Replace(SmelterTag, "", StringComparison.OrdinalIgnoreCase).Trim();
    private static string SafeName(string name) => name[..Math.Min(name.Length, 120)].Replace('\r', ' ').Replace('\n', ' ');

    private static double OutputAmount(ItemConverterComponent converter, ItemRecipeDefinition recipe, ItemDefinition item) =>
        recipe.Outputs.Where(output => output.Item == item).Sum(output => (double)(output.Amount * converter.Definition.EfficiencyMultiplier));

    private static double OnHand(ItemConverterComponent converter, List<(string Name, InventoryComponent Inventory)> stock, ItemDefinition item) =>
        (double)converter.OutputInventory.CountItem(item) + Stored(stock, item);

    private static double Stored(List<(string Name, InventoryComponent Inventory)> stock, ItemDefinition item) =>
        stock.Sum(container => (double)container.Inventory.CountItem(item));

    private static double QueuedOutput(ItemConverterComponent converter, ItemDefinition item)
    {
        double quantity = 0;
        if (converter.Data.TryGet<ItemConverterComponent.ConversionQueueItem>(out var current))
            quantity += current.Times * OutputAmount(converter, current.Recipe.Value, item);
        if (converter.Data.TryGet<ItemConverterComponent.ConversionQueueData>(out var queue))
            foreach (var queued in queue.ConversionQueue)
                quantity += queued.Times * OutputAmount(converter, queued.Recipe.Value, item);
        return quantity;
    }

    private static string Status(ItemConverterComponent converter)
    {
        if (converter.Crafting)
            return converter.Data.TryGet<ItemConverterComponent.CurrentRecipeData>(out var current)
                ? $"Producing · current run {Math.Max(0, current.TimeLeft.TotalSeconds):0}s left" : "Producing";
        if (converter.Data.TryGet<ItemConverterComponent.RecipeFailureReasonData>(out var data))
        {
            var reason = data.FailureReason;
            if (reason.HasFlag(ItemConverterComponent.FailureReasons.Unfunctional)) return "Machine damaged or incomplete";
            if (reason.HasFlag(ItemConverterComponent.FailureReasons.Disabled)) return "Machine switched off";
            if (reason.HasFlag(ItemConverterComponent.FailureReasons.MissingResource)) return "Waiting for power";
            if (reason.HasFlag(ItemConverterComponent.FailureReasons.InventoryFull)) return "Output full";
            if (reason.HasFlag(ItemConverterComponent.FailureReasons.MissingItems)) return "Waiting for ingredients";
        }
        return "Idle";
    }
}
