using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.DCS.Components;

namespace SE2TARIAN.Game;

internal static class InventorySorter
{
    internal const string ComponentsTag = "[Components]";

    private static readonly (ItemTypes Type, string Tag)[] Categories =
    [
        (ItemTypes.Ore, "[Ore]"),
        (ItemTypes.Material, "[Ingots]"),
        (ItemTypes.Component, ComponentsTag)
    ];

    public static string Sort(CubeGridComponent grid, IdentityId player, bool taggedSourcesOnly, out int moved)
    {
        moved = 0;
        var cargo = new List<(InventoryComponent Inventory, ItemTypes Category)>();
        var gridOwner = grid.Entity.TryGet<OwnershipComponent>()?.Owner;
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is not FunctionalBlockComponent functional ||
                !block.Definition.DebugNameShort.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) ||
                (block.Entity.TryGet<OwnershipComponent>()?.Owner ?? gridOwner) != player ||
                block.Entity.FirstOrDefault<InventoryComponent>() is not { } inventory)
                continue;
            string name = functional.DisplayName.EvaluateText() ?? functional.DisplayName.RawText ?? "";
            if (name.Contains("[Factory Storage]", StringComparison.OrdinalIgnoreCase))
                continue;
            var tags = Categories.Where(category => name.Contains(category.Tag, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (tags.Length == 1 || (tags.Length == 0 && !taggedSourcesOnly))
                cargo.Add((inventory, tags.Length == 1 ? tags[0].Type : default));
        }

        var destinations = cargo.Where(container => container.Category != default).ToLookup(container => container.Category);
        if (destinations.Count == 0)
            return "Name owned cargo containers with [Ore], [Ingots], or [Components] to sort this grid.";

        var remaining = new Dictionary<string, int>();
        foreach (var (source, sourceCategory) in cargo)
        {
            for (int slot = source.Items.Length - 1; slot >= 0; slot--)
            {
                var item = source.Items[slot];
                var (category, tag) = Categories.FirstOrDefault(entry => (item.Definition.Type & entry.Type) != 0);
                if (category == default || category == sourceCategory)
                    continue;
                var left = item.Amount;
                foreach (var (destination, _) in destinations[category])
                {
                    left -= source.TransferByIdx(destination, slot, null, left, allowPartial: true);
                    if (left <= 0)
                        break;
                }
                if (left < item.Amount)
                    moved++;
                if (left > 0)
                {
                    string reason = destinations.Contains(category)
                        ? $"{tag} full or rejected the item"
                        : $"no {tag} container";
                    remaining[reason] = remaining.GetValueOrDefault(reason) + 1;
                }
            }
        }

        if (remaining.Count == 0)
            return moved == 0 ? "No cargo needed sorting." : $"Cargo sorted · {moved} stacks moved.";

        var details = remaining.Select(entry => $"{entry.Key} ({entry.Value} {(entry.Value == 1 ? "stack" : "stacks")})");
        return $"Cargo sorted · {moved} stacks moved · Left in source: {string.Join(", ", details)}.";
    }
}
