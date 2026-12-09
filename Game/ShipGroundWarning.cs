using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Sound;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Signals;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ShipGroundWarning
{
    internal const float LowClearanceMetres = 100;
    internal enum Warning { None, HostileContact, LowClearance, SinkRate, TerrainAhead, PullUp }

    private static Entity? _ship;
    private static SoundBlockServerComponent? _playing;
    private static Warning _warning;
    private static double _nextSound;
    private static string? _lastSoundFailure;

    internal static void ClearScene(Scene scene, double now)
    {
        if (ReferenceEquals(_ship?.Scene, scene))
            UpdateSound(null, Warning.None, now);
    }

    internal static Warning Read(IPhysics? physics, Entity ship, Entity cockpit, ShipVector? localGravity, bool secured)
    {
        if (secured || physics is null || localGravity is not { Length: >= .05 } gravity ||
            !ship.Data.TryGet<RigidBodyData>(out var body))
            return Warning.None;

        var transform = ship.Data.GetWorldTransform();
        var downLocal = new Vector3((float)gravity.X, (float)gravity.Y, (float)gravity.Z) / (float)gravity.Length;
        var down = WorldTransform.TransformDirection(downLocal, transform);
        var velocity = body.LinearVelocity;
        float speed = velocity.Length();
        if (!float.IsFinite(speed) || speed < .5f)
            return Warning.None;

        float sink = Vector3.Dot(velocity, down);
        var position = transform.Position;
        if (ShipSafetySystem.QuietLowLevelAlerts)
        {
            if (sink < 4) return Warning.None;
            double height = ClearanceBelow(physics, ship, transform, downLocal, down, 180);
            double seconds = height / sink;
            return seconds <= 2.8 ? Warning.PullUp : seconds <= 7 ? Warning.SinkRate : Warning.None;
        }
        double pathSeconds = speed >= 4
            ? Clearance(physics, ship.DEntity, position, velocity / speed, Math.Min(600, speed * 6)) / speed
            : double.PositiveInfinity;
        if (pathSeconds <= 2.8)
            return Warning.PullUp;

        double clearance = ClearanceBelow(physics, ship, transform, downLocal, down, 180);
        if (sink > 1.5 && clearance / sink <= 2.8)
            return Warning.PullUp;

        var cockpitTransform = cockpit.Data.GetWorldTransform();
        var nose = WorldTransform.TransformDirection(Vector3.Forward, cockpitTransform);
        float forwardSpeed = Vector3.Dot(velocity, nose);
        if (Vector3.Dot(nose, down) > 0 && forwardSpeed > .15f &&
            Trace(physics, ship.DEntity, cockpitTransform.Position, nose, Math.Clamp(speed * 6, LowClearanceMetres, 600)) is { } hit &&
            hit.Normal.LengthSquared() is > .5f and < 1.5f)
        {
            // Measure closure perpendicular to the surface, so a sloped ridge counts even during level flight.
            var normal = hit.Normal / hit.Normal.Length();
            var localNormal = WorldTransform.TransformDirectionInv(-normal, transform);
            var offset = (Vector3)(transform.Position - hit.Position);
            float gap = Vector3.Dot(offset, normal) - HullDepth(ship, localNormal);
            double noseSeconds = EngineeringAssessment.TerrainClosureSeconds(gap, -Vector3.Dot(velocity, normal), forwardSpeed);
            if (noseSeconds <= 2.8)
                return Warning.PullUp;
            if (double.IsFinite(noseSeconds))
                return Warning.TerrainAhead;
        }
        if (pathSeconds <= 6)
            return Warning.TerrainAhead;
        if (sink >= 4 && clearance / sink <= 7)
            return Warning.SinkRate;

        return clearance < LowClearanceMetres ? Warning.LowClearance : Warning.None;
    }

    internal static double ClearanceBelow(IPhysics physics, Entity ship, WorldTransform transform,
        Vector3 downLocal, Vector3 down, float distance)
    {
        float hullDepth = HullDepth(ship, downLocal);
        return Math.Max(0, Clearance(physics, ship.DEntity, transform.Position, down, distance + hullDepth) - hullDepth);
    }

    internal static float HullDepth(Entity ship, Vector3 downLocal)
    {
        if (!ship.Data.TryGet<BoundingBoxData>(out var bounds))
            return 0;
        var box = bounds.BoundingBox;
        return Math.Max(0, Vector3.Dot(box.Center, downLocal) + Vector3.Dot(Vector3.Abs(downLocal), box.Size * .5f));
    }

    internal static double Clearance(IPhysics physics, DEntity ship, Vector3D position, Vector3 direction, float distance) =>
        Trace(physics, ship, position, direction, distance) is { } hit ? hit.Fraction * distance : double.PositiveInfinity;

    internal static SweepQueryHit? Trace(IPhysics physics, DEntity ship, Vector3D position, Vector3 direction, float distance)
    {
        var args = RayCastArgs.CreateFromDirection(position, direction, distance);
        var hits = new Buffer<SweepQueryHit>(1, Allocator.Heap);
        try
        {
            args.IgnoredEntities = new Buffer<DEntity>(1, Allocator.Heap);
            args.IgnoredEntities.Add(ship);
            physics.CastRay(hits.GetReference(), in args, CollisionPreset.Closest);
            foreach (var hit in hits)
                if (hit.Fraction >= 0 && hit.Fraction <= 1)
                    return hit;
            return null;
        }
        finally
        {
            hits.Dispose();
            args.Dispose();
        }
    }

    internal static void UpdateSound(Entity? ship, Warning warning, double now)
    {
        bool hostile = warning == Warning.HostileContact;
        string channel = hostile ? "IFF" : "GPWS";
        if (!ReferenceEquals(_ship, ship) || warning != _warning)
        {
            if (_playing is { } old && EntityInternalSignalsApi.Constructed(old.Entity))
                old.ClearState();
            _playing = null;
            _ship = ship;
            _warning = warning;
            _nextSound = 0;
            _lastSoundFailure = null;
            if (warning != Warning.None)
                Log.Write($"{channel} · {ship?.DEntity} · {Label(warning)}");
        }

        if (warning == Warning.None || CockpitVoice.HasClip(CockpitVoice.ForWarning(warning)) ||
            now < _nextSound || _playing is { IsPlaying: true } ||
            ship?.TryGet<CubeGridComponent>() is not { } grid)
            return;
        _nextSound = now + (hostile ? 12 : 4);
        string tag = warning switch
        {
            Warning.PullUp => "[GPWS PULL UP]",
            Warning.SinkRate => "[GPWS SINK RATE]",
            Warning.HostileContact => "[HOSTILE]",
            _ => "[GPWS TERRAIN]"
        };
        SoundBlockServerComponent? generic = null;
        SoundBlockServerComponent? specific = null;
        int found = 0, tagged = 0, unavailable = 0, empty = 0, busy = 0;
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        for (int i = 0; i < blocks.Length; i++)
        {
            var entity = blocks[i]?.Entity;
            if (entity?.TryGet<SoundBlockServerComponent>() is not { } sound)
                continue;
            found++;
            var functional = entity.TryGet<FunctionalBlockComponent>();
            string name = functional?.DisplayName.RawText ?? "";
            if (string.IsNullOrWhiteSpace(name))
                name = functional?.DisplayName.EvaluateText() ?? "";
            bool matches = name.Contains(tag, StringComparison.OrdinalIgnoreCase);
            bool fallback = !hostile && name.Contains("[GPWS]", StringComparison.OrdinalIgnoreCase);
            if (!matches && !fallback)
                continue;
            tagged++;
            if (entity.TryGet<PowerableBlockComponent>() is { } power && (!power.Enabled || !power.Functional))
            {
                unavailable++;
                continue;
            }
            if (sound.Sounds.Count == 0)
            {
                empty++;
                continue;
            }
            if (sound.IsPlaying)
            {
                busy++;
                continue;
            }
            if (matches)
            {
                specific = sound;
                break;
            }
            generic ??= sound;
        }
        _playing = specific ?? generic;
        if (_playing is { } selected)
        {
            selected.RequestPlay();
            if (selected.IsPlaying)
            {
                _lastSoundFailure = null;
                Log.Write($"{channel} · {Label(warning)} · sound block {selected.Entity.DEntity} · play accepted");
                return;
            }
            _playing = null;
        }
        string allowedTags = hostile ? tag : $"{tag} or [GPWS]";
        string failure = $"{channel} audio · grid {ship.DEntity} · {allowedTags} · {found} sound blocks, " +
            $"{tagged} matching, {unavailable} disabled or damaged, {empty} without selected clips, {busy} already playing" +
            (specific is not null || generic is not null ? " · play request did not start" : "");
        if (_lastSoundFailure != failure)
            Log.Write(failure);
        _lastSoundFailure = failure;
    }

    internal static string Label(Warning warning) => warning switch
    {
        Warning.PullUp => "PULL UP",
        Warning.SinkRate => "SINK RATE",
        Warning.TerrainAhead => "TERRAIN AHEAD",
        Warning.LowClearance => "LOW TERRAIN CLEARANCE",
        Warning.HostileContact => "HOSTILE GRID",
        _ => ""
    };
}
