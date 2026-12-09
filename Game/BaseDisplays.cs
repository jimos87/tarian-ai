using System.Collections.Concurrent;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Units;
using Keen.VRage.Physics.Data;
using SE2Core;
using Tarian.Companion;
using GameBuffer = Keen.VRage.Library.Memory.Buffer;

namespace SE2TARIAN.Game;

internal static class BaseDisplays
{
    private static readonly ConcurrentDictionary<Scene, HashSet<LcdMultiPanelComponent>> Active = new();
    internal static readonly Guid Electricity = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    private static Feature _feature = null!;
    private static Session? _lastSession;
    private static double _nextSample;
    private static bool _lastQra;
    private sealed record MenuSnapshot(string Key, string Text, InstrumentPanel[] BasePages);
    private sealed record StockLine(AboardCargo Cargo, decimal Kg, ItemTypes Category);
    private static MenuSnapshot? _menu;
    private static volatile bool _showMenu;

    public static void ShowOnMenu(bool visible) => _showMenu = visible;
    public static string ReadMenu(string key) =>
        Volatile.Read(ref _menu) is { } menu && menu.Key == key ? menu.Text : "Reading nearby bases…";

    public static void Declare() => _feature = Feature.Define("TARIAN Base Management LCD", _ => { });

    public static void Tick(Session server, string key, double now) => _feature.Run(() =>
    {
        var qra = QraControl.Read(key);
        if (ReferenceEquals(server, _lastSession) && now < _nextSample && _lastQra == qra.Active)
            return;
        _lastSession = server;
        _lastQra = qra.Active;
        _nextSample = now + 3;
        var eligibility = RewardEligibility.Capture(server, key);
        var previous = Active.GetValueOrDefault(server.Scene) ?? [];
        var current = new HashSet<LcdMultiPanelComponent>();
        var pages = new Dictionary<CubeGridComponent, BaseReadings>();
        var industryPages = new Dictionary<(CubeGridComponent, int), InstrumentPanel>();
        var stationCargo = new Dictionary<CubeGridComponent, StockLine[]>();
        int rotatingIndex = (int)(now / 10) % TagReference.BaseTags.Length;
        var industry = FactoryProduction.Read(key);
        var training = SkillTrainingMonitor.Read(key);
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var client = Sessions.Client;
        var controlled = EngineeringTelemetry.ReadControlledGrid(client);
        var shipReadings = EngineeringTelemetry.Read(client);
        var iff = IffService.Read(key);
        bool menuOnly = DisplayRouting.Settings().Output == DisplayOutput.MenuOnly;
        int emergencyDisplays = 0;
        var berthSignals = new BerthSignals.Sample(shipReadings?.Departure, EngineeringTelemetry.ReadDocked(client));
        var lcds = menuOnly && !qra.Active
            ? Enumerable.Empty<Entity>() : server.GetEntitiesOfType<LcdMultiPanelComponent>();
        foreach (var entity in lcds)
        {
            if (entity.TryGet<LcdMultiPanelComponent>() is not { SurfaceCount: > 0 } lcd ||
                entity.TryGet<CubeBlockComponent>() is not FunctionalBlockComponent { Grid: { } grid } block)
                continue;
            var display = block.DisplayName;
            string name = display.EvaluateText() ?? display.RawText ?? "";
            if ((long)eligibility.Player == 0)
                continue;
            var owner = entity.TryGet<OwnershipComponent>()?.Owner ?? grid.Entity.TryGet<OwnershipComponent>()?.Owner;
            if (owner is { } identity && (long)identity != 0 && !eligibility.Includes(entity))
                continue;
            if (qra.Active && name.Contains("[QRA LCD]", StringComparison.OrdinalIgnoreCase) && eligibility.Includes(entity))
            {
                CockpitDisplays.WriteBase(lcd, IffLcd.Alert);
                current.Add(lcd);
                emergencyDisplays++;
                continue;
            }
            if (menuOnly) continue;
            int gridId = GridHelper.GetGridId(grid.Entity.Data);
            int baseIndex = Array.FindIndex(TagReference.BaseTags, entry => name.Contains(entry.Tag, StringComparison.OrdinalIgnoreCase));
            if (baseIndex < 0 && name.Contains("[BM]", StringComparison.OrdinalIgnoreCase)) baseIndex = rotatingIndex;
            var iffRole = TagReference.IffTags.FirstOrDefault(entry => entry.View != "QRA emergency" &&
                name.Contains(entry.Tag, StringComparison.OrdinalIgnoreCase)).View;
            var page = BerthSignals.Tag(name, "[Berth Sign:") is { } berthCode
                ? berthSignals.Page(grid, berthCode) : IffLcd.Page(iffRole, iff, qra, gridId >= 0 ? gridId : null);
            if (page is null && name.Contains("[Mining Orders LCD]", StringComparison.OrdinalIgnoreCase) &&
                CockpitDisplays.IsMiningVessel(grid.DisplayName.EvaluateText() ?? ""))
                page = CockpitDisplays.MiningOrdersPage(industry?.MiningOrder);
            page ??= baseIndex >= 0 ? BasePage(grid, baseIndex) :
                name.Contains("[Treasury LCD]", StringComparison.OrdinalIgnoreCase) ? TreasuryPage(key) :
                name.Contains("[Port ATC LCD]", StringComparison.OrdinalIgnoreCase) ? PortPage(grid) :
                name.Contains("[Factory LCD]", StringComparison.OrdinalIgnoreCase) ? FactoryPage(industry, gridId) :
                name.Contains("[Research LCD]", StringComparison.OrdinalIgnoreCase) ? ResearchPage(training) : null;
            if (page is null)
            {
                string? yardView = TagReference.StationTags.FirstOrDefault(route =>
                    route.View.StartsWith("Shipyard ", StringComparison.Ordinal) &&
                    name.Contains(route.Tag, StringComparison.OrdinalIgnoreCase)).View;
                page = ShipyardPage(yardView, industry, gridId);
            }
            if (page is null)
            {
                bool stockValue = name.Contains(TagReference.StockValueLcd, StringComparison.OrdinalIgnoreCase);
                ItemTypes? stockCategory =
                    name.Contains(TagReference.OreLcd, StringComparison.OrdinalIgnoreCase) ? ItemTypes.Ore :
                    name.Contains(TagReference.IngotsLcd, StringComparison.OrdinalIgnoreCase) ? ItemTypes.Material :
                    name.Contains(TagReference.ComponentsLcd, StringComparison.OrdinalIgnoreCase) ? ItemTypes.Component : null;
                string? shipView = DisplayRouting.ShipTags.FirstOrDefault(route =>
                    name.Contains(route.Tag, StringComparison.OrdinalIgnoreCase)).View;
                if (stockValue || stockCategory.HasValue || ((shipView is "Cargo" or "Mining") &&
                    grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static))
                {
                    if (!stationCargo.TryGetValue(grid, out var stock))
                        stationCargo.Add(grid, stock = ReadStationCargo(grid));
                    page = StationCargoPage(stock, stockCategory ?? (!stockValue && shipView == "Mining" ? ItemTypes.Ore : null));
                }
                else if (shipView is not null)
                {
                    bool isMonitored = ReferenceEquals(grid.Entity, controlled);
                    if (isMonitored) wanted.Add(shipView);
                    page = DisplayRouting.ShipPage(shipView, isMonitored ? shipReadings : null);
                }
                else if (name.Contains("[Character LCD]", StringComparison.OrdinalIgnoreCase))
                    page = DisplayRouting.CharacterPage();
            }
            if (page is null) continue;
            CockpitDisplays.WriteBase(lcd, page);
            current.Add(lcd);
            if (!previous.Contains(lcd))
                Log.Write($"Base instrumentation · {grid.DisplayName.EvaluateText()} · {name} · block {entity.DEntity}");
        }
        berthSignals.Finish();
        foreach (var lcd in previous)
            if (!current.Contains(lcd))
                CockpitDisplays.ReleaseBase(lcd);
        Active[server.Scene] = current;
        QraControl.RegisterOutputs(key, displays: emergencyDisplays);
        DisplayRouting.SetShipViews(wanted);

        if (_showMenu)
        {
            var position = server.GetEntitiesOfType<CharacterComponent>()
                .FirstOrDefault(entity => entity.TryGet<OwnershipComponent>()?.Owner == eligibility.Player);
            var nearby = new List<(CubeGridComponent Grid, double Distance)>();
            if (position is not null)
            {
                var origin = position.Data.GetWorldTransform().Position;
                foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
                {
                    if (entity.TryGet<CubeGridComponent>() is not { } grid ||
                        entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
                        continue;
                    var owner = entity.TryGet<OwnershipComponent>()?.Owner;
                    if (owner is { } identity && (long)identity != 0 && !eligibility.Includes(entity))
                        continue;
                    double distance = (entity.Data.GetWorldTransform().Position - origin).LengthSquared();
                    if (distance <= 500 * 500)
                        nearby.Add((grid, distance));
                }
            }
            string text = string.Join("\n\n", nearby.OrderBy(entry => entry.Distance).Take(3).Select(entry =>
            {
                var page = ReadBase(entry.Grid).Summary;
                return $"{entry.Grid.DisplayName.EvaluateText()} · {Math.Sqrt(entry.Distance):N0} m\nPower use · {page.Reading}\n" +
                    string.Join("\n", page.Rows.Select(row => $"{row.Label} · {row.Value}"));
            }));
            var nearest = nearby.OrderBy(entry => entry.Distance).FirstOrDefault().Grid;
            var stationPages = nearest is null ? [] : Enumerable.Range(0, TagReference.BaseTags.Length)
                .Select(index => BasePage(nearest, index)).ToArray();
            Volatile.Write(ref _menu, new MenuSnapshot(key, text.Length == 0 ? "No nearby base grids within 500 m." : text, stationPages));
        }

        InstrumentPanel BasePage(CubeGridComponent grid, int index)
        {
            if (index is 0 or 1 or 3)
            {
                var reading = ReadBase(grid);
                return index switch { 0 => reading.Power, 1 => reading.Storage, _ => reading.Supplies };
            }
            var page = (grid, index);
            if (!industryPages.TryGetValue(page, out var display))
            {
                display = index == 2 ? ProductionPage(grid, industry) : PortPage(grid);
                industryPages.Add(page, display);
            }
            return display;
        }

        BaseReadings ReadBase(CubeGridComponent grid)
        {
            if (!pages.TryGetValue(grid, out var page))
                pages.Add(grid, page = Capture(grid));
            return page;
        }
    });

    internal static InstrumentPanel MenuPage(string view, string key)
    {
        if (TagReference.IffTags.Any(entry => entry.View == view))
            return IffLcd.Page(view, IffService.Read(key), QraControl.Read(key), null) ??
                Lines("QRA EMERGENCY", [], "Standby");
        int baseIndex = Array.FindIndex(TagReference.BaseTags, entry => entry.View == view);
        if (baseIndex >= 0)
            return Volatile.Read(ref _menu) is { } menu && menu.Key == key && baseIndex < menu.BasePages.Length
                ? menu.BasePages[baseIndex] : Lines(view.ToUpperInvariant(), [], "No nearby base grids within 500 m.");

        var industry = FactoryProduction.Read(key);
        int quoteGrid = industry?.Quote?.Grid ?? -1;
        return view switch
        {
            "Port ATC" => Lines("PORT CONTROL", [], "Place a [Port ATC LCD] on your station grid to see its berths"),
            "Colony treasury" => TreasuryPage(key),
            "Factory" => FactoryPage(industry, industry?.Factories.FirstOrDefault()?.Grid ?? -1),
            "Shipyard quote" => YardQuotePage(industry, quoteGrid),
            "Shipyard build" => YardBuildPage(industry, industry?.Build?.Grid ?? -1),
            "Shipyard progress" => YardProgressPage(industry, industry?.Build?.Grid ?? -1),
            "Shipyard ores" => YardMaterials(industry, quoteGrid, "ORE"),
            "Shipyard ingots" => YardMaterials(industry, quoteGrid, "INGOTS"),
            "Shipyard parts" => YardMaterials(industry, quoteGrid, "COMPONENTS"),
            "Contacts" => Lines("CONTACTS", industry?.IffContacts ?? [], "No contacts"),
            "Construction delivery" => Lines("DELIVERY", industry?.DeliveryStatus is { } status ? [status] : [], "No delivery"),
            "Construction ore" => Lines("CONSTRUCTION ORE", industry?.OreTargets ?? [], "No construction ore target"),
            "Research" => ResearchPage(SkillTrainingMonitor.Read(key)),
            "Character" => DisplayRouting.CharacterPage(),
            _ => Lines("BASE", [ReadMenu(key)], "No nearby base")
        };
    }

    private static InstrumentPanel TreasuryPage(string key)
    {
        var colony = ColonyManagement.Read(key);
        return colony is null ? Lines("COLONY TREASURY", [], "Waiting for colony telemetry")
            : new("COLONY TREASURY", $"{colony.Treasury:N0} CR", colony.Name,
                [new("Market budget", $"{colony.Market:N0} CR"), new("Wages", $"{colony.Wages:N0} CR"),
                 new("Engineering income", $"{ColonyEconomy.EngineeringCreditsPerSecond * 60:N0} CR/min"),
                 new("Residents", $"{colony.Residents}/{colony.Housing}"),
                 new("Next period", TimeSpan.FromSeconds(colony.NextPeriod).ToString(@"mm\:ss")), new(colony.Receipt, "")]);
    }

    private static InstrumentPanel PortPage(CubeGridComponent grid)
    {
        if (grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
            return Lines("PORT CONTROL", [], "Install on a static station grid");

        var rules = PortRules.Read(grid);
        var berths = grid.CubeBlockStorage.GetAllCubeBlocks().ToArray()
            .OfType<FunctionalBlockComponent>()
            .Where(block => block.EffectiveBuildProgress >= BlueprintProduction.FinishedIntegrity)
            .Select(block => (Name: block.DisplayName.EvaluateText() ?? "", Connector: block.Entity.TryGet<ConnectorComponent>()))
            .Where(berth => berth.Connector is not null && berth.Name.Contains("[Berth]", StringComparison.OrdinalIgnoreCase))
            .OrderBy(berth => berth.Name)
            .Select(berth => new InstrumentRow(
                berth.Name.Replace("[Berth]", "", StringComparison.OrdinalIgnoreCase).Trim(),
                berth.Connector!.IsConnected ? "Occupied" : "Open"))
            .Take(8).ToArray();
        return new("PORT CONTROL", rules.Controller ?? rules.Name,
            berths.Length == 0 ? "Name station connectors [Berth] followed by their callsign" : "Station berth status", berths);
    }

    private static InstrumentPanel? ShipyardPage(string? view, FactoryProduction.ScreenData? industry, int gridId) =>
        view switch
        {
            "Shipyard quote" => YardQuotePage(industry, gridId),
            "Shipyard build" => YardBuildPage(industry, gridId),
            "Shipyard progress" => YardProgressPage(industry, gridId),
            "Shipyard ores" => YardMaterials(industry, gridId, "ORE"),
            "Shipyard ingots" => YardMaterials(industry, gridId, "INGOTS"),
            "Shipyard parts" => YardMaterials(industry, gridId, "COMPONENTS"),
            _ => null
        };

    private static InstrumentPanel YardQuotePage(FactoryProduction.ScreenData? industry, int gridId)
    {
        if (industry?.Quote is not { } quote || quote.Grid != gridId)
            return Lines("SHIPYARD QUOTE", [], "Select a ship in Construction");
        var materials = quote.Materials;
        return new InstrumentPanel("SHIPYARD QUOTE", $"{quote.Pricing.Credits:N0} CR", quote.Target.Name,
            [
                new("Hull value (Keen)", quote.Hull.Display),
                new("Parts · Keen buy / sell", $"{quote.MaterialValue.Retail:N0} / {quote.MaterialValue.Payout:N0} CR" +
                    (quote.MaterialValue.Partial ? " partial" : "")),
                new("Economy fee", $"{quote.Pricing.ForPayment(YardPayment.Economy).Credits:N0} CR"),
                new("Clang Finance LTD", $"{quote.Pricing.LoanTotal:N0} CR repay"),
                new("Dry mass", $"{quote.DryKg / 1000:N2} t"),
                new("Minimum build time", TimeSpan.FromSeconds(quote.Pricing.Seconds).ToString("g")),
                new("Components", MaterialLine(materials.Requirements)),
                new("Ingots", MaterialLine(materials.Ingots ?? [])),
                new("Ore", MaterialLine(materials.Ore)),
                new("Unresolved recipe paths", materials.Unresolved.Length.ToString())
            ]);
    }

    private static InstrumentPanel YardBuildPage(FactoryProduction.ScreenData? industry, int gridId)
    {
        if (industry?.Build is not { } build || build.Grid != gridId)
            return Lines("SHIPYARD BUILD", [], "No paid order at this yard");
        double progress = build.Total > 0 ? build.Welded / (double)build.Total : 0;
        bool completed = build.Status.StartsWith("Delivery complete", StringComparison.Ordinal) ||
            build.Status.StartsWith("Repair complete", StringComparison.Ordinal);
        return new InstrumentPanel("SHIPYARD BUILD", completed ? "READY" : $"{progress:P0}", build.Ship,
            [
                new("Blocks welded", $"{build.Welded:N0} / {build.Total:N0}"),
                new("Next pass", build.NextPass > 0 ? $"{build.NextPass}s" : "—"),
                new("Payment", build.PaymentReceipt),
                new("Range", $"{BlueprintProduction.ScanRadiusMetres} m"),
                new(build.Status.Split('\n')[0], "")
            ], progress);
    }

    private static InstrumentPanel YardProgressPage(FactoryProduction.ScreenData? industry, int gridId)
    {
        if (industry?.Build is not { } build || build.Grid != gridId)
            return Lines("SHIPYARD PROGRESS", [], "No paid order at this yard");
        double parts = build.RequiredParts == 0 ? 1 : build.ReadyParts / (double)build.RequiredParts;
        double blocks = build.Total == 0 ? 0 : build.Welded / (double)build.Total;
        return new("SHIPYARD PROGRESS", build.Ship, build.PaymentReceipt,
            [new("Components ready or used", $"{parts:P0} · {build.ReadyParts:N0}/{build.RequiredParts:N0}", parts),
             new("Build complete", $"{blocks:P0} · {build.Welded:N0}/{build.Total:N0}", blocks)], PinnedRows: 2);
    }

    private static string MaterialLine(string[] rows) => rows.Length switch
    {
        0 => "—",
        1 => rows[0],
        _ => $"{rows[0]} + {rows.Length - 1} more"
    };

    private static InstrumentPanel YardMaterials(FactoryProduction.ScreenData? industry, int gridId, string type)
    {
        string[] rows = industry?.Quote is { } quote && quote.Grid == gridId ? type switch
        {
            "ORE" => quote.Materials.Ore,
            "INGOTS" => quote.Materials.Ingots ?? [],
            _ => quote.Materials.Requirements
        } : [];
        return Lines($"SHIPYARD {type}", rows, "No materials in the active quote");
    }

    private static InstrumentPanel Lines(string title, string[] lines, string empty)
    {
        var rows = lines.SelectMany(line => line.Split('\n')).Take(5).Select(line => new InstrumentRow(line, "")).ToArray();
        return new InstrumentPanel(title, "", rows.Length == 0 ? empty : null, rows);
    }

    private static InstrumentPanel FactoryPage(FactoryProduction.ScreenData? industry, int grid)
    {
        var factory = industry?.Factories.FirstOrDefault(machine => machine.Grid == grid);
        return Lines("FACTORY", factory is null ? [] : [factory.Name, factory.Status, .. factory.Orders],
            "No tagged factory on this grid");
    }

    private static InstrumentPanel ResearchPage(TrainingState? state)
    {
        if (state?.Queue.FirstOrDefault() is not { } entry || SkillTree.Find(entry.Skill) is not { } skill)
            return new InstrumentPanel("RESEARCH", "", "No active training", []);
        int duration = SkillTree.Seconds(skill, entry.Level);
        double elapsed = state.Progress.GetValueOrDefault(skill.Id);
        return new InstrumentPanel("RESEARCH", $"Level {entry.Level}", state.Paused ? "Paused" : "Training",
            [new(skill.Name, $"{elapsed / duration:P0}"), new("Queue", $"{state.Queue.Count} levels")], elapsed / duration);
    }

    public static void Release(Scene scene)
    {
        if (Active.TryRemove(scene, out var displays))
            foreach (var lcd in displays)
                CockpitDisplays.ReleaseBase(lcd);
    }

    private sealed record BaseReadings(InstrumentPanel Summary, InstrumentPanel Power, InstrumentPanel Storage, InstrumentPanel Supplies);

    private static InstrumentPanel ProductionPage(CubeGridComponent grid, FactoryProduction.ScreenData? industry)
    {
        int id = GridHelper.GetGridId(grid.Entity.Data);
        var machines = industry?.Factories.Where(factory => factory.Grid == id).ToArray() ?? [];
        return new InstrumentPanel("BASE PRODUCTION", $"{machines.Length} machines",
            machines.Length == 0 ? "Tag compatible blocks [Factory] or [Smelter]" : "Tagged machines on this grid",
            machines.Select(machine => new InstrumentRow(machine.Name, machine.Status)).Take(5).ToArray());
    }

    private static StockLine[] ReadStationCargo(CubeGridComponent grid)
    {
        var units = new Dictionary<ItemDefinition, decimal>();
        var visited = new HashSet<InventoryComponent>(ReferenceEqualityComparer.Instance);
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is null) continue;
            foreach (var component in block.Entity.Components)
            {
                if (component is not InventoryComponent inventory || !visited.Add(inventory)) continue;
                foreach (var stack in inventory.Items)
                {
                    var item = stack.Definition;
                    if (stack.Amount <= 0 || (item.Type & (ItemTypes.Ore | ItemTypes.Material | ItemTypes.Component)) == 0)
                        continue;
                    units[item] = units.GetValueOrDefault(item) + (decimal)(double)stack.Amount;
                }
            }
        }
        return units.Select(entry =>
        {
            var (item, quantity) = entry;
            decimal mass = (decimal)(double)item.MassPerUnit * quantity;
            ItemTypes category = (item.Type & ItemTypes.Ore) != 0 ? ItemTypes.Ore :
                (item.Type & ItemTypes.Component) != 0 ? ItemTypes.Component : ItemTypes.Material;
            return new StockLine(new AboardCargo(item.Guid, FactoryProduction.ItemLabel(item), (double)quantity,
                    category == ItemTypes.Ore ? (double)mass : null,
                    ColonyManagement.MarketPrice(item)?.Buyback * quantity, CommodityPricing.KeenValue(item.Guid, quantity)), mass, category);
        }).OrderByDescending(entry => entry.Kg).ToArray();
    }

