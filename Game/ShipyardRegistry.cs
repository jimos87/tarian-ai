using Keen.Game2.Simulation.GameSystems.Factions;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Relations;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;

namespace SE2TARIAN.Game;

internal static class ShipyardRegistry
{
    internal static string CleanName(string? value) =>
        new string((value ?? "").Where(character => !char.IsControl(character)).Take(48).ToArray()).Trim();

    internal static ShipRegistration? Complete(Session server, IdentityId player, CubeGridComponent ship, int yard,
        IReadOnlyList<ShipyardRecord> yards, List<ShipRegistration> ships, string shipClass, string? customName)
    {
        int gridId = GridHelper.GetGridId(ship.Entity.Data);
        if (gridId < 0 || yards.Any(record => record.Grid == gridId) || Owner(ship) != player ||
            ship.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Dynamic)
            return null;
        var existing = ships.FirstOrDefault(record => record.Grid == gridId);
        if (existing is not null)
            return existing;

        int serial = ships.Select(record => record.Serial).DefaultIfEmpty().Max() + 1;
        string name = string.IsNullOrEmpty(customName) ? $"{shipClass} {serial:000}" : customName;
        var faction = server.TryGet<FactionsSessionComponent>()?.TryGetFactionOf(player);
        var record = new ShipRegistration(serial, gridId, yard, name, shipClass, (long)player,
            faction is null ? null : (long)faction.Identity);
        ship.DisplayName = name;
        ships.Add(record);
        return record;
    }

    internal static string[] Contacts(Session server, IdentityId player, Vector3D[] origins, IReadOnlyList<ShipRegistration> ships)
    {
        if (origins.Length == 0 || (long)player == 0)
            return [];
        var factions = server.TryGet<FactionsSessionComponent>();
        var relations = server.TryGet<RelationsSessionComponent>();
        var nearby = new List<(Entity Entity, double Distance)>();
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            var position = entity.Data.GetWorldTransform().Position;
            double distance = origins.Min(origin => (position - origin).LengthSquared());
            if (distance is > 0 and <= BlueprintProduction.ScanRadiusMetres * BlueprintProduction.ScanRadiusMetres &&
                entity.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Dynamic)
                nearby.Add((entity, distance));
        }
        var records = ships.ToDictionary(ship => ship.Grid);
        return nearby.OrderBy(entry => entry.Distance).Take(8).Select(entry =>
        {
            var grid = entry.Entity.TryGet<CubeGridComponent>()!;
            var owner = Owner(grid);
            string iff = (long)owner == 0 ? "Unknown"
                : owner == player || factions?.InSameFaction(player, owner) == true ? "Friendly"
                : relations?.GetRelationFromOwners(player, owner) switch
                {
                    RelationState.Hostile => "Hostile",
                    RelationState.NonHostile => "Neutral",
                    _ => "Unknown"
                };
            int gridId = GridHelper.GetGridId(entry.Entity.Data);
            string name = grid.DisplayName.EvaluateText();
            if (string.IsNullOrWhiteSpace(name))
                name = "Unnamed ship";
            string registration = records.TryGetValue(gridId, out var record) ? $" · {record.Class} · {record.RegistryId}" : "";
            return $"{iff} · {name}{registration} · {Math.Sqrt(entry.Distance):N0} m";
        }).ToArray();
    }

    internal static IdentityId Owner(CubeGridComponent grid)
    {
        if (grid.Entity.TryGet<OwnershipComponent>()?.Owner is { } gridOwner && (long)gridOwner != 0)
            return gridOwner;
        IdentityId owner = default;
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block?.Entity.TryGet<OwnershipComponent>()?.Owner is not { } blockOwner || (long)blockOwner == 0)
                continue;
            if ((long)owner != 0 && owner != blockOwner)
                return default;
            owner = blockOwner;
        }
        return owner;
    }
}
