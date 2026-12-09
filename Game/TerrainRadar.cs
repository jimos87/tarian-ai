using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;

namespace SE2TARIAN.Game;

internal static class TerrainRadar
{
    internal const double TargetClearance = 40;
    private const int SampleCount = 8;

    internal sealed record Profile(double Range, double?[] Clearances)
    {
        internal double? Minimum => Clearances.Where(value => value.HasValue).DefaultIfEmpty().Min();
    }

    internal static Profile? Scan(IPhysics? physics, Entity ship, Entity cockpit, ShipVector? localGravity)
    {
        if (physics is null || localGravity is not { Length: >= .05 } gravity ||
            !ship.Data.TryGet<RigidBodyData>(out var body))
            return null;

        var transform = ship.Data.GetWorldTransform();
        var downLocal = new Vector3((float)gravity.X, (float)gravity.Y, (float)gravity.Z) / (float)gravity.Length;
        var down = WorldTransform.TransformDirection(downLocal, transform);
        float sink = Vector3.Dot(body.LinearVelocity, down);
        var course = body.LinearVelocity - down * sink;
        float groundSpeed = course.Length();
        if (!float.IsFinite(groundSpeed) || !float.IsFinite(sink))
            return null;
        if (groundSpeed < 2)
        {
            var forward = WorldTransform.TransformDirection(Vector3.Forward, cockpit.Data.GetWorldTransform());
            course = forward - down * Vector3.Dot(forward, down);
        }
        float courseLength = course.Length();
        if (!(courseLength > .01f))
            return null;
        course /= courseLength;

        float underside = ShipGroundWarning.HullDepth(ship, downLocal);

        float range = Math.Clamp(groundSpeed * 8, 120, 600);
        var samples = new double?[SampleCount];
        for (int i = 0; i < samples.Length; i++)
        {
            float ahead = range * i / (samples.Length - 1);
            float predictedDescent = groundSpeed >= 2 ? sink * Math.Min(8, ahead / groundSpeed) : 0;
            var origin = transform.Position + (Vector3D)(course * ahead + down * (predictedDescent - 200));
            double distance = ShipGroundWarning.Clearance(physics, ship.DEntity, origin, down, 600);
            if (double.IsFinite(distance))
                samples[i] = distance - 200 - underside;
        }

        return new Profile(range, samples);
    }
}
