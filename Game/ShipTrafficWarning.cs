using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;

namespace SE2TARIAN.Game;

internal static class ShipTrafficWarning
{
    internal sealed record Advisory(string Resolution, string Vessel, double Range, double Seconds, DEntity Grid);

    internal static Advisory? Read(Session server, Entity ship, Entity cockpit, ShipVector? gravity, IPhysics? physics)
    {
        if (!ship.Data.TryGet<RigidBodyData>(out var ownBody))
            return null;

        var shipTransform = ship.Data.GetWorldTransform();
        var seat = cockpit.Data.GetWorldTransform();
        var forward = WorldTransform.TransformDirection(Vector3.Forward, seat);
        var up = gravity is { Length: >= .05 } g
            ? -WorldTransform.TransformDirection(new Vector3((float)g.X, (float)g.Y, (float)g.Z) / (float)g.Length, shipTransform)
            : WorldTransform.TransformDirection(Vector3.Up, seat);
        double ownRadius = GridRadius(ship);
        long start = Stopwatch.GetTimestamp();
        int scanned = 0;
        Advisory? best = null;
        foreach (var other in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++scanned > 512 || (scanned % 16 == 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds > 2))
                break;
            if (ReferenceEquals(other, ship) ||
                other.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Dynamic ||
                other.Data.Has<ConnectedToStaticEntity>() ||
                !other.Data.TryGet<RigidBodyData>(out var otherBody))
                continue;

            var offset = other.Data.GetWorldTransform().Position - shipTransform.Position;
            if (offset.LengthSquared() > TrafficPrediction.ScanRangeMetres * TrafficPrediction.ScanRangeMetres)
                continue;
            var relative = otherBody.LinearVelocity - ownBody.LinearVelocity;
            var conflict = TrafficPrediction.Conflict(new(offset.X, offset.Y, offset.Z),
                new(relative.X, relative.Y, relative.Z), V(forward), V(up), ownRadius + GridRadius(other) + 15);
            if (conflict is not { } hit || best is not null && hit.Seconds >= best.Seconds)
                continue;

            // Stable opposite tie-break on the same level, where persistent grid IDs are available.
            int ownId = GridHelper.GetGridId(ship.Data);
            int otherId = GridHelper.GetGridId(other.Data);
            bool dive = hit.Height > 2 || (Math.Abs(hit.Height) <= 2 && ownId >= 0 && otherId >= 0 && ownId > otherId);
            string name = other.TryGet<CubeGridComponent>()?.DisplayName.EvaluateText() ?? "Unknown vessel";
            best = new(dive ? "DIVE" : "CLIMB", name, offset.Length(), hit.Seconds, other.DEntity);
        }

        if (best is { Resolution: "DIVE" } && gravity is { Length: >= .05 })
        {
            const float diveClearance = ShipGroundWarning.LowClearanceMetres;
            if (physics is null ||
                ShipGroundWarning.ClearanceBelow(physics, ship, shipTransform,
                    WorldTransform.TransformDirectionInv(-up, shipTransform), -up, diveClearance) < diveClearance)
                best = best with { Resolution = "CLIMB" };
        }
        return best;
    }

    private static ShipVector V(Vector3 value) => new(value.X, value.Y, value.Z);
    private static double GridRadius(Entity grid) =>
        grid.Data.TryGet<BoundingBoxData>(out var bounds) ? bounds.BoundingBox.Size.Length() * .5 : 5;
}
