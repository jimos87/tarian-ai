using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class CockpitOperations
{
    internal sealed record Mining(int Drills, int Enabled, int Cutting, double? Fill, double? CargoKg, double? ExtraKg, string[] RecentOre);
    internal sealed record Docking(string State, string? Target = null, double? Separation = null, double? Closing = null,
        bool? Aligned = null, CargoLoadingView? Loading = null);
    internal sealed record Landing(double? Clearance, double? Sink, double? Stop, bool CannotStop);
    internal readonly record struct Readings(Mining? Mining = null, Docking? Docking = null, Landing? Landing = null);

    internal static Readings Read(Func<CockpitDisplays.Page, bool> usesPage, Session server, Entity ship, CubeGridComponent grid,
        IPhysics? physics, ThrustSample thrust, GridMassReading mass, FlightEstimate flight) => new(
            usesPage(CockpitDisplays.Page.Mining) || DisplayRouting.Wants("Mining") ? ReadMining(grid, mass, thrust, flight) : null,
            usesPage(CockpitDisplays.Page.Docking) || DisplayRouting.Wants("Docking") ? ReadDocking(server, ship, grid) : null,
            usesPage(CockpitDisplays.Page.Landing) || DisplayRouting.Wants("Landing") ? ReadLanding(physics, ship, thrust, mass) : null);

    private static Mining? ReadMining(CubeGridComponent grid, GridMassReading mass, ThrustSample thrust, FlightEstimate flight)
    {
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        if (blocks.Length > 4096) return null;
        int installed = 0, enabled = 0, cutting = 0;
        double capacity = 0, filled = 0;
        foreach (var block in blocks)
        {
            if (block is null) continue;
            if (block.Entity.TryGet<DrillComponent>() is { } drill)
            {
                installed++;
                if (block is PowerableBlockComponent power && power.Enabled && power.Functional) enabled++;
                if (drill.IsDrillingVoxels) cutting++;
            }
            string definition = block.Definition.DebugNameShort;
            if (!definition.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) &&
                !definition.Contains("Crate", StringComparison.OrdinalIgnoreCase) &&
                !definition.Contains("Barrel", StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var component in block.Entity.Components)
                if (component is InventoryComponent inventory)
                {
                    var (maximum, stored) = inventory.Mass;
                    if (maximum <= 0) continue;
                    capacity += (double)maximum;
                    filled += (double)stored;
                }
        }
        return new(installed, enabled, cutting, capacity > 0 ? filled / capacity : null, capacity > 0 ? filled : null,
            EngineeringAssessment.CargoBeforeLiftTarget(thrust.MassKg ?? mass.TotalKg, flight.LiftRatio), DrillResearch.ReadRecentOres(grid.Entity));
    }

    private static Docking ReadDocking(Session server, Entity ship, CubeGridComponent grid)
    {
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        if (blocks.Length > 4096) return new("Scan unavailable");
        var local = new List<ConnectorComponent>();
        foreach (var block in blocks)
        {
            if (block?.Entity.TryGet<ConnectorComponent>() is not { } connector) continue;
            if (connector is { IsConnected: true, ConnectedEntity: { } other } &&
                other.TryGet<CubeBlockComponent>()?.Grid is { } adjoining)
            {
                return new("Locked", adjoining.DisplayName.EvaluateText(),
                    Loading: CargoLoading.ReadAtDock(server, adjoining.Entity, ship));
            }
            if (!connector.IsConnected) local.Add(connector);
        }
        if (local.Count == 0) return new("No available connectors");

        ConnectorComponent? ours = null, candidate = null;
        double nearest = 100 * 100;
        Vector3D delta = default;
        var shipOrigin = ship.Data.GetWorldTransform().Position;
        foreach (var entity in server.GetEntitiesOfType<ConnectorComponent>())
        {
            if (entity.TryGet<ConnectorComponent>() is not { IsConnected: false } other ||
                entity.TryGet<CubeBlockComponent>()?.Grid is not { } otherGrid || ReferenceEquals(otherGrid, grid) ||
                (entity.Data.GetWorldTransform().Position - shipOrigin).LengthSquared() > 300 * 300)
                continue;
            var farPoint = PortPosition(other);
            foreach (var connector in local)
            {
                var offset = farPoint - PortPosition(connector);
                double distance = offset.LengthSquared();
                if (distance >= nearest || !connector.CanConnectTo(other)) continue;
                nearest = distance;
                candidate = other;
                ours = connector;
                delta = offset;
            }
        }

        if (candidate is null || ours is null)
            return new("Open", "No compatible port within 100 m");
        var targetGrid = candidate.RootEntity;
        double range = Math.Sqrt(nearest);
        double? closing = null;
        if (range > .001 && ReadVelocity(ship) is { } ourVelocity && ReadVelocity(targetGrid) is { } theirVelocity)
            closing = Vector3.Dot(ourVelocity - theirVelocity, (Vector3)(delta / range));
        bool aligned = ours.IsAlignedWellEnoughToConnectWith(candidate);
        return new(aligned ? "Ready to lock" : "Approach",
            targetGrid.TryGet<CubeGridComponent>()?.DisplayName.EvaluateText(), range, closing, aligned);
    }

    private static Vector3D PortPosition(ConnectorComponent connector)
    {
        var root = connector.RootEntity.Data.GetWorldTransform();
        return root.Position + (Vector3D)WorldTransform.TransformDirection(connector.GridSpacePivot.Translation, root);
    }

    private static Vector3? ReadVelocity(Entity grid)
    {
        if (grid.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static) return Vector3.Zero;
        if (!grid.Data.TryGet<RigidBodyData>(out var body)) return null;
        var velocity = body.LinearVelocity;
        return float.IsFinite(velocity.X) && float.IsFinite(velocity.Y) && float.IsFinite(velocity.Z) ? velocity : null;
    }

    private static Landing? ReadLanding(IPhysics? physics, Entity ship, ThrustSample thrust, GridMassReading mass)
    {
        if (physics is null || thrust.Gravity is not { Length: >= .05 } gravity) return null;
        var up = gravity.Scale(-1 / gravity.Length);
        var downLocal = -new Vector3((float)up.X, (float)up.Y, (float)up.Z);
        var transform = ship.Data.GetWorldTransform();
        var down = WorldTransform.TransformDirection(downLocal, transform);
        double clearance = ShipGroundWarning.ClearanceBelow(physics, ship, transform, downLocal, down, 500);
        double? sink = thrust.Velocity is { } speed ? speed.X * downLocal.X + speed.Y * downLocal.Y + speed.Z * downLocal.Z : null;
        double? stop = sink <= 0 ? 0 : null;
        bool cannotStop = false;
        if (sink is > 0 && (thrust.MassKg ?? mass.TotalKg) is > 0 and var loadedKg && thrust.Capacity is { } capacity)
        {
            double net = EngineeringAssessment.ForceAlong(capacity, up) / loadedKg - gravity.Length;
            stop = EngineeringAssessment.VerticalStoppingDistance(sink.Value, net);
            cannotStop = net <= 0;
        }
        return new(double.IsFinite(clearance) ? clearance : null, sink, stop, cannotStop);
    }
}
