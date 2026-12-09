using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;

namespace SE2TARIAN.Game;

internal readonly record struct ThrustSample(
    double? MassKg,
    DirectionalThrust? Capacity,
    ShipVector? Velocity,
    ShipVector? Gravity,
    double? ForceN, DirectionalThrust? ReportedCapacity = null);

internal static class ThrustTelemetry
{
    private const float ImpulsesPerSecond = 60;

    // Read on the grid's DCS scene thread. Capacity is the game's regular,
    // environment-adjusted limit and omits situational braking boosts.
    public static ThrustSample Read(Session session, Entity grid)
    {
        var data = grid.Data;
        var transform = data.GetWorldTransform();
        double? mass = data.TryGet<RigidBodyMassProperties>(out var massProperties) &&
            massProperties.InvMass > 0 && float.IsFinite(massProperties.Mass)
            ? massProperties.Mass : null;

        ShipVector? velocity = data.TryGet<RigidBodyData>(out var body)
            ? ToShipVector(WorldTransform.TransformDirectionInv(body.LinearVelocity, transform))
            : null;

        ShipVector? gravity = ReadUnopposedGravity(session, data, transform);
        var motion = grid.Components.OfType<GridPhysicsComponent>().FirstOrDefault()?.GridMotionType;
        bool anchored = motion == BodyArgs.Motion.Static || data.Has<ConnectedToStaticEntity>();
        bool hasLimits = data.TryGet<MaxThrustData>(out var limits);
        DirectionalThrust? capacity = null;
        if (hasLimits)
        {
            var positive = ToShipVector(limits.Regular.Positive);
            var negative = ToShipVector(limits.Regular.Negative);
            if (positive is { } p && negative is { } n &&
                p.X >= 0 && p.Y >= 0 && p.Z >= 0 && n.X >= 0 && n.Y >= 0 && n.Z >= 0)
                capacity = new DirectionalThrust(p, n);
        }

        // The game stores the impulse fed to ApplyLinearImpulse, after subtracting
        // any gravity compensation that the game applies via CustomGravity.
        double? force = null;
        if (data.TryGet<ActiveThrustData>(out var active))
            force = ToShipVector(active.ComputedThrustPerFrame)?.Length * ImpulsesPerSecond;
        else if (hasLimits && grid.Components.OfType<ThrustComponent>().Any())
            force = 0;

        return new ThrustSample(mass, anchored ? null : capacity, velocity, gravity, force, capacity);
    }

    private static ShipVector? ReadUnopposedGravity(Session session, DEntityContext data, WorldTransform transform)
    {
        var physics = session.SessionComponents.Components.OfType<IPhysics>().FirstOrDefault();
        if (physics is null)
            return null;
        float multiplier = physics.GravityMultiplier;
        if (!float.IsFinite(multiplier) || multiplier < 0)
            return null;

        // CustomGravity is mutated by the thrust job. Use the environmental
        // vector before compensation, or the world's stock fallback gravity.
        Vector3 worldGravity;
        if (data.TryGet<GravityEffectData>(out var environmentalGravity))
            worldGravity = environmentalGravity.GravitySum;
        else if (!data.Has<CustomGravity>())
            worldGravity = physics.GlobalGravity;
        else
            return null;

        return ToShipVector(WorldTransform.TransformDirectionInv(
            worldGravity * multiplier, transform));
    }

    private static ShipVector? ToShipVector(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)
            ? new ShipVector(value.X, value.Y, value.Z)
            : null;
}
