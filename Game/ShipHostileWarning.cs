using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.Factions;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Relations;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;

namespace SE2TARIAN.Game;

internal static class ShipHostileWarning
{
    internal const int RangeMetres = 500;
    internal sealed record Contact(string Name, double Range, DEntity Grid);

    internal static Contact? Read(Session server, Entity ship)
    {
        var player = server.TryGet<IdentitiesSessionComponent>()?.LocalIdentity ?? default;
        var relations = server.TryGet<RelationsSessionComponent>();
        if ((long)player == 0 || relations is null)
            return null;

        var factions = server.TryGet<FactionsSessionComponent>();
        var origin = ship.Data.GetWorldTransform().Position;
        double nearest = RangeMetres * RangeMetres;
        long start = Stopwatch.GetTimestamp();
        int scanned = 0;
        Contact? contact = null;
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++scanned > 512 || (scanned % 16 == 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds > 2))
                break;
            if (ReferenceEquals(entity, ship) || entity.TryGet<CubeGridComponent>() is not { } grid)
                continue;
            double squared = (entity.Data.GetWorldTransform().Position - origin).LengthSquared();
            if (!double.IsFinite(squared) || squared > nearest)
                continue;
            var owner = ShipyardRegistry.Owner(grid);
            if ((long)owner == 0 || owner == player || factions?.InSameFaction(player, owner) == true ||
                relations.GetRelationFromOwners(player, owner) != RelationState.Hostile)
                continue;
            nearest = squared;
            string name = grid.DisplayName.EvaluateText();
            contact = new(string.IsNullOrWhiteSpace(name) ? "Unnamed grid" : name, Math.Sqrt(squared), entity.DEntity);
        }
        return contact;
    }
}
