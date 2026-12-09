using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.Economy;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Localization;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class PhysicalShipyard
{
    private const string Tag = "[Shipyard]";
    private sealed record Original(AntennaDefinition Definition, LocalizableText Message, bool Broadcast);
    private static readonly ConditionalWeakTable<AntennaComponent, Original> Originals = new();
    private static readonly FieldInfo DefinitionField = typeof(AntennaComponent).GetField(nameof(AntennaComponent.Definition))!;
    private static readonly MethodInfo SetRange = typeof(AntennaDefinition)
        .GetProperty(nameof(AntennaDefinition.MaxBroadcastRange))!.GetSetMethod(true)!;
    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone",
        BindingFlags.Instance | BindingFlags.NonPublic)!;

    internal sealed record Marker(string GridName, string AntennaName);

    internal static Dictionary<int, AntennaComponent> Find(Session server, IdentityId owner,
        out Dictionary<int, Marker> markers)
    {
        markers = [];
        var yards = new Dictionary<int, AntennaComponent>();
        if ((long)owner == 0)
            return yards;
        foreach (var entity in server.GetEntitiesOfType<AntennaComponent>())
        {
            if (entity.TryGet<AntennaComponent>() is not { } antenna)
                continue;
            if (entity.TryGet<CubeBlockComponent>() is not PowerableBlockComponent { Grid: { } grid } block ||
                !IsTagged(block) || (entity.TryGet<OwnershipComponent>()?.Owner ??
                    grid.Entity.TryGet<OwnershipComponent>()?.Owner) != owner)
            {
                if (Originals.TryGetValue(antenna, out var original))
                {
                    DefinitionField.SetValue(antenna, original.Definition);
                    antenna.CustomMessage = original.Message;
                    antenna.BroadcastCustomMessage = original.Broadcast;
                    Originals.Remove(antenna);
                }
                continue;
            }
            if (!Originals.TryGetValue(antenna, out _))
            {
                var original = antenna.Definition;
                var local = (AntennaDefinition)Clone.Invoke(original, null)!;
                SetRange.Invoke(local, [(float)BlueprintProduction.ScanRadiusMetres]);
                DefinitionField.SetValue(antenna, local);
                Originals.Add(antenna, new Original(original, antenna.CustomMessage, antenna.BroadcastCustomMessage));
                Log.Write($"Shipyard antenna · grid {grid.DisplayName.EvaluateText()} · block {BlockName(block)} · " +
                    $"range set to {BlueprintProduction.ScanRadiusMetres} m");
            }
            int id = GridHelper.GetGridId(grid.Entity.Data);
            if (id < 0)
                continue;
            var marker = new Marker(grid.DisplayName.EvaluateText(), BlockName(block));
            markers.TryAdd(id, marker);
            if (!block.Enabled || !block.Supplied || !block.Functional || block.EffectiveBuildProgress < 1f)
                continue;
            antenna.BroadcastCustomMessage = true;
            string message = $"Shipyard · {grid.DisplayName.EvaluateText()}";
            if (antenna.CustomMessage.RawText != message)
                antenna.CustomMessage = message;
            if (!yards.TryGetValue(id, out var prior) ||
                string.CompareOrdinal(antenna.Entity.DEntity.ToString(), prior.Entity.DEntity.ToString()) < 0)
            {
                yards[id] = antenna;
                markers[id] = marker;
            }
        }
        return yards;
    }

    internal static PlayerCreditsData? Wallet(Session server, IdentityId owner) =>
        (long)owner == 0 ? null : server.TryGet<InProcessPerPlayerDataSessionComponent>()?.GetPerPlayerData<PlayerCreditsData>(owner);

    internal static ShipyardPricing Price(BlueprintProduction.WeldTarget target, YardMaterialValue materials, out double dryKg)
    {
        dryKg = 0;
        if (target.Grid is { } grid)
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
                if (block is not null)
                    dryKg += block.Definition.Mass;
        foreach (var builder in target.Projections.SelectMany(projection => projection.Blocks))
            dryKg += builder.Definition.Definitions.OfType<CubeBlockDefinition>().First().Mass;
        double billableKg = target.Repair
            ? target.Blocks.Sum(block => (double)block.Definition.Mass * Math.Max(0, 1f - block.EffectiveBuildProgress))
            : dryKg;
        return ShipyardPricing.Estimate(billableKg, target.ProjectedCount + target.Blocks.Length, materials);
    }

    internal static bool IsInside(Session server, BlueprintProduction.WeldTarget target, Vector3D origin)
    {
        if (target.Grid is { } grid)
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
                if (block is not null && !BlueprintProduction.WithinRange(origin, block.Entity.Data.GetWorldTransform().Position))
                    return false;
        var registry = server.TryGet<GridProjectionsSessionComponent>();
        return target.Projections.All(projection => projection.Source.Entity is { } entity &&
            EntityInternalSignalsApi.Constructed(entity) && BlueprintProduction.LiveProjectedBlocks(projection.Source)
                .All(entry => BlueprintProduction.TryProjectedPosition(registry, projection.Source, entry.Builder, out var position) &&
                    BlueprintProduction.WithinRange(origin, position)));
    }

    private static string BlockName(FunctionalBlockComponent block) =>
        string.IsNullOrWhiteSpace(block.DisplayName.RawText) ? block.DisplayName.EvaluateText() ?? "" : block.DisplayName.RawText;

    private static bool IsTagged(FunctionalBlockComponent block) => BlockName(block).Contains(Tag, StringComparison.OrdinalIgnoreCase);
}