    private static InstrumentPanel StationCargoPage(StockLine[] stock, ItemTypes? category)
    {
        var items = category.HasValue ? stock.Where(line => line.Category == category.Value).ToArray() : stock;
        string title = category switch
        {
            ItemTypes.Ore => "ORE STOCK",
            ItemTypes.Material => "INGOT STOCK",
            ItemTypes.Component => "COMPONENT STOCK",
            _ => "STOCK VALUE"
        };
        return new(title, $"{items.Sum(line => line.Kg) / 1000:N2} t", items.Length > 0 ? "Stored on this grid" : "No stock on this grid",
            [new("Colony est.", CockpitDisplays.PriceTotal(items.Select(line => line.Cargo.BuybackValue))),
             new("Sell to Keen", CockpitDisplays.PriceTotal(items.Select(line => CommodityPricing.KeenStationPayout(line.Cargo.KeenValue)))),
             new("Buy from Keen", CockpitDisplays.PriceTotal(items.Select(line => line.Cargo.KeenValue))),
             .. items.Select(line => new InstrumentRow(line.Cargo.Name, $"{line.Cargo.Units:N2} units"))], PinnedRows: 3);
    }

    private static BaseReadings Capture(CubeGridComponent grid)
    {
        double consumed = 0, generated = 0, available = 0, storedMass = 0, storageCapacity = 0;
        int containers = 0, nearlyFull = 0;
        double ore = 0, ingots = 0, parts = 0;
        var cargo = new Dictionary<ItemDefinition, double>();
        var bins = new List<(string Name, double Filled, double Capacity)>();
        using var resources = GameBuffer.Inline16<ResourceNodeData>("Tarian base resource readings");
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is null)
                continue;
            foreach (var component in block.Entity.Components)
            {
                if (component is not IResourceNode node || component is ResourceContainerComponent)
                    continue;
                resources.Clear();
                node.GetResources(resources);
                foreach (var reading in resources)
                {
                    if (reading.Resource?.Guid != Electricity || reading.Resource.FlowRateUnits != Unit.Kilowatts)
                        continue;
                    if (reading.IsConsumer)
                        consumed += (double)reading.Current;
                    else
                    {
                        generated += (double)reading.Current;
                        available += (double)reading.CurrentMax;
                    }
                }
            }
            string definition = block.Definition.DebugNameShort;
            if (!definition.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) &&
                !definition.Contains("Crate", StringComparison.OrdinalIgnoreCase) &&
                !definition.Contains("Barrel", StringComparison.OrdinalIgnoreCase))
                continue;
            double binCapacity = 0, binMass = 0;
            foreach (var component in block.Entity.Components)
            {
                if (component is not InventoryComponent inventory)
                    continue;
                var (capacity, filled) = inventory.Mass;
                if (capacity <= 0)
                    continue;
                binCapacity += (double)capacity;
                binMass += (double)filled;
                foreach (var stack in inventory.Items)
                {
                    double kg = (double)stack.Amount * (double)stack.Definition.MassPerUnit;
                    if (kg <= 0) continue;
                    cargo[stack.Definition] = cargo.GetValueOrDefault(stack.Definition) + kg;
                    if ((stack.Definition.Type & ItemTypes.Ore) != 0) ore += kg;
                    else if ((stack.Definition.Type & ItemTypes.Material) != 0) ingots += kg;
                    else if ((stack.Definition.Type & ItemTypes.Component) != 0) parts += kg;
                }
                storageCapacity += (double)capacity;
                storedMass += (double)filled;
            }
            if (binCapacity > 0)
            {
                containers++;
                if (binMass >= binCapacity * .9) nearlyFull++;
                bins.Add(((block as FunctionalBlockComponent)?.DisplayName.EvaluateText() ?? definition, binMass, binCapacity));
            }
        }

        var battery = ResourceTelemetry.Capture(grid);
        double? charge = battery.BatteryCapacityMWh is > 0 ? battery.BatteryStoredMWh / battery.BatteryCapacityMWh : null;
        double? storedFraction = storageCapacity > 0 ? storedMass / storageCapacity : null;
        var summary = new InstrumentPanel("BASE MANAGEMENT", $"{consumed:N1} kW", "CURRENT POWER USE",
            [new("Generation / available", $"{generated:N1} / {available:N1} kW", available > 0 ? generated / available : 0),
             new("Battery charge", charge?.ToString("P0") ?? "—", charge ?? 0),
             new($"Storage · {containers} containers", storedFraction?.ToString("P0") ?? "—", storedFraction ?? 0)]);
        var power = new InstrumentPanel("BASE POWER", $"{consumed:N1} kW", "Current electrical load",
            [new("Output / available", $"{generated:N1} / {available:N1} kW"),
             new("Output headroom", $"{Math.Max(0, available - generated):N1} kW"),
             new("Battery reserve", charge?.ToString("P0") ?? "—", charge),
             new("Battery energy", battery.BatteryCapacityMWh is { } batteryCapacity
                 ? $"{battery.BatteryStoredMWh:N2} / {batteryCapacity:N2} MWh" : "—"),
             new("Charging / discharging", $"{battery.BatteryChargeMW:N2} / {battery.BatteryDischargeMW:N2} MW")]);
        var storage = new InstrumentPanel("BASE STORAGE", storedFraction?.ToString("P0") ?? "—",
            $"{storedMass / 1000:N2} / {storageCapacity / 1000:N2} t · {containers} containers · {nearlyFull} above 90%",
            bins.OrderByDescending(bin => bin.Filled / bin.Capacity).Take(5)
                .Select(bin => new InstrumentRow(bin.Name, $"{bin.Filled / 1000:N2} / {bin.Capacity / 1000:N2} t", bin.Filled / bin.Capacity))
                .ToArray(), storedFraction, Tone: nearlyFull > 0 ? "caution" : "normal");
        var supplies = new InstrumentPanel("BASE SUPPLIES", "", "Stock by mass · storage containers",
            [new("Ore", $"{ore / 1000:N2} t"), new("Ingots", $"{ingots / 1000:N2} t"), new("Components", $"{parts / 1000:N2} t"),
             .. cargo.OrderByDescending(item => item.Value).Take(3)
                 .Select(item => new InstrumentRow(FactoryProduction.ItemLabel(item.Key), $"{item.Value / 1000:N2} t"))]);
        return new BaseReadings(summary, power, storage, supplies);
    }
}
