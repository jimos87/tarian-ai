using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.Factions;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Relations;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class GridScanner
{
    internal const float Range = 500;
    internal sealed record Overlay(Session Server, Vector3D Min, Vector3D Max, string Caption, bool Hostile);
    private sealed record View(Vector3D Origin, Vector3 Forward, Vector3 Right, Vector3 Up, long Time);
    private static View? _view;
    private static Overlay? _overlay;
    private static Entity? _scanned, _ownShip;
    private static Vector3 _lockPoint;
    private static double _nextSample;
    private static int _requested;
    private static long _noticeTime;

    internal static Overlay? Read() => Volatile.Read(ref _overlay);
    internal static bool ShowNoContact => Stopwatch.GetElapsedTime(Interlocked.Read(ref _noticeTime)).TotalSeconds < 2;
    internal static void Request() => Interlocked.Exchange(ref _requested, 1);

    internal static void UpdateView(WorldTransform camera) => Volatile.Write(ref _view,
        new View(camera.Position, WorldTransform.TransformDirection(Vector3.Forward, camera),
            WorldTransform.TransformDirection(Vector3.Right, camera), WorldTransform.TransformDirection(Vector3.Up, camera),
            Stopwatch.GetTimestamp()));

    internal static void Clear()
    {
        _scanned = _ownShip = null;
        Volatile.Write(ref _overlay, null);
        Interlocked.Exchange(ref _requested, 0);
        Interlocked.Exchange(ref _noticeTime, 0);
    }

    internal static void Tick(Session server, Entity ship, DEntity? detectedHostile, double now)
    {
        if (!ReferenceEquals(_ownShip, ship))
        {
            _ownShip = ship;
            _scanned = null;
            Volatile.Write(ref _overlay, null);
        }
        bool pressed = Interlocked.Exchange(ref _requested, 0) != 0;
        if (!pressed && (_scanned is null || now < _nextSample))
            return;
        _nextSample = now + .2;
        if (pressed && _scanned is not null)
        {
            _scanned = null;
            Volatile.Write(ref _overlay, null);
            return;
        }
        var view = Volatile.Read(ref _view);
        if (view is null || Stopwatch.GetElapsedTime(view.Time).TotalSeconds >= .5 ||
            server.SessionComponents.Components.OfType<IPhysics>().FirstOrDefault() is not { } physics)
        {
            Volatile.Write(ref _overlay, null);
            return;
        }

        if (pressed)
        {
            if (FindContact(server, physics, ship, view, detectedHostile) is not { } contact)
            {
                Interlocked.Exchange(ref _noticeTime, Stopwatch.GetTimestamp());
                Log.Write("Grid scan · no visible grid near reticle or detected hostile within 500 m");
                return;
            }
            _scanned = contact.Grid;
            var lockedTransform = contact.Grid.Data.GetWorldTransform();
            _lockPoint = WorldTransform.TransformDirectionInv((Vector3)(contact.Hit.Position - lockedTransform.Position), lockedTransform);
            Interlocked.Exchange(ref _noticeTime, 0);
        }

        if (_scanned is not { } target || !EntityInternalSignalsApi.Constructed(target) ||
            target.TryGet<CubeGridComponent>() is not { } scannedGrid ||
            !target.Data.TryGet<BoundingBoxData>(out var bounds))
        {
            _scanned = null;
            Volatile.Write(ref _overlay, null);
            return;
        }

        var transform = target.Data.GetWorldTransform();
        var box = bounds.BoundingBox;
        var trackedPoint = transform.Position + (Vector3D)WorldTransform.TransformDirection(_lockPoint, transform);
        var delta = trackedPoint - view.Origin;
        double distance = delta.Length();
        float sightLength = (float)Math.Min(Range, distance + 1);
        if (!(distance is > .1 and <= Range) ||
            ShipGroundWarning.Trace(physics, ship.DEntity, view.Origin, (Vector3)(delta / distance),
                sightLength) is not { } sight || !sight.Body.Equals(target.DEntity))
        {
            Volatile.Write(ref _overlay, null);
            return;
        }

        Vector3D min = new(double.PositiveInfinity), max = new(double.NegativeInfinity);
        for (int corner = 0; corner < 8; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? box.Min.X : box.Max.X,
                (corner & 2) == 0 ? box.Min.Y : box.Max.Y, (corner & 4) == 0 ? box.Min.Z : box.Max.Z);
            var world = transform.Position + (Vector3D)WorldTransform.TransformDirection(point, transform);
            min = Vector3D.Min(min, world);
            max = Vector3D.Max(max, world);
        }
        var owner = ShipyardRegistry.Owner(scannedGrid);
        var player = server.TryGet<IdentitiesSessionComponent>()?.LocalIdentity ?? default;
        string relation = (long)owner == 0 || (long)player == 0 ? "UNKNOWN" :
            owner == player || server.TryGet<FactionsSessionComponent>()?.InSameFaction(player, owner) == true ? "FRIENDLY" :
            server.TryGet<RelationsSessionComponent>()?.GetRelationFromOwners(player, owner) switch
            {
                RelationState.Hostile => "HOSTILE", RelationState.NonHostile => "NEUTRAL", _ => "UNKNOWN"
            };
        string name = ShipyardRegistry.CleanName(scannedGrid.DisplayName.EvaluateText());
        if (name.Length == 0)
            name = "Unnamed grid";
        string caption = $"{relation} · {name} · {sight.Fraction * sightLength:0} m";
        Volatile.Write(ref _overlay, new Overlay(server, min, max, caption, relation == "HOSTILE"));
        if (pressed)
            Log.Write($"Grid scan · {caption}");
    }

    private static (Entity Grid, SweepQueryHit Hit)? FindContact(Session server, IPhysics physics, Entity ownShip,
        View view, DEntity? detectedHostile)
    {
        // A small rosette allows for narrow or hollow structures near the reticle.
        const float reticleSpread = .026f;
        Span<Vector3> directions = stackalloc Vector3[5]
        {
            view.Forward, view.Forward + view.Right * reticleSpread, view.Forward - view.Right * reticleSpread,
            view.Forward + view.Up * reticleSpread, view.Forward - view.Up * reticleSpread
        };
        foreach (var direction in directions)
        {
            if (ShipGroundWarning.Trace(physics, ownShip.DEntity, view.Origin, direction / direction.Length(), Range) is not { } hit)
                continue;
            foreach (var grid in server.GetEntitiesOfType<CubeGridComponent>())
                if (grid.DEntity.Equals(hit.Body))
                    return (grid, hit);
        }

        if (detectedHostile is not { } hostileId)
            return null;
        foreach (var grid in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!grid.DEntity.Equals(hostileId) || !grid.Data.TryGet<BoundingBoxData>(out var bounds))
                continue;
            var transform = grid.Data.GetWorldTransform();
            var centre = transform.Position + (Vector3D)WorldTransform.TransformDirection(bounds.BoundingBox.Center, transform);
            var offset = centre - view.Origin;
            double distance = offset.Length();
            if (distance is > .1 and <= Range &&
                ShipGroundWarning.Trace(physics, ownShip.DEntity, view.Origin, (Vector3)(offset / distance), (float)distance) is { } hit &&
                hit.Body.Equals(hostileId))
                return (grid, hit);
            break;
        }
        return null;
    }
}
