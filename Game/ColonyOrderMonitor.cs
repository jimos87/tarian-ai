using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ColonyOrderMonitor
{
    private sealed record State(string Key, ColonyOrder? Order);
    private sealed record Request(string Key, bool Buy);
    private sealed record Display(string Key, DashboardRow[] Rows);
    private static readonly Guid SteelPlate = new("292eba9e-e5f8-4951-8038-e476a677b584");
    private static State? _saved;
    private static State? _pending;
    private static Request? _request;
    private static Display? _display;
    private static Feature _feature = null!;

    public static void Declare() => _feature = Feature.Define("TARIAN Colony Orders", _ => { });
    public static void Act(string key, bool buy) => Interlocked.Exchange(ref _request, new Request(key, buy));
    public static ColonyOrder? Pending(string? key)
    {
        var pending = Volatile.Read(ref _pending);
        return pending?.Key == key ? pending?.Order : null;
    }

    public static void SetSaved(string key, ColonyOrder? order)
    {
        Volatile.Write(ref _saved, new State(key, order));
        var pending = Volatile.Read(ref _pending);
        if (pending?.Key == key && pending.Order == order)
            Interlocked.CompareExchange(ref _pending, null, pending);
    }

    public static bool IsCommissioned(string key, int id) =>
        Volatile.Read(ref _saved) is { Order: { Stage: ColonyOrderStage.Commissioned } order } saved &&
        saved.Key == key && order.Outpost == id;

    public static IReadOnlyList<DashboardRow> Read(string? key)
    {
        var display = Volatile.Read(ref _display);
        return !_feature.On ? [new("Colony orders unavailable")] :
            display?.Key == key && display is not null ? display.Rows : [new("Waiting for colony inventory")];
    }

    public static void Tick(Session server, string key) => _feature.Run(() => Sample(server, key));

    private static void Sample(Session server, string key)
    {
        var saved = Volatile.Read(ref _saved);
        if (saved?.Key != key)
            return;
        var order = saved.Order is { NeedsNamedRestart: false } ? saved.Order : null;
        var assets = ResearchMonitor.Registered(key);
        var depot = order is null ? assets.LastOrDefault(asset => asset.Role == ResearchRole.SupplyDepot)
            : assets.FirstOrDefault(asset => asset.GridKey == order.Depot && asset.Role == ResearchRole.SupplyDepot);
        var outpost = order is null ? assets.LastOrDefault(asset => asset.Role == ResearchRole.ColonyOutpost)
            : assets.FirstOrDefault(asset => asset.GridKey == order.Outpost && asset.Role == ResearchRole.ColonyOutpost);
        var request = Interlocked.Exchange(ref _request, null);
        var rows = new List<DashboardRow>
        {
            new("Supply order", $"{ColonyOrder.Quantity} steel plates", Heading: true),
            new("Colony credits", (order?.Balance ?? 0).ToString()),
            new("Depot", depot?.Name ?? "Register a supply depot"),
            new("Outpost", outpost?.Name ?? "Register a research outpost")
        };
        if (depot is null || outpost is null)
        {
            Publish("Register depot and outpost roles. Both can be on the same grid.");
            return;
        }
        if (Pending(key) is not null)
        {
            Publish("Saving order");
            return;
        }
        if (order?.Stage == ColonyOrderStage.Commissioned)
        {
            Publish("Outpost commissioned · Train equipment upgrades in Skills");
            return;
        }

        var entities = ResearchMonitor.Find(server, [depot.GridKey, outpost.GridKey], out bool partial);
        double? sourceCount = partial ? null : CountPlates(entities.GetValueOrDefault(depot.GridKey), ColonyOrder.DepotContainer);
        double? destinationCount = partial ? null : CountPlates(entities.GetValueOrDefault(outpost.GridKey), ColonyOrder.ReceivingContainer);
        if (order is null)
        {
            if (sourceCount is not double source || destinationCount is not double destination)
                Publish($"Name one cargo container {ColonyOrder.DepotContainer} and one {ColonyOrder.ReceivingContainer}");
            else if (source < ColonyOrder.Quantity)
                Publish($"Stock {ColonyOrder.Quantity} steel plates at the depot");
            else if (request is { Buy: false } && request.Key == key)
                Queue(new ColonyOrder(depot.GridKey, outpost.GridKey, source, destination, ColonyOrderStage.Loading, NamedContainers: true));
            else
                Publish("Ready to accept · Leave the plates at the depot until accepted");
            return;
        }

        if (order.Stage == ColonyOrderStage.Paid)
        {
            if (request is { Buy: true } && request.Key == key && sourceCount.HasValue)
                Queue(order.BuyKit());
            else
                Publish(sourceCount.HasValue ? "Paid · Buy the commissioning kit for 100 credits" : "Load the depot to purchase the kit");
            return;
        }
        if (order.Stage == ColonyOrderStage.Loading && sourceCount.HasValue ||
            order.Stage == ColonyOrderStage.Delivery && destinationCount.HasValue)
        {
            var next = order.Observe(sourceCount ?? (order.DepotStart - ColonyOrder.Quantity),
                destinationCount ?? order.OutpostStart);
            if (next != order)
            {
                Queue(next);
                return;
            }
        }
        if (order.Stage == ColonyOrderStage.Delivery && destinationCount is double received)
        {
            double delivered = Math.Clamp(received - order.OutpostStart, 0, ColonyOrder.Quantity);
            rows.Add(new("Plates received", $"{delivered:0}/{ColonyOrder.Quantity}", delivered / ColonyOrder.Quantity));
        }
        Publish(order.Stage == ColonyOrderStage.Loading
            ? $"Load {ColonyOrder.Quantity} plates from {ColonyOrder.DepotContainer}"
            : $"Unload {ColonyOrder.Quantity} plates into {ColonyOrder.ReceivingContainer}");

        void Publish(string status)
        {
            rows.Add(new(status));
            Volatile.Write(ref _display, new Display(key, rows.ToArray()));
        }

        void Queue(ColonyOrder next)
        {
            Volatile.Write(ref _pending, new State(key, next));
            Publish("Saving order");
        }
    }

    private static double? CountPlates(Entity? entity, string containerName)
    {
        if (entity?.TryGet<CubeGridComponent>() is not { } grid)
            return null;
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        if (blocks.Length > 4096)
            return null;
        double count = 0;
        bool hasInventory = false;
        foreach (var block in blocks)
        {
            if (block is not FunctionalBlockComponent functional ||
                !string.Equals(functional.DisplayName.RawText?.Trim(), containerName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (hasInventory)
                return null;
            foreach (var component in block.Entity.Components)
            {
                if (component is not InventoryComponent inventory)
                    continue;
                hasInventory = true;
                foreach (var stack in inventory.Items)
                    if (stack.Definition.Guid == SteelPlate)
                        count += (double)stack.Amount;
            }
        }
        return hasInventory ? count : null;
    }
}
