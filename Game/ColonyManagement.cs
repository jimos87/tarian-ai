using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Respawn;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Data;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class ColonyManagement
{
    private sealed record Command(string Key, string Action, string? Value, int Quantity, decimal? Limit);
    private sealed record Reading(string Key, ColonyView View);
    private sealed record Outage(Session Session, HashSet<Entity> Grids);
    private sealed record Module(string Kind, FunctionalBlockComponent Block, FunctionalBlockComponent Panel)
    {
        public bool IsOperational => Operational(Block) && Operational(Panel);
    }

    private const string ColonyTag = "[Colony]";
    private const int ColonyScanMetres = 500;
    private const int DefaultGridBlockLimit = 4096;
    private const int TaggedGridBlockLimit = 8192;
    internal const string MarketProductionTag = "[Market Production]";
    internal const string FactoryFeedTag = "[Factory Feed]";

    private static bool HasGridTag(string? name, string tag) =>
        name?.Contains(tag, StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsPanel(FunctionalBlockComponent block) =>
        DefinitionContains(block, "ControlPanel") || DefinitionContains(block, "ButtonPanel");

    private static bool IsProductionMachine(FunctionalBlockComponent block) =>
        block.Entity.TryGet<ItemConverterComponent>() is not null ||
        block.Entity.TryGet<AutoItemConverterComponent>() is not null;

    private static bool IsPowerGenerator(FunctionalBlockComponent block) =>
        block.Entity.TryGet<SolarGeneratorComponent>() is not null ||
        block.Entity.TryGet<WindTurbineComponent>() is not null || NuclearConverter(block) is not null;

    private static ItemToResourceConverterComponent? NuclearConverter(FunctionalBlockComponent block) =>
        DefinitionContains(block, "Reactor") ? block.Entity.TryGet<ItemToResourceConverterComponent>() : null;

    private static bool PowerGeneratorReady(FunctionalBlockComponent block)
    {
        if (!Operational(block)) return false;
        if (NuclearConverter(block) is not { } reactor) return true;
        if (ResourceTelemetry.GeneratedElectricityKw(block) > 0) return true;
        foreach (var component in block.Entity.Components)
            if (component is InventoryComponent fuel && fuel.CountItem(reactor.Definition.ItemConsumed) > 0)
                return true;
        return false;
    }

    private static bool DefinitionContains(FunctionalBlockComponent block, string name) =>
        block.Definition.DebugNameShort.Replace(" ", "").Contains(name, StringComparison.OrdinalIgnoreCase);
    private static Feature _feature = null!;
    private static Command? _command;
    private static Reading? _reading;
    private static Outage? _outage;
    private static Session? _session;
    private static string? _key, _path;
    private static ColonyLedger _ledger = new();
    private static Module[] _modules = [];
    private static InventoryComponent[] _stock = [];
    private static InventoryComponent[] _factoryFeed = [];
    private static FunctionalBlockComponent[] _marketMachines = [];
    private sealed record ProductionBoost(Session Session, HashSet<DEntity> Machines, int Percent);
    private static ProductionBoost? _productionBoost;

    internal static (HashSet<DEntity>? Machines, int Percent) ColonyProductionMachines(Session server) =>
        Volatile.Read(ref _productionBoost) is { } boost && ReferenceEquals(boost.Session, server) ? (boost.Machines, boost.Percent) : default;
    private static (int Grid, FunctionalBlockComponent Block)[] _powerGenerators = [];
    private static FunctionalBlockComponent? _hall, _market;
    private static double _last, _nextScan, _nextSave, _nextMarketProduction;
    private static double _nextBackupRead, _backupMWh;
    private static string _notice = "", _hallDiagnostic = "";
    private static ItemDefinition[]? _wares;
    private static ColonyListing[] _listings = [];
    private static double _nextListings;

    internal static void Declare() => _feature = Feature.Define("Tarian Colony Economy", _ => { });
    internal static ColonyView? Read(string? key) =>
        Volatile.Read(ref _reading) is { } current && current.Key == key ? current.View : null;
    internal static bool BerthPowerLost(Session server, Entity grid) =>
        Volatile.Read(ref _outage) is { } outage && ReferenceEquals(outage.Session, server) && outage.Grids.Contains(grid);

    internal static string? ShipSaleBlocker(Session server, string key, CubeGridComponent station, int grid, int credits)
    {
        if (!ReferenceEquals(_session, server) || _key != key || _hall is null || !Operational(_hall) ||
            _market is null || !Operational(_market) || !_ledger.WholesaleReserveFunded ||
            Read(key) is not { Residents: > 0, Customers: > 0 })
            return "A working colony market with a funded trade reserve is required.";
        if (!Near(station.Entity, _hall, 250))
            return "Dock at a valuation berth within 250 m of the Town Hall.";
        if (BerthPowerLost(server, station.Entity) || IffService.Read(key)?.Defcon?.Level is <= 2)
            return "Ship purchases are suspended during a blackout or DEFCON 1 or 2.";
        if (grid < 0) return "The ship has no registered grid ID.";
        if (_ledger.PendingShipPurchase is not null) return "A ship sale is already settling.";
        if (_ledger.PurchasedShipGrids?.Contains(grid) == true) return "The colony already purchased this grid.";
        if (credits < 1) return "No priced hull components were found.";
        return credits > _ledger.Market ? $"Colony reserve cannot cover this offer. Available: {_ledger.Market:N0} CR." : null;
    }

    internal static PendingShipPurchase? PendingShipSale(Session server, string key) =>
        ReferenceEquals(_session, server) && _key == key ? _ledger.PendingShipPurchase : null;

    internal static bool ReserveShipSale(PendingShipPurchase sale) =>
        SaveExternalLedger(ColonyEconomy.ReserveShipPurchase(_ledger, sale));

    internal static bool SettleShipSale(Session server, IdentityId seller, bool removed)
    {
        if (_ledger.PendingShipPurchase is not { } sale || sale.Player != (long)seller) return false;
        if (!removed) return SaveExternalLedger(ColonyEconomy.ResolveShipPurchase(_ledger, false));
        if (PhysicalShipyard.Wallet(server, seller) is not { } wallet) return false;
        var payment = (FixedPoint)sale.Credits;
        wallet.ModifyCredits(payment);
        if (SaveExternalLedger(ColonyEconomy.ResolveShipPurchase(_ledger, true))) return true;
        wallet.ModifyCredits(-payment);
        return false;
    }

    internal static YardLoan? ReadYardLoan(Session server, string key) =>
        ReferenceEquals(_session, server) && _key == key ? _ledger.YardLoan : null;

    internal static bool OpenYardLoan(Session server, string key, YardLoan loan) =>
        ReferenceEquals(_session, server) && _key == key && _ledger.YardLoan is null && loan.Player != 0 &&
        SaveExternalLedger(_ledger with { YardLoan = loan });

    internal static bool MarkYardLoanStarted(Guid id) =>
        _ledger.YardLoan is { } loan && loan.Id == id &&
        (loan.WorkStarted || SaveExternalLedger(_ledger with { YardLoan = loan with { WorkStarted = true } }));

    internal static bool CancelUnusedYardLoan(Guid id) =>
        _ledger.YardLoan is { WorkStarted: false } loan && loan.Id == id &&
        SaveExternalLedger(_ledger with { YardLoan = null });

    internal static string RepayYardLoan(Session server, IdentityId player)
    {
        if (_ledger.YardLoan is not { } loan || loan.Player != (long)player)
            return "No shipyard loan to repay.";
        if (!loan.WorkStarted) return "Repayment is available once welding starts.";
        if (PhysicalShipyard.Wallet(server, player) is not { } wallet)
            return "Game wallet unavailable.";
        long credits = (long)Math.Clamp(Math.Floor((decimal)(double)wallet.Credits), 0, loan.Balance);
        if (credits == 0) return "No game credits available for repayment.";
        var payment = (FixedPoint)(double)credits;
        long balance = loan.Balance - credits;
        wallet.ModifyCredits(-payment);
        if (!SaveExternalLedger(_ledger with { YardLoan = balance > 0 ? loan with { Balance = balance } : null }))
        {
            wallet.ModifyCredits(payment);
            return "Repayment could not be saved. Credits were returned.";
        }
        return balance > 0 ? $"Paid {credits:N0} CR to {YardLoan.Lender} · {balance:N0} CR remaining."
            : $"Paid {credits:N0} CR to {YardLoan.Lender} · loan settled.";
    }

    private static bool SaveExternalLedger(ColonyLedger next)
    {
        var previous = _ledger;
        if (ReferenceEquals(previous, next)) return false;
        _ledger = next;
        try
        {
            Save();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _ledger = previous;
            Log.Write($"Colony ledger save failed · {error.Message}");
            return false;
        }
    }

    private static bool ContractAction(string action) => action is "ColonyContractAccept" or "ColonyContractCancel";
    private static bool BusinessAction(string action) => action is "ColonyBuyProperty" or "ColonySellProperty"
        or "ColonyToggleProperty" or "ColonyRentProperty" or "ColonyEndLease" or "ColonyBuyShares"
        or "ColonySellShares" or "ColonyTransfer" or "ColonyWalletCollect";

    internal static string Submit(string key, string action, string? value = null, int quantity = 0, decimal? limit = null)
    {
        if (action is not ("ColonyWages" or "ColonyJob" or "ColonyBuy" or "ColonySell" or "ColonyBuyCargo" or "ColonySellCargo" or "ColonyScan" or "ColonyClaim") && !ContractAction(action) && !BusinessAction(action))
            return "Unknown colony action.";
        var command = new Command(key, action, value, quantity, limit);
        return Interlocked.CompareExchange(ref _command, command, null) is null
            ? "Colony request submitted." : "Another colony request is pending.";
    }

    internal static void Tick(Session server, string key, double now) => _feature.Run(() =>
    {
        if (server != _session || key != _key)
        {
            _session = server;
            _key = key;
            string slot = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarian AI", "Colony", slot + ".json");
            _ledger = File.Exists(_path) ? JsonSerializer.Deserialize<ColonyLedger>(File.ReadAllBytes(_path)) ?? new() : new(Living: new LivingColony(0, 70));
            _modules = []; _stock = []; _hall = _market = null; _last = now; _nextScan = _nextSave = now;
            _factoryFeed = []; _marketMachines = []; _nextMarketProduction = now;
            _powerGenerators = [];
            _nextBackupRead = now; _backupMWh = 0;
            Volatile.Write(ref _outage, null);
            _notice = ""; _hallDiagnostic = ""; _wares = null; _listings = []; _nextListings = now;
        }
        var action = Interlocked.Exchange(ref _command, null);
        if (action?.Key != key) action = null;
        var player = RewardEligibility.Capture(server, key).Player;
        bool refresh = action?.Action == "ColonyScan" || now >= _nextScan;

        var character = (refresh || action is not null) && (long)player != 0
            ? server.GetEntitiesOfType<CharacterComponent>().FirstOrDefault(entity => entity.TryGet<OwnershipComponent>()?.Owner == player) : null;

        if (action?.Action == "ColonyClaim")
        {
            _notice = ClaimNearbySite();
            action = null;
            refresh = true;
        }
        if (refresh)
        {
            _nextScan = now + 20;
            Discover(action?.Action == "ColonyScan");
        }

        var facilities = _ledger.Facilities ?? [];
        bool coreReady = LivingColonyEconomy.HasCoreInfrastructure(facilities);
        int Count(string kind) => _modules.Count(module => module.Kind == kind && module.IsOperational &&
            (kind != "Shop" || coreReady || module.Block.Entity.FirstOrDefault<InventoryComponent>() is { } shelves &&
             HasShopStock(shelves)));
        var workingGenerators = _powerGenerators.Where(entry => PowerGeneratorReady(entry.Block)).ToArray();
        int generators = workingGenerators.Length;
        int powerStations = workingGenerators.Select(entry => entry.Grid).Distinct().Count();
        var capacity = ColonyEconomy.Measure(Count("Housing"), Count("Farm"), Count("Shop"), powerStations,
            0, 0, 0, 0);
        var services = LivingColonyEconomy.Services(capacity, facilities);
        var living = _ledger.Living ?? new LivingColony(capacity.Residents, 70);
        if (living.Incident is { DamagedGeneratorGrid: int repairedGrid } &&
            facilities.Any(facility => facility.Grid == repairedGrid && facility.Kind == "Energy" &&
                facility.Operational && facility.Condition >= 95))
        {
            living = living with { Incident = null };
            _ledger = _ledger with { Living = living };
            _notice = "Generator repaired. Normal service restored.";
            Save();
            Log.Write($"Colony generator repaired · grid {repairedGrid}");
        }
        int defcon = IffService.Read(key)?.Defcon?.Level ?? 5;
        bool commissioned = _hall is not null && Operational(_hall);
        if (commissioned && !_ledger.Opened) Post((ColonyEconomy.Open(_ledger, living), "Settlement opened. Engineering requests are available."));
        capacity = capacity with { Residents = commissioned ? living.Population : 0 };
        bool activeBulkMarket = commissioned && _market is { } marketBlock && Operational(marketBlock) &&
            _stock.Length > 0 && capacity.Customers > 0 && capacity.Residents > 0;
        bool blackout = PowerIsOut();
        bool operating = commissioned && coreReady && generators > 0 && !blackout;
        if (operating && !living.Established)
        {
            living = living with { Established = true };
            Post((_ledger with { Living = living }, "Colony established. Regional trade and autonomous services are online."));
        }
        decimal? freeStockKg = null;
        if (activeBulkMarket && !blackout && !_ledger.WholesaleReserveFunded)
            Post((ColonyEconomy.FundBulkMarket(_ledger, living.Periods), "Regional trade reserve opened."));
        if (commissioned && !blackout && defcon >= 3 && _stock.Length > 0 && now >= _nextMarketProduction)
        {
            _nextMarketProduction = now + 3;
            var feed = _factoryFeed.Except(_stock).ToArray();
            foreach (var block in _marketMachines)
                if (Operational(block) && Tagged(block, MarketProductionTag) &&
                    block.Entity.TryGet<ItemConverterComponent>() is { } machine)
                    FactoryProduction.SupplyColonyMarket(machine, _stock, feed);
        }
        double elapsed = now - _last;
        _last = now;
        if (commissioned && elapsed is > 0 and <= 4)
            _ledger = ColonyEconomy.AccrueEngineeringIncome(_ledger, elapsed);


        if (commissioned && _ledger.Seconds >= ColonyEconomy.Period)
        {
            int sales = blackout ? 0 : (int)Math.Ceiling(Math.Min(capacity.Customers, capacity.Residents) / 5d);
            int residentPurchases = 0;
            foreach (var shop in _modules.Where(module => module.Kind == "Shop" && module.IsOperational))
            {
                if (sales <= 0) break;
                if (shop.Block.Entity.FirstOrDefault<InventoryComponent>() is not { } shelves) continue;
                var goods = shelves.Items.ToArray().Where(item => IsShopGood(item.Definition)).Select(item => item.Definition).Distinct().ToArray();
                foreach (var item in goods)
                {
                    if (sales <= 0) break;
                    var sold = shelves.RemoveItemByDef(item, (FixedPoint)sales).Amount;
                    int purchased = (int)Math.Ceiling((double)sold);
                    sales -= purchased;
                    residentPurchases += purchased;
                }
            }

            int regionalOrders = LivingColonyEconomy.RegionalOrders(operating, capacity, defcon);
            int serviceOutput = operating ? LivingColonyEconomy.ServiceOutput(capacity, facilities) : 0;
            int tradeOutput = regionalOrders * LivingColonyEconomy.CreditsPerRegionalOrder;
            int baseRevenue = blackout ? 0 : ColonyEconomy.RevenueUnits(capacity, 0);
            int gdp = baseRevenue / ColonyEconomy.RevenueUnitsPerCredit + tradeOutput + serviceOutput +
                (int)Math.Clamp(_ledger.PeriodMarketSales, 0m, 20_000m);
            int priorBonus = LivingColonyEconomy.ProductionBonus(living);
            living = LivingColonyEconomy.Advance(living, capacity, services, defcon, residentPurchases,
                _ledger.PeriodMarketSales, blackout, regionalOrders);
            living = LivingColonyEconomy.RecordOutput(living, operating, gdp);
            capacity = capacity with { Residents = living.Population };
            int marketCustomers = activeBulkMarket && !blackout && defcon >= 3 ? Math.Min(capacity.Customers, capacity.Residents) : 0;
            var closed = ColonyEconomy.ClosePeriod(_ledger, baseRevenue, 0, marketCustomers, tradeOutput, serviceOutput);
            if (operating)
                Log.Write($"Colony economy · {regionalOrders} regional orders · {gdp:N0} CR period GDP · {living.LifetimeGdp:N0} CR total GDP");

            long period = living.Periods + 1;
            if (living.Incident is { } ending && period > ending.ThroughPeriod)
            {
                living = living with { Incident = null };
                _notice = ending.DamagedGeneratorGrid.HasValue
                    ? "Emergency power period ended. The damaged generator still needs repair."
                    : "Colony incident resolved. Normal service restored.";
                Log.Write($"Colony incident resolved · {ending.Kind}");
            }
            if (living.Incident is null && period >= living.NextIncidentPeriod && living.Population >= 2)
            {
                var incident = OperationalIncidents.RollColony(Random.Shared.Next(100), period,
                    capacity.Food > 0, generators > 0, (activeBulkMarket || operating) && defcon >= 3);
                if (incident?.Kind == ColonyIncidentKind.PowerMaintenance)
                {
                    if (DamageGenerator() is int failedGrid)
                    {
                        incident = incident with { DamagedGeneratorGrid = failedGrid };
                        workingGenerators = _powerGenerators.Where(entry => PowerGeneratorReady(entry.Block)).ToArray();
                        generators = workingGenerators.Length;
                        closed = LivingColonyContracts.ReopenRepair(closed, $"{failedGrid}/Energy");
                        _ledger = LivingColonyContracts.ReopenRepair(_ledger, $"{failedGrid}/Energy");
                        _nextScan = now;
                    }
                    else incident = null;
                }
                if (incident is not null)
                {
                    living = living with { Incident = incident, NextIncidentPeriod = incident.ThroughPeriod + 4 };
                    _nextBackupRead = now;
                    _notice = incident.Summary;
                    Log.Write($"Colony incident · {incident.Summary} · through period {incident.ThroughPeriod}");
                }
            }
            _ledger = LivingColonyBusiness.Tick(LivingColonyEconomy.PostPeriod(_ledger, closed, living), defcon);
            Save();
            if (LivingColonyEconomy.ProductionBonus(living) > priorBonus)
            {
                var rank = LivingColonyEconomy.Development(facilities, living);
                CompletionNotifications.Add(server, key, "Colony rank increased",
                    $"{rank.Name} · +{LivingColonyEconomy.ProductionBonus(living)}% production speed");
            }
            Log.Write($"Colony · {_ledger.LastReceipt} · {_ledger.Treasury} CR treasury · {_ledger.Market} CR market");
        }
        blackout = PowerIsOut();
        operating = commissioned && coreReady && generators > 0 && !blackout;
        Volatile.Write(ref _productionBoost, operating
            ? new ProductionBoost(server, _marketMachines.Where(Operational).Select(block => block.Entity.DEntity).ToHashSet(),
                LivingColonyEconomy.ProductionBonus(living))
            : null);
        if ((Volatile.Read(ref _outage) is not null) != blackout)
        {
            _nextListings = now;
            _notice = blackout ? "Blackout · food production, factory supply, trade and powered berths suspended."
                : "Colony power restored. Services are resuming.";
            Log.Write($"Colony · {_notice}");
        }
        Volatile.Write(ref _outage, blackout ? new Outage(server, PowerGrids().Select(grid => grid.Entity).ToHashSet()) : null);

        bool measuringPower = commissioned && _ledger.Contracts?.Active is { Kind: "Energy", Target: null } powerContract &&
            powerContract.Player == (long)player;
        Dictionary<int, (double AvailableKw, double RatedKw)>? stationPower = null;
        if (measuringPower)
        {
            stationPower = workingGenerators.GroupBy(entry => entry.Grid).ToDictionary(station => station.Key,
                station =>
                {
                    double available = 0, rated = 0;
                    foreach (var (_, block) in station)
                    {
                        var output = ResourceTelemetry.ElectricityOutput(block);
                        available += output.AvailableKw;
                        rated += output.RatedKw;
                    }
                    return (available, rated);
                });
            _ledger = LivingColonyContracts.RecordGeneration(_ledger, (long)player, elapsed,
                stationPower.Select(station => (station.Key, station.Value.AvailableKw)));
        }
        if (commissioned && (refresh || measuringPower) && (long)player != 0)
        {
            var activeId = _ledger.Contracts?.Active?.Id;
            Post(LivingColonyContracts.Verify(_ledger, (long)player));
            if (activeId is not null && _ledger.Contracts?.History?.LastOrDefault() is { } completed &&
                completed.Id == activeId && _ledger.Contracts.Active is null)
                CompletionNotifications.Add(server, key, "Colony mission completed",
                    $"{completed.Title} · {completed.Reward:N0} CR paid to your colony wallet");
        }

        if (action is not null)
        {
            if (action.Action == "ColonyScan")
                _notice = _hallDiagnostic;
            else if (!commissioned)
                _notice = "Restore the Farm or commission a working [Town Hall] first.";
            else if ((long)player != 0 && ContractAction(action.Action))
                Post(LivingColonyContracts.Apply(_ledger, capacity, (long)player, action.Action, action.Value));
            else if ((long)player != 0 && BusinessAction(action.Action))
                Post(LivingColonyBusiness.Apply(_ledger, (long)player, action.Action, action.Value, action.Quantity));
            else if (action.Action == "ColonyJob")
                _notice = "Choose an engineering request on the contract board.";
            else if (_hall is null || !Near(character, _hall, 100))
                _notice = "Move within 100 m of the Town Hall to collect credits or trade.";
            else if (PhysicalShipyard.Wallet(server, player) is not { } wallet)
                _notice = "Player wallet unavailable.";
            else if (action.Action == "ColonyWages")
            {
                int amount = _ledger.Wages;
                if (amount == 0) _notice = "No credits pending.";
                else
                {
                    _ledger = _ledger with { Wages = 0 };
                    Save();
                    wallet.ModifyCredits((FixedPoint)amount);
                    _notice = $"Collected {amount:N0} CR in wages.";
                    Log.Write($"Colony · {_notice}");
                }
            }
            else
            {
                bool sell = action.Action is "ColonySell" or "ColonySellCargo";
                bool bulk = action.Action is "ColonyBuyCargo" or "ColonySellCargo";
                if (defcon <= 2)
                    _notice = "Civilian trade suspended during DEFCON 1 or 2.";
                else if (blackout)
                    _notice = "Market closed during the colony blackout.";
                else if (_market is null || !Operational(_market) || !Near(character, _market, 100) || capacity.Customers == 0 || capacity.Residents == 0)
                    _notice = "Trade requires a nearby [Market], a serviced shop, and residents.";
                else if (!Guid.TryParse(action.Value, out var itemId) || _wares?.FirstOrDefault(item => item.Guid == itemId) is not { } item ||
                    action.Quantity is < 1 or > ColonyTrade.QuantityLimit)
                    _notice = $"Select a listed item and a quantity from 1–{ColonyTrade.QuantityLimit:N0}.";
                else if (Price(item) is not { } price || _stock.Length == 0)
                    _notice = "Trade requires a priced commodity and [Trade Stock] cargo storage.";
                else if (action.Limit is decimal limit && (sell ? price.Buyback < limit : price.Retail > limit))
                    _notice = $"Price limit missed. Current price is {(sell ? price.Buyback : price.Retail):0.####} CR/unit.";
                else if ((bulk ? BulkCargo(_market, player) :
                    character?.FirstOrDefault<InventoryComponent>() is { } backpack ? [backpack] : Array.Empty<InventoryComponent>()) is not { Length: > 0 } cargo)
                    _notice = bulk ? "Lock one owned ship with [Trade Cargo] storage to a [Market Berth] on the market grid."
                        : "Player backpack unavailable.";
                else
                {

                    int units = sell
                        ? Math.Min(action.Quantity, Demand(item, price))
                        : Math.Min(action.Quantity, Math.Min(Stock(item),
                            (int)Math.Min(ColonyTrade.QuantityLimit, Math.Max(0, (decimal)(double)wallet.Credits / price.Retail))));
                    var moved = sell ? Move(cargo, _stock, item, units) : Move(_stock, cargo, item, units);
                    freeStockKg = null;
                    if (moved <= 0) _notice = "No trade completed. Check available stock, cargo space, and the credit budget.";
                    else
                    {
                        var payment = (FixedPoint)(double)((decimal)(double)moved * (sell ? price.Buyback : price.Retail));
                        decimal market = Math.Clamp(MarketFunds() + (sell ? -1 : 1) * (decimal)(double)payment, 0,
                            ColonyEconomy.AvailableMarketCap(_ledger));
                        _ledger = _ledger with { Market = (int)market, MarketRemainder = market - (int)market,
                            PeriodMarketSales = sell ? _ledger.PeriodMarketSales :
                                Math.Min(20_000m, _ledger.PeriodMarketSales + (decimal)(double)payment) };
                        wallet.ModifyCredits(sell ? payment : -payment);
                        Save();
                        _notice = $"{(sell ? "Sold" : "Bought")} {moved} × {FactoryProduction.ItemLabel(item)} · {payment} CR." +
                            (moved < (FixedPoint)action.Quantity ? $" Partial fill of {action.Quantity:N0} requested units." : "");
                        Log.Write($"Colony trade · {_notice}");
                    }
                }
            }
        }
        if (now >= _nextSave && commissioned)
        {
            _nextSave = now + 30;
            Save();
        }

        if (refresh || action is not null || now >= _nextListings)
        {
            _nextListings = now + 4;
            _listings = (_wares ?? []).Select(item =>
                {
                    var price = Price(item)!.Value;
                    return new ColonyListing(item.Guid, FactoryProduction.ItemLabel(item), true, Stock(item),
                        Demand(item, price), 0, price.OreCreditsPerTonne, price.Retail, price.Buyback,
                        CommodityPricing.KeenValue(item.Guid, 1));
                }).OrderBy(item => item.Name).ToArray();
        }
        Volatile.Write(ref _reading, new Reading(key, new ColonyView(
            HallName() ?? "No Town Hall found",
            blackout ? "BLACKOUT" : operating ? "Fully operational" : commissioned ? "Commissioned" : _hallDiagnostic,
            capacity.Residents, capacity.Housing, blackout ? 0 : capacity.Food, blackout ? 0 : capacity.Customers,
            blackout ? 0 : capacity.Powered, capacity.Modules,
            _ledger.Treasury, _ledger.Market, _ledger.Wages, "",
            commissioned ? (int)Math.Ceiling(ColonyEconomy.Period - _ledger.Seconds) : ColonyEconomy.Period,
            _notice, _ledger.LastReceipt, [], _listings,
            new ColonySimulationView(living.Happiness, defcon, services.Water, services.Oxygen, services.Employment,
                services.Condition, LivingColonyEconomy.Development(facilities, living), facilities, _ledger.Journal ?? [], living.Commerce,
                blackout ? "Blackout · food, factory, trade and powered berths offline" : living.Incident?.Summary,
                living.Established, living.LastPeriodGdp, living.LifetimeGdp, operating ? LivingColonyEconomy.ProductionBonus(living) : 0),
            commissioned && (long)player != 0 ? LivingColonyBusiness.View(_ledger, (long)player) : null,
            commissioned && (long)player != 0 ? LivingColonyContracts.View(_ledger, capacity, (long)player, stationPower) : null)));

        bool PowerIsOut()
        {
            if (!commissioned || living.Incident is not { Kind: ColonyIncidentKind.PowerMaintenance } failure)
                return false;
            if (now >= _nextBackupRead)
            {
                _nextBackupRead = now + 5;
                _backupMWh = PowerGrids().Sum(grid => ResourceTelemetry.Capture(grid).BatteryStoredMWh ?? 0);
            }
            int loads = capacity.Modules + _marketMachines.Length +
                facilities.Count(facility => facility.Operational && facility.Kind is "Market" or "Market Berth" or "Defense");
            double duration = (living.Periods - (failure.ThroughPeriod - 2)) * ColonyEconomy.Period + _ledger.Seconds;
            return OperationalIncidents.IsBlackout(generators, loads, _backupMWh, duration, failure.DamagedGeneratorGrid.HasValue);
        }

        int? DamageGenerator()
        {
            var targets = workingGenerators.Where(entry => entry.Block.Grid is { } grid && Owns(entry.Block, grid, player) &&
                facilities.Any(facility => facility.Grid == entry.Grid && facility.Kind == "Energy" &&
                    facility.Owner == (long)player && facility.Condition >= 95) &&
                entry.Block.Definition.DestructionThreshold < .85f).ToArray();
            if (targets.Length == 0) return null;
            var (gridId, block) = targets[Random.Shared.Next(targets.Length)];
            float targetHealth = Math.Max(.80f, block.Definition.DestructionThreshold + .025f);
            float damage = (block.HealthIntegrity - targetHealth) * block.Definition.MaxHealth;
            if (damage <= 0) return null;
            block.DealDamage(new BlockDamageInfo(damage));
            if (block.HealthIntegrity >= .90f) return null;
            Log.Write($"Colony generator damaged · grid {gridId} · {block.DisplayName.EvaluateText()} · health {block.HealthIntegrity:P0}");
            return gridId;
        }

        IEnumerable<CubeGridComponent> PowerGrids() =>
            _modules.Select(module => module.Block.Grid)
                .Concat(_marketMachines.Select(block => block.Grid))
                .Concat(_stock.Select(inventory => inventory.Entity.TryGet<CubeBlockComponent>()?.Grid))
                .Append(_hall?.Grid).Append(_market?.Grid).OfType<CubeGridComponent>().Distinct();

        void Post((ColonyLedger Ledger, string Notice) result)
        {
            if (!ReferenceEquals(result.Ledger, _ledger))
            {
                var previous = _ledger;
                _ledger = result.Ledger;
                try { Save(); }
                catch { _ledger = previous; throw; }
            }
            if (!string.IsNullOrEmpty(result.Notice)) _notice = result.Notice;
        }

        string ClaimNearbySite()
        {
            if (character is null)
                return "Approach the tagged site on foot.";
            var origin = character.Data.GetWorldTransform().Position;
            var claimed = _ledger.ClaimedSites ?? [];
            CubeGridComponent? nearest = null;
            double bestDistance = 100 * 100;
            foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
            {
                if (entity.TryGet<CubeGridComponent>() is not { } grid ||
                    entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static ||
                    !IsUnowned(grid) || claimed.Contains(GridHelper.GetGridId(entity.Data))) continue;
                var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
                if (blocks.Length > InspectionLimit(grid, designatedStarter: false)) continue;
                foreach (var block in blocks)
                {
                    if (block is not FunctionalBlockComponent functional ||
                        (!TownHallGrid(grid) && !(HasGridTag(grid.DisplayName.EvaluateText(), ColonyTag) && IsPanel(functional)) && !Tagged(functional, "[Town Hall]") && !Tagged(functional, "[Housing]") &&
                         !Tagged(functional, "[Farm]") && !Tagged(functional, "[Energy]") &&
                         !Tagged(functional, "[Market]") && !Tagged(functional, "[Shop]"))) continue;
                    double distance = (functional.Entity.Data.GetWorldTransform().Position - origin).LengthSquared();
                    if (distance > bestDistance) continue;
                    bestDistance = distance;
                    nearest = grid;
                }
            }
            if (nearest is null) return "No unowned, tagged static site within 100 m.";
            int id = GridHelper.GetGridId(nearest.Entity.Data);
            _ledger = _ledger with { ClaimedSites = [.. claimed, id] };
            Save();
            string result = $"Site registered to Tarian · {nearest.DisplayName.EvaluateText()}";
            Log.Write($"Colony claim · grid {id} · {result}");
            return result;
        }

        void Discover(bool report)
        {
            if ((long)player == 0) return;
            var grids = server.GetEntitiesOfType<CubeGridComponent>()
                .Select(entity => entity.TryGet<CubeGridComponent>()).OfType<CubeGridComponent>().ToArray();
            var candidates = new List<(FunctionalBlockComponent Block, string Reason)>();
            var handover = StarterSettlement.ReadySite(key);
            int? starterId = _ledger.StarterSite ?? handover?.Core;
            int? productionId = _ledger.StarterProductionSite ?? handover?.Production ?? starterId;
            FunctionalBlockComponent? starterAnchor = null, productionAnchor = null;
            foreach (var grid in grids)
            {
                var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
                int gridId = GridHelper.GetGridId(grid.Entity.Data);
                if (blocks.Length > InspectionLimit(grid, gridId == starterId || gridId == productionId)) continue;
                bool isStatic = grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;
                bool gridTagged = TownHallGrid(grid);
                bool starterGrid = isStatic && starterId == gridId;
                bool productionGrid = isStatic && productionId == gridId;
                bool unownedStarterGrid = (starterGrid || productionGrid) && IsUnowned(grid);
                bool gridCandidateFound = false;
                foreach (var block in blocks)
                {
                    if (block is not FunctionalBlockComponent f) continue;
                    if ((starterGrid || productionGrid) && Operational(f) && (unownedStarterGrid || Owns(f, grid, player)))
                    {
                        if (starterGrid && starterAnchor is null && (IsPanel(f) || DefinitionContains(f, "ContractTerminal")))
                            starterAnchor = f;
                        if (productionGrid && productionAnchor is null && IsProductionMachine(f))
                            productionAnchor = f;
                    }
                    bool blockTagged = Tagged(f, "[Town Hall]");
                    if (!blockTagged && (!gridTagged || gridCandidateFound)) continue;
                    string reason = !Owns(f, grid, player) ? "ownership does not match your character" :
                        !isStatic ? "grid is mobile" : !Operational(f) ? "block is unfinished, disabled, or damaged" : "";
                    if (blockTagged || reason.Length == 0 || !candidates.Any(candidate => candidate.Block.Grid == grid))
                        candidates.Add((f, reason));
                    gridCandidateFound |= reason.Length == 0;
                }
            }
            _hall = candidates.Where(candidate => candidate.Reason.Length == 0)
                .OrderBy(candidate => GridHelper.GetGridId(candidate.Block.Grid!.Entity.Data))
                .Select(candidate => candidate.Block).FirstOrDefault();
            starterAnchor ??= productionAnchor;
            if (starterAnchor is not null && (_ledger.StarterSite is not null || productionAnchor is not null))
            {
                _hall = starterAnchor;
                if (_ledger.StarterSite is null)
                {
                    Post((_ledger with { StarterSite = starterId, StarterProductionSite = productionId }, "Farm restoration verified. Settlement handed over."));
                    Log.Write($"Starter settlement handover · grid {starterId}");
                }
            }
            string diagnostic = _hall is not null ? $"Settlement anchor registered · {HallName()}"
                : candidates.Count == 0 ? StarterSettlement.Read(key) ?? "Tag a working [Town Hall] to open a settlement"
                : "Town Hall rejected · " + string.Join(" · ", candidates.Select(candidate => candidate.Reason).Distinct());
            if (diagnostic != _hallDiagnostic)
            {
                _hallDiagnostic = diagnostic;
                Log.Write($"Colony discovery · {diagnostic}");
            }
            _market = null;
            _stock = [];
            _factoryFeed = [];
            _marketMachines = [];
            _powerGenerators = [];
            _modules = [];
            if (_hall is null)
            {
                _ledger = _ledger with { Facilities = [] };
                if (report) Log.Write("Colony module scan skipped · " + diagnostic);
                return;
            }

            var modules = new List<Module>();
            var registered = new List<ColonyFacility>();
            var bins = new HashSet<InventoryComponent>();
            var feedBins = new HashSet<InventoryComponent>();
            var marketMachines = new List<FunctionalBlockComponent>();
            var stationGenerators = new List<(int Grid, FunctionalBlockComponent Block)>();
            var center = _hall.Entity.Data.GetWorldTransform().Position;
            foreach (var grid in grids)
            {
                var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
                string name = grid.DisplayName.EvaluateText() ?? "";
                double distance = (grid.Entity.Data.GetWorldTransform().Position - center).Length();
                string? gridReason = distance > ColonyScanMetres ? $"outside the {ColonyScanMetres:N0} m radius ({distance:N0} m)" :
                    grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static ? "grid is mobile" : null;
                int scannedId = GridHelper.GetGridId(grid.Entity.Data);
                int inspectionLimit = InspectionLimit(grid, scannedId == starterId || scannedId == productionId);
                if (blocks.Length > inspectionLimit)
                {
                    if (report && distance <= ColonyScanMetres)
                        Log.Write($"Colony scan · {name} · {blocks.Length:N0} blocks exceeds the {inspectionLimit:N0}-block inspection limit");
                    continue;
                }
                if (gridReason is not null && !report) continue;

                bool starter = _ledger.StarterSite is not null && starterAnchor == _hall && (scannedId == starterId || scannedId == productionId);
                bool colonyGrid = starter || HasGridTag(name, ColonyTag);
                bool siteUnowned = starter && IsUnowned(grid);
                var equipment = new List<FunctionalBlockComponent>();
                var ownedEquipment = new List<FunctionalBlockComponent>();
                FunctionalBlockComponent? panel = grid == starterAnchor?.Grid ? starterAnchor : null;
                foreach (var candidate in blocks)
                {
                    if (candidate is not FunctionalBlockComponent block) continue;
                    bool owned = gridReason is null && (siteUnowned || Owns(block, grid, player));
                    bool operational = owned && Operational(block);
                    if (report && Tagged(block, MarketProductionTag) && (gridReason is not null || !colonyGrid || !owned || !operational))
                        Log.Write($"Colony production · {name} / {block.DisplayName.EvaluateText()} · rejected · " +
                            (gridReason ?? (!colonyGrid ? "grid needs [Colony]" :
                                !owned ? "ownership does not match your character" : "machine is unfinished, disabled, or damaged")));
                    if (colonyGrid && IsPanel(block))
                    {
                        string? reason = gridReason ?? (
                            !owned ? "requires ownership or a registered claim" :
                            !operational ? "panel is unfinished, disabled, or damaged" :
                            panel is not null ? "grid already has a registered panel" : null);
                        if (reason is null) panel = block;
                        else if (report) Log.Write($"Colony scan · {name} / {block.DisplayName.EvaluateText()} · rejected · {reason}");
                    }
                    if (owned && Tagged(block, "[Trade Stock]") &&
                        block.Entity.FirstOrDefault<InventoryComponent>() is { } stock)
                    {
                        bins.Add(stock);
                        if (colonyGrid && Tagged(block, "[Warehouse]") && DefinitionContains(block, "CargoContainer"))
                            RecordFacility("Warehouse", block, 1, 1, individual: true);
                    }
                    if (owned && colonyGrid && DefinitionContains(block, "Turret"))
                        RecordFacility("Defense", block, 1, 1, individual: true);
                    if (owned && colonyGrid && IsProductionMachine(block))
                    {
                        string role = DefinitionContains(block, "Refinery") || DefinitionContains(block, "Smelter") ? "Refinery" :
                            DefinitionContains(block, "Assembler") ? "Factory" : "Production";
                        if (role is "Refinery" or "Factory" && Tagged(block, MarketProductionTag) &&
                            block.Entity.TryGet<ItemConverterComponent>() is not null)
                        {
                            marketMachines.Add(block);
                            RecordFacility(role, block, 1, 3, individual: true);
                            if (report && operational)
                                Log.Write($"Colony production · {name} / {block.DisplayName.EvaluateText()} · registered as {role}");
                        }
                        else RecordFacility("Production", block, 1, 3);
                    }
                    if (owned && colonyGrid && Tagged(block, FactoryFeedTag) && !IsProductionMachine(block) &&
                        block.Entity.FirstOrDefault<InventoryComponent>() is { } feed)
                        feedBins.Add(feed);
                    if (owned) ownedEquipment.Add(block);
                    if (!operational) continue;
                    equipment.Add(block);
                    if (_market is null && Tagged(block, "[Market]") &&
                        !(colonyGrid && IsPanel(block)))
                        _market = block;
                }
                if (!starter && grid == _hall.Grid && equipment.Find(IsPanel) is { } hallPanel)
                    AddBlockTag(hallPanel, "[Colony Town Hall]");
                if (panel is null && starter)
                    panel = equipment.Find(IsProductionMachine);
                if (panel is null)
                {
                    if (report && colonyGrid) Log.Write($"Colony scan · {name} · {gridReason ?? "needs an owned, working control or button panel"}");
                    continue;
                }

                var housingBlocks = equipment.Where(block => block.Entity.TryGet<SeatComponent>() is not null ||
                    block.Entity.TryGet<RespawnPointComponent>() is not null || DefinitionContains(block, "Bed")).ToArray();
                var generators = ownedEquipment.Where(IsPowerGenerator).ToArray();
                if (scannedId >= 0)
                    stationGenerators.AddRange(generators.Select(generator => (scannedId, generator)));
                var cargo = equipment.Where(block => DefinitionContains(block, "CargoContainer") &&
                    block.Entity.FirstOrDefault<InventoryComponent>() is not null).ToArray();
                var growers = equipment.Where(block => DefinitionContains(block, "Greenhouse") ||
                    DefinitionContains(block, "Hydroponic")).ToArray();
                bool farmGrid = HasGridTag(name, "[Farm]");
                bool shopGrid = HasGridTag(name, "[Shop]");
                bool marketGrid = HasGridTag(name, "[Market]");
                var farm = growers.FirstOrDefault() ?? cargo.FirstOrDefault(block => farmGrid || Tagged(block, "[Farm]"));
                var shop = cargo.FirstOrDefault(block => Tagged(block, "[Shop]") ||
                    (shopGrid && Tagged(block, "[Trade Stock]")));
                var shopBlock = shop ?? (shopGrid && cargo.Length == 1 ? cargo[0] : null);

                Register("Housing", housingBlocks.FirstOrDefault(), "needs a working bed, seat, or respawn block");
                if (generators.OrderBy(block => block.HealthIntegrity * block.EffectiveBuildProgress)
                    .ThenByDescending(PowerGeneratorReady).FirstOrDefault() is { } generator)
                    RecordFacility("Energy", generator, 5, 1);
                Register("Energy", generators.FirstOrDefault(PowerGeneratorReady), "needs a working wind turbine, solar panel or fueled nuclear reactor");
                Register("Farm", farm, "needs growing equipment or [Farm] in the grid name with cargo storage");
                Register("Shop", shop, "needs [Shop] in the grid name and [Trade Stock] on cargo storage");
                if (_market is null && marketGrid) _market = panel;

                RegisterDamaged("Housing", block => block.Entity.TryGet<SeatComponent>() is not null ||
                    block.Entity.TryGet<RespawnPointComponent>() is not null || DefinitionContains(block, "Bed"), 5, 0);
                RegisterDamaged("Farm", block => DefinitionContains(block, "Greenhouse") ||
                    DefinitionContains(block, "Hydroponic") || ((farmGrid || Tagged(block, "[Farm]")) && IsCargo(block)), 15, 2);
                RegisterDamaged("Shop", block => IsCargo(block) &&
                    (Tagged(block, "[Shop]") || (shopGrid && Tagged(block, "[Trade Stock]"))), 10, 2);

                bool IsCargo(FunctionalBlockComponent block) => DefinitionContains(block, "CargoContainer") &&
                    block.Entity.FirstOrDefault<InventoryComponent>() is not null;

                void RegisterDamaged(string role, Predicate<FunctionalBlockComponent> predicate, int slots, int employees)
                {
                    if (ownedEquipment.Find(predicate) is { } damaged)
                        RecordFacility(role, damaged, slots, employees);
                }

                foreach (var block in housingBlocks) AddBlockTag(block, "[Colony Housing]");
                foreach (var block in generators) AddBlockTag(block, "[Colony Power]");
                if (generators.Length > 0 || HasGridTag(name, "[Energy]"))
                    foreach (var block in equipment)
                        foreach (var component in block.Entity.Components)
                            if (component is ResourceContainerComponent store && ResourceTelemetry.Matches(store, StorageExperiment.Battery))
                            {
                                AddBlockTag(block, "[Colony Battery]");
                                break;
                            }

                foreach (var block in growers) AddBlockTag(block, "[Colony Farm]");
                if (farm is not null) AddBlockTag(farm, "[Colony Farm]");
                if (shopBlock is not null) AddBlockTag(shopBlock, "[Colony Shop]");
                if (marketGrid)
                {
                    AddBlockTag(panel, "[Colony Market]");
                    foreach (var block in cargo.Where(block => Tagged(block, "[Trade Stock]")))
                        AddBlockTag(block, "[Colony Market Stock]");
                }

                void AddBlockTag(FunctionalBlockComponent block, string tag)
                {
                    if (starter) return;
                    string blockName = block.DisplayName.EvaluateText() ?? "";
                    if (HasGridTag(blockName, tag)) return;
                    block.DisplayName = $"{blockName} {tag}".TrimStart();
                    Log.Write($"Colony auto-tag · {name} / {blockName} · added {tag}");
                }

                void RecordFacility(string kind, FunctionalBlockComponent block, int slots, int employees, bool individual = false)
                {
                    int gridId = GridHelper.GetGridId(grid.Entity.Data);
                    if (gridId < 0) return;
                    string id = $"{gridId}/{kind}";
                    if (individual && block.Entity.Data.TryGet<RelativeTransform>(out var local))
                    {
                        var cell = Vector3I.Round(local.Position / 0.25f);
                        id += FormattableString.Invariant($"/{cell.X},{cell.Y},{cell.Z}");
                    }
                    if (registered.Any(facility => facility.Id == id)) return;
                    var point = block.Entity.Data.GetWorldTransform().Position;
                    var owner = block.Entity.TryGet<OwnershipComponent>()?.Owner ?? default;
                    if ((long)owner == 0) owner = ShipyardRegistry.Owner(grid);
                    if ((long)owner == 0 && !starter && _ledger.ClaimedSites?.Contains(gridId) == true && IsUnowned(grid)) owner = player;
                    int condition = (int)Math.Round(Math.Clamp(block.HealthIntegrity * block.EffectiveBuildProgress, 0, 1) * 100);
                    registered.Add(new(id, block.DisplayName.EvaluateText() ?? kind, kind, gridId, (long)owner,
                        point.X, point.Y, point.Z, kind == "Energy" ? PowerGeneratorReady(block) : Operational(block), condition, slots, employees));
                }

                void Register(string role, FunctionalBlockComponent? block, string missing)
                {
                    string? reason = block is null ? missing : null;
                    if (reason is null)
                    {
                        modules.Add(new(role, block!, panel));
                        RecordFacility(role, block!, role switch { "Housing" => 5, "Farm" => 15, "Energy" => 5, _ => 10 },
                            role switch { "Housing" => 0, "Energy" => 1, _ => 2 });
                    }
                    if (!report) return;
                    string result = reason is not null ? $"rejected · {reason}" :
                        role == "Shop" && !HasShopStock(block!.Entity.FirstOrDefault<InventoryComponent>()!)
                            ? "inactive · needs ingots or components in stock" : $"detected · {block!.DisplayName.EvaluateText()}";
                    Log.Write($"Colony module · {name} / {panel.DisplayName.EvaluateText()} · {role} · {result}");
                }
            }
            var marketConnectorIds = new List<string>();
            if (_market is { Grid: { } stationGrid } market &&
                stationGrid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static &&
                GridHelper.GetGridId(stationGrid.Entity.Data) is int marketGridId && marketGridId >= 0)
            {
                AddMarketFacility($"{marketGridId}/Market", "Market", market);
                foreach (var candidate in stationGrid.CubeBlockStorage.GetAllCubeBlocks())
                {
                    if (candidate is not FunctionalBlockComponent connector ||
                        connector.Entity.TryGet<ConnectorComponent>() is null) continue;
                    var point = connector.Entity.Data.GetWorldTransform().Position;
                    string id = FormattableString.Invariant($"{marketGridId}/MarketBerth/{point.X:F3}/{point.Y:F3}/{point.Z:F3}");
                    marketConnectorIds.Add(id);
                    if (Tagged(connector, "[Market Berth]"))
                        AddMarketFacility(id, "Market Berth", connector);
                }

                void AddMarketFacility(string id, string kind, FunctionalBlockComponent block)
                {
                    if (!Owns(block, stationGrid, player)) return;
                    var point = block.Entity.Data.GetWorldTransform().Position;
                    int condition = (int)Math.Round(Math.Clamp(block.HealthIntegrity * block.EffectiveBuildProgress, 0, 1) * 100);
                    registered.Add(new(id, block.DisplayName.EvaluateText() ?? kind, kind, marketGridId, (long)player,
                        point.X, point.Y, point.Z, Operational(block), condition, 0, 0));
                }
            }
            _modules = [.. modules];
            _ledger = _ledger with { Facilities = registered.OrderBy(facility => facility.Id).ToArray(),
                MarketConnectorIds = [.. marketConnectorIds] };
            _stock = [.. bins];
            _factoryFeed = [.. feedBins];
            _marketMachines = [.. marketMachines];
            _powerGenerators = [.. stationGenerators];
            _wares ??= Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<ItemDefinition>()
                .Where(item => item.IsStackable && MarketPrice(item) is not null)
                .DistinctBy(item => item.Guid).ToArray();
        }

        int Stock(ItemDefinition item) => (int)Math.Min(int.MaxValue, ExactStock(item));
        decimal ExactStock(ItemDefinition item) => _stock.Sum(bin => (decimal)(double)bin.CountItem(item));
        CommodityPricing.Quote? Price(ItemDefinition item) => MarketPrice(item, defcon, ExactStock(item));
        decimal MarketFunds() => _ledger.Market + _ledger.MarketRemainder;
        static decimal Mass(ItemDefinition item) => (decimal)(double)item.MassPerUnit;
        int Demand(ItemDefinition item, CommodityPricing.Quote price)
        {
            if (blackout || _stock.Length == 0 || price.Buyback <= 0) return 0;
            decimal stock = ExactStock(item);
            decimal mass = Mass(item);
            freeStockKg ??= _stock.Sum(bin =>
            {
                var (capacityKg, filledKg) = bin.Mass;
                return Math.Max(0, (decimal)(double)capacityKg - (decimal)(double)filledKg);
            });
            int space = mass > 0
                ? (int)Math.Clamp(decimal.Floor(freeStockKg.Value / mass), 0, ColonyTrade.QuantityLimit)
                : ColonyTrade.QuantityLimit;
            return Math.Min(space, ColonyTrade.Demand(price.Buyback, mass, stock, MarketFunds()));
        }
    });

    private static InventoryComponent[] BulkCargo(FunctionalBlockComponent market, IdentityId player)
    {
        if (market.Grid is not { } station) return [];
        var ships = new HashSet<CubeGridComponent>(ReferenceEqualityComparer.Instance);
        foreach (var block in station.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is not FunctionalBlockComponent berth || !Tagged(berth, "[Market Berth]") ||
                berth.Entity.TryGet<ConnectorComponent>() is not { IsConnected: true, ConnectedEntity: { } other } ||
                other.TryGet<CubeBlockComponent>()?.Grid is not { } ship || ReferenceEquals(ship, station) ||
                ShipyardRegistry.Owner(ship) != player)
                continue;
            ships.Add(ship);
        }
        if (ships.Count != 1) return [];
        var cargo = new HashSet<InventoryComponent>(ReferenceEqualityComparer.Instance);
        foreach (var block in ships.Single().CubeBlockStorage.GetAllCubeBlocks())
            if (block is FunctionalBlockComponent hold && Tagged(hold, "[Trade Cargo]"))
                foreach (var component in hold.Entity.Components)
                    if (component is InventoryComponent inventory)
                        cargo.Add(inventory);
        return [.. cargo];
    }

    private static bool Owns(FunctionalBlockComponent block, CubeGridComponent grid,
        IdentityId player)
    {
        var owner = block.Entity.TryGet<OwnershipComponent>()?.Owner;
        if (owner is { } identity && (long)identity != 0) return identity == player;
        return ShipyardRegistry.Owner(grid) == player ||
            (_ledger.ClaimedSites?.Contains(GridHelper.GetGridId(grid.Entity.Data)) == true && IsUnowned(grid));
    }

    private static int InspectionLimit(CubeGridComponent grid, bool designatedStarter) =>
        designatedStarter || TownHallGrid(grid) || HasGridTag(grid.DisplayName.EvaluateText(), ColonyTag)
            ? TaggedGridBlockLimit : DefaultGridBlockLimit;

    private static bool TownHallGrid(CubeGridComponent grid) =>
        (grid.DisplayName.EvaluateText() ?? "").Contains("[Town Hall]", StringComparison.OrdinalIgnoreCase);

    private static string? HallName() => _hall?.Grid is { } grid && (TownHallGrid(grid) || _ledger.StarterSite == GridHelper.GetGridId(grid.Entity.Data))
        ? grid.DisplayName.EvaluateText() : _hall?.DisplayName.EvaluateText();

    private static bool IsUnowned(CubeGridComponent grid)
    {
        if (grid.Entity.TryGet<OwnershipComponent>()?.Owner is { } owner && (long)owner != 0) return false;
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            if (block?.Entity.TryGet<OwnershipComponent>()?.Owner is { } blockOwner && (long)blockOwner != 0) return false;
        return true;
    }

    private static bool Operational(FunctionalBlockComponent block) =>
        block.Grid is not null && block.EffectiveBuildProgress >= BlueprintProduction.FinishedIntegrity &&
        (block is not PowerableBlockComponent power || (power.Enabled && power.Functional));
    private static bool Tagged(FunctionalBlockComponent block, string tag) =>
        (block.DisplayName.EvaluateText() ?? "").Contains(tag, StringComparison.OrdinalIgnoreCase);
    private static bool Near(Entity? character, FunctionalBlockComponent block, double distance) =>
        character is not null && (character.Data.GetWorldTransform().Position - block.Entity.Data.GetWorldTransform().Position).LengthSquared() <= distance * distance;
    private static bool HasShopStock(InventoryComponent inventory)
    {
        foreach (var item in inventory.Items)
            if (item.Amount > 0 && IsShopGood(item.Definition)) return true;
        return false;
    }

    private static bool IsShopGood(ItemDefinition item) =>
        (item.Type & (ItemTypes.Material | ItemTypes.Component)) != 0;

    private static bool IsOre(ItemDefinition item) => (item.Type & ItemTypes.Ore) != 0;
    internal static CommodityPricing.Quote? MarketPrice(ItemDefinition item, int defcon = 5, decimal? stockUnits = null)
    {
        CommodityPricing.Kind? kind = IsOre(item) ? CommodityPricing.Kind.Ore :
            (item.Type & ItemTypes.Component) != 0 ? CommodityPricing.Kind.Component :
            (item.Type & ItemTypes.Material) != 0 ? CommodityPricing.Kind.Ingot : null;
        return kind is { } category
            ? CommodityPricing.Market(item.Guid, category, (decimal)(double)item.MassPerUnit, defcon, stockUnits)
            : null;
    }

    private static FixedPoint Move(InventoryComponent[] sources, InventoryComponent[] destinations, ItemDefinition item, int units)
    {
        var left = (FixedPoint)units;
        foreach (var source in sources)
            for (int slot = source.Items.Length - 1; slot >= 0 && left > 0; slot--)
            {
                var stack = source.Items[slot];
                if (stack.Definition.Guid != item.Guid) continue;
                var take = stack.Amount < left ? stack.Amount : left;
                foreach (var destination in destinations)
                {
                    var moved = source.TransferByIdx(destination, slot, null, take, allowPartial: true);
                    take -= moved;
                    left -= moved;
                    if (take <= 0) break;
                }
            }
        return (FixedPoint)units - left;
    }

    private static void Save()
    {
        if (_path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_ledger));
        File.Move(temp, _path, overwrite: true);
    }
}
