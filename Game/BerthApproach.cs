using Keen.VRage.Core.Game.Components;
using Keen.Game2.Simulation.GameSystems.Factions;
using Keen.VRage.Core.Game.Data;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Library.Mathematics;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class BerthApproach
{

    private sealed class Scan
    {
        public double Next;
        public ApproachCall? Call;
        public string? LastContact;
    }

    private static readonly ConditionalWeakTable<Entity, Scan> Scans = new();

    internal static ApproachCall? Read(Session server, CubeGridComponent ship, double now)
    {
        var scan = Scans.GetOrCreateValue(ship.Entity);
        if (now < scan.Next) return scan.Call;
        scan.Next = now + 2;
        var settings = TurnaroundProfile.Read().Turnaround ?? TurnaroundSettings.Default;
        double range = 1000 * Math.Clamp(settings.ApproachKm, 1, 20);
        var owner = ShipyardRegistry.Owner(ship);
        scan.Call = null;
        if (!settings.AtcEnabled || (long)owner == 0) return null;

        var factions = server.TryGet<FactionsSessionComponent>();
        var origin = ship.Entity.Data.GetWorldTransform().Position;
        bool approachMode = ShipSafetySystem.SpeedModeLabel == "Approach";
        Vector3 velocity = ship.Entity.Data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity : Vector3.Zero;
        ApproachCall? nearestFree = null, nearestMarked = null, nearestOccupied = null;
        foreach (var entity in server.GetEntitiesOfType<ConnectorComponent>())
        {
            if (entity.TryGet<ConnectorComponent>() is not { } connector ||
                entity.TryGet<CubeBlockComponent>() is not FunctionalBlockComponent block ||
                block.Grid is not { } station || ReferenceEquals(station, ship) ||
                station.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
                continue;
            var offset = entity.Data.GetWorldTransform().Position - origin;
            double distance = offset.LengthSquared();
            if (distance > range * range) continue;
            var stationOwner = ShipyardRegistry.Owner(station);
            var rules = PortRules.Read(station);
            if (stationOwner != owner && (!rules.FactionAccess || (long)stationOwner == 0 ||
                factions?.InSameFaction(owner, stationOwner) != true)) continue;
            double metres = Math.Sqrt(distance);
            double closing = metres <= 1 ? 0 : Vector3.Dot(velocity, (Vector3)(offset / metres));
            if (!approachMode && !(closing > .5)) continue;
            string name = block.DisplayName.EvaluateText() ?? "";
            if (block.EffectiveBuildProgress < BlueprintProduction.FinishedIntegrity) continue;
            bool marked = name.Contains("[Berth]", StringComparison.OrdinalIgnoreCase);
            name = name.Replace("[Berth]", "", StringComparison.OrdinalIgnoreCase).Trim();
            var call = new ApproachCall(rules.Name,
                name.Length > 0 ? name : $"Berth {entity.DEntity}", metres, !connector.IsConnected, rules.Controller, rules.CargoService);
            if (call.Available)
            {
                if (nearestFree is null || call.DistanceMetres < nearestFree.DistanceMetres) nearestFree = call;
                if (marked && (nearestMarked is null || call.DistanceMetres < nearestMarked.DistanceMetres)) nearestMarked = call;
            }
            else if (nearestOccupied is null || call.DistanceMetres < nearestOccupied.DistanceMetres)
                nearestOccupied = call;
        }
        scan.Call = nearestMarked ?? nearestFree ?? nearestOccupied;
        var contact = scan.Call is { } result
            ? $"{result.Station} · {result.Berth} · {(result.Available ? "free" : "occupied")}" : null;
        if (contact != scan.LastContact)
        {
            scan.LastContact = contact;
            if (contact is not null) SE2Core.Log.Write($"ATC approach scan · {contact} · {scan.Call!.DistanceMetres:N0} m");
        }
        return scan.Call;
    }
}

