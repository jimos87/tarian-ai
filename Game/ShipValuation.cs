using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ShipValuation
{
    internal const string ConnectorTag = "[Ship Valuation]";
    internal sealed record SaleResult(string Message, Guid? Quote = null);
    private enum ActionKind { Scan, Quote, Sell }
    private sealed record Request(string World, ActionKind Kind, Action<SaleResult> Complete, Guid? Token = null);
    private sealed record Offer(Guid Token, Entity Ship, Entity Berth, IdentityId Seller,
        BlueprintProduction.HullValue Value, PendingShipPurchase Sale, long Expires);
    private sealed record PendingRemoval(Entity Ship, Action<SaleResult> Complete, long Deadline);
    private static Request? _request;
    private static Offer? _offer;
    private static PendingRemoval? _removal;
    private static Session? _session;
    private static string? _world;
    private static long _recoveryAt;

    internal static void Scan(string world, Action<string> complete) =>
        Submit(new(world, ActionKind.Scan, result => complete(result.Message)));

    internal static void QuoteSale(string world, Action<SaleResult> complete) =>
        Submit(new(world, ActionKind.Quote, complete));

    internal static void Sell(string world, Guid token, Action<SaleResult> complete) =>
        Submit(new(world, ActionKind.Sell, complete, token));

    private static void Submit(Request request)
    {
        if (Interlocked.CompareExchange(ref _request, request, null) is not null)
            request.Complete(new("Another ship valuation request is pending."));
    }

    internal static void Tick(Session server, string world)
    {
        long now = Environment.TickCount64;
        if (!ReferenceEquals(_session, server) || _world != world)
        {
            _session = server;
            _world = world;
            _offer = null;
            _removal = null;
            _recoveryAt = now + 20_000;
        }
        SettleRemoval(server, world, now);
        var request = Interlocked.Exchange(ref _request, null);
        if (request is null) return;
        if (request.World != world)
        {
            request.Complete(new("World changed. Scan again."));
            return;
        }
        if (request.Kind == ActionKind.Scan)
        {
            request.Complete(new(ReadDockedShips(server)));
            return;
        }

        var player = RewardEligibility.Capture(server, world).Player;
        if (request.Kind == ActionKind.Quote)
        {
            _offer = null;
            var docks = DockedShips(server).ToArray();
            if (docks.Length != 1)
            {
                request.Complete(new("Lock exactly one ship to a [Ship Valuation] connector for a sale quote."));
                return;
            }
            var (berth, station, ship) = docks[0];
            if (InspectSale(server, world, berth, station, ship, player, now, out var offer) is { } blocker)
            {
                request.Complete(new(blocker));
                return;
            }
            _offer = offer;
            string coverage = offer!.Value.Partial ? " · based on priced components only" : "";
            request.Complete(new($"Colony offer for {offer.Sale.Name} · {offer.Sale.Credits:N0} CR{coverage}\n" +
                "Confirm within two minutes to permanently remove this hull and receive game credits.", offer.Token));
            return;
        }
        var quoted = _offer;
        _offer = null;
        if (quoted is null || quoted.Token != request.Token || quoted.Seller != player || now >= quoted.Expires)
        {
            request.Complete(new("Sale quote expired. Request a new quote."));
            return;
        }
        var current = DockedShips(server).FirstOrDefault(dock =>
            ReferenceEquals(dock.Berth, quoted.Berth) && ReferenceEquals(dock.Ship.Entity, quoted.Ship));
        if (current.Ship is null)
        {
            request.Complete(new("The quoted ship is no longer locked to its valuation berth."));
            return;
        }
        string? issue = InspectSale(server, world, current.Berth, current.Station, current.Ship, player, now, out var checkedOffer);
        if (issue is not null || checkedOffer is null || quoted.Value != checkedOffer.Value || quoted.Sale != checkedOffer.Sale)
        {
            request.Complete(new(issue ?? "The ship or its value changed. Request a new quote."));
            return;
        }
        if (server.TryGet<IEntitySpawner>() is not { } spawner || !ColonyManagement.ReserveShipSale(quoted.Sale))
        {
            request.Complete(new("Could not reserve the purchase or access the ship recycler."));
            return;
        }
        _removal = new(quoted.Ship, request.Complete, now + 15_000);
        try
        {
            spawner.DeleteEntity(quoted.Ship);
        }
        catch (Exception error)
        {
            Log.Write($"Ship recycling request failed · {error.Message}");
        }
        SettleRemoval(server, world, now);
    }

    private static string? InspectSale(Session server, string world, Entity berth, CubeGridComponent station,
        CubeGridComponent ship, IdentityId player, long now, out Offer? offer)
    {
        offer = null;
        if ((long)player == 0 || ShipyardRegistry.Owner(station) != player || ShipyardRegistry.Owner(ship) != player ||
            ship.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Dynamic ||
            station.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
            return "The sale requires your mobile ship at your fixed valuation berth.";
        if (!SellerNearby(server, player, berth))
            return "Stand within 50 m of the valuation connector to sell the ship.";
        if (ship.GetAllGridsInShip().Any(entity => !ReferenceEquals(entity, ship.Entity) && !ReferenceEquals(entity, station.Entity)))
            return "Disconnect any additional ships or mechanical subgrids before selling.";
        var shipConnector = berth.TryGet<ConnectorComponent>()?.ConnectedEntity;
        foreach (var block in ship.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is null) continue;
            if (block.Entity.TryGet<OwnershipComponent>()?.Owner is { } owner && (long)owner != 0 && owner != player)
                return "Every owned block on the hull must belong to the seller.";
            if (block.Entity.TryGet<SeatComponent>()?.Pilot is not null)
                return "All occupants must leave the ship before sale.";
            if ((block.Entity.TryGet<ConnectorComponent>() is { IsConnected: true } && !ReferenceEquals(block.Entity, shipConnector)) ||
                block.Entity.TryGet<MagneticBlockComponent>() is { IsLocked: true })
                return "Release other connectors and magnetic locks before selling.";
            foreach (var component in block.Entity.Components)
                if (component is InventoryComponent inventory)
                    foreach (var stack in inventory.Items)
                        if (stack.Amount > 0) return "Empty all ship inventories before selling.";
        }
        int id = GridHelper.GetGridId(ship.Entity.Data);
        int stationId = GridHelper.GetGridId(station.Entity.Data);
        if (id < 0 || stationId < 0 || stationId == id)
            return "The ship and berth must have distinct registered grid IDs.";
        var value = BlueprintProduction.ValueHull(ship);
        int credits = ShipyardPricing.BuybackOffer(value.ConditionCredits);
        if (ColonyManagement.ShipSaleBlocker(server, world, station, id, credits) is { } blocker)
            return blocker;
        if (PhysicalShipyard.Wallet(server, player) is null) return "Player game wallet unavailable.";
        string name = ship.DisplayName.EvaluateText() ?? "Docked ship";
        offer = new(Guid.NewGuid(), ship.Entity, berth, player, value,
            new(id, stationId, (long)player, credits, name), now + 120_000);
        return null;
    }

    private static void SettleRemoval(Session server, string world, long now)
    {
        if (ColonyManagement.PendingShipSale(server, world) is not { } sale) return;
        if (_removal is null && now < _recoveryAt) return;
        var player = RewardEligibility.Capture(server, world).Player;
        if ((long)player != sale.Player) return;
        bool stillPresent;
        if (_removal is { } removal)
        {
            stillPresent = ReferenceEquals(removal.Ship.Scene, server.Scene) &&
                Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(removal.Ship);
            if (stillPresent && now < removal.Deadline) return;
        }
        else
        {
            var grids = server.GetEntitiesOfType<CubeGridComponent>().ToArray();
            var station = grids.FirstOrDefault(entity => GridHelper.GetGridId(entity.Data) == sale.Station);
            if (station?.TryGet<CubeGridComponent>() is not { } stationGrid) return;
            bool nearby = false;
            foreach (var block in stationGrid.CubeBlockStorage.GetAllCubeBlocks())
                if (block is FunctionalBlockComponent sensor && sensor.Entity.TryGet<ConnectorComponent>() is not null &&
                    sensor.DisplayName.EvaluateText()?.Contains(ConnectorTag, StringComparison.OrdinalIgnoreCase) == true &&
                    SellerNearby(server, player, sensor.Entity))
                {
                    nearby = true;
                    break;
                }
            if (!nearby) return;
            stillPresent = grids.Any(entity => GridHelper.GetGridId(entity.Data) == sale.Grid);
        }
        if (!ColonyManagement.SettleShipSale(server, player, removed: !stillPresent)) return;
        string message = stillPresent ? "The hull was not removed. Sale cancelled and colony funds released."
            : $"Sold {sale.Name} for {sale.Credits:N0} CR. The hull has been removed.";
        _removal?.Complete(new(message));
        _removal = null;
        Log.Write($"Ship sale · {message}");
    }

    private static bool SellerNearby(Session server, IdentityId player, Entity berth) =>
        server.GetEntitiesOfType<CharacterComponent>().Any(character =>
            character.TryGet<OwnershipComponent>()?.Owner == player &&
            (character.Data.GetWorldTransform().Position - berth.Data.GetWorldTransform().Position).LengthSquared() <= 2500);

    private static IEnumerable<(Entity Berth, CubeGridComponent Station, CubeGridComponent Ship)> DockedShips(Session server)
    {
        foreach (var entity in server.GetEntitiesOfType<ConnectorComponent>())
            if (entity.TryGet<CubeBlockComponent>() is FunctionalBlockComponent { Grid: { } station } block &&
                block.DisplayName.EvaluateText()?.Contains(ConnectorTag, StringComparison.OrdinalIgnoreCase) == true &&
                entity.TryGet<ConnectorComponent>() is { IsConnected: true, ConnectedEntity: { } other } &&
                other.TryGet<CubeBlockComponent>()?.Grid is { } ship && !ReferenceEquals(ship, station))
                yield return (entity, station, ship);
    }

    private static string ReadDockedShips(Session server)
    {
        bool foundSensor = false;
        var valued = new HashSet<CubeGridComponent>(ReferenceEqualityComparer.Instance);
        var reports = new List<string>();
        foreach (var entity in server.GetEntitiesOfType<ConnectorComponent>())
        {
            if (entity.TryGet<CubeBlockComponent>() is not FunctionalBlockComponent { Grid: { } station } block ||
                block.DisplayName.EvaluateText()?.Contains(ConnectorTag, StringComparison.OrdinalIgnoreCase) != true)
                continue;
            foundSensor = true;
            if (entity.TryGet<ConnectorComponent>() is not { IsConnected: true } connector ||
                connector.ConnectedEntity?.TryGet<CubeBlockComponent>()?.Grid is not { } ship ||
                ReferenceEquals(ship, station) || !valued.Add(ship))
                continue;

            var value = BlueprintProduction.ValueHull(ship);
            string coverage = value.Partial ? " · partial, some components lack Keen prices" : "";
            reports.Add($"{ship.DisplayName.EvaluateText()} · {value.Blocks:N0} blocks\n" +
                $"Keen replacement cost · {value.Credits:N2} CR{coverage}\n" +
                $"Damage and wear deduction · {value.Credits - value.ConditionCredits:N2} CR\n" +
                $"Condition-adjusted value · {value.ConditionCredits:N2} CR");
        }
        if (reports.Count > 0) return string.Join("\n\n", reports);
        return foundSensor ? "No ship is locked to a valuation connector." : $"No connector tagged {ConnectorTag} was found.";
    }
}
