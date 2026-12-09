using System.Diagnostics;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Voxels.Components;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class Awareness
{
    private sealed record Sample(Session Session, AwarenessSnapshot Snapshot);
    private readonly record struct Scan(int Count, string? Nearest, double? Metres, bool Partial,
        int? NearestId = null, bool NearestStatic = false, IReadOnlyList<GridContact>? Contacts = null);

    private static Feature _feature = null!;
    private static Sample? _latest;
    private static Session? _client;
    private static int _radius = HudSettings.DefaultNearbyRadiusMetres;

    // Scene-thread state. Only the current client scene enters the sampler.
    private static Session? _samplingSession;
    private static Entity? _lastGrid;
    private static double _nextSample;
    private static double _nextScan;
    private static int _lastRadius;
    private static Scan? _lastScan;

    public static void Declare() => _feature = Feature.Define("TARIAN Awareness", feature =>
        feature.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(Awareness), nameof(SceneTickPostfix),
            args: [typeof(bool)]));

    public static void SetClient(Session? session) => Volatile.Write(ref _client, session);

    public static void SetRadius(int metres) => Volatile.Write(ref _radius, metres);

    public static AwarenessSnapshot? Read(object? session, HudMode mode)
    {
        var latest = Volatile.Read(ref _latest);
        return _feature.On && latest is not null && ReferenceEquals(latest.Session, session)
            && latest.Snapshot.Mode == mode ? latest.Snapshot : null;
    }

    private static void SceneTickPostfix(Scene __instance)
    {
        var session = Volatile.Read(ref _client);
        if (!_feature.On || session is null || !ReferenceEquals(session.Scene, __instance) || !__instance.IsCurrentThreadDCS())
            return;

        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        if (!ReferenceEquals(_samplingSession, session))
        {
            _samplingSession = session;
            _nextSample = 0;
            _nextScan = 0;
            _lastGrid = null;
            _lastScan = null;
            Log.Write("Awareness attached to the client simulation scene.");
        }
        if (now < _nextSample)
            return;

        _nextSample = now + 1;
        Volatile.Write(ref _latest, _feature.Run(() => Capture(session, now), null));
    }

    private static Sample? Capture(Session session, double now)
    {
        var components = session.SessionComponents.Components;
        var player = components.OfType<ClientPlayersSessionComponent>().FirstOrDefault()?.LocalPlayerController;
        var cockpit = player?.GetTopControllable<CockpitControllableComponent>();
        var character = player?.GetTopControllable<CharacterControllableComponent>();
        var target = cockpit?.Entity ?? character?.Entity;
        if (target is null)
        {
            _lastScan = null;
            return null;
        }

        var grid = cockpit?.Entity.TryGet<HierarchyComponent>()?.Parent;
        var mode = cockpit is null ? HudMode.OnFoot : HudMode.Cockpit;
        var position = target.Data.GetWorldTransform().Position;
        var environmentBody = grid ?? target;
        double? gravityG = environmentBody.Data.TryGet<GravityEffectData>(out var gravity)
            ? gravity.GravitySum.Length() / 9.80665 : null;
        string? atmosphere = environmentBody.Data.TryGet<AirData>(out var air)
            ? $"Air {air.Density:0.000} kg/m\u00B3" : null;

        var planets = components.OfType<PlanetTrackerSessionComponent>().FirstOrDefault();
        var planet = planets?.TryGetClosestPlanet(position);
        string? region = planet is { } location && location.Distance <= location.Planet.Component.MaxAltimeterRadius
            ? location.Planet.Component.Name : null;

        int radius = Volatile.Read(ref _radius);
        if (_lastScan is null || now >= _nextScan || radius != _lastRadius || !ReferenceEquals(_lastGrid, grid))
        {
            _nextScan = now + 2;
            _lastRadius = radius;
            _lastGrid = grid;
            _lastScan = ScanGrids(session, position, grid, radius);
        }

        var snapshot = new AwarenessSnapshot(mode, new WorldPosition(position.X, position.Y, position.Z),
            GridName(grid), region, gravityG, atmosphere, null,
            _lastScan.Value.Count, _lastScan.Value.Nearest, _lastScan.Value.Metres, _lastScan.Value.Partial,
            _lastScan.Value.NearestId, _lastScan.Value.NearestStatic, _lastScan.Value.Contacts);
        return new Sample(session, snapshot);
    }

    private static Scan ScanGrids(Session session, Vector3D position, Entity? ownGrid, int radius)
    {
        long started = Stopwatch.GetTimestamp();
        int examined = 0;
        int count = 0;
        var closest = new List<(Entity Grid, double Squared)>(3);
        bool partial = false;
        foreach (var grid in session.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++examined > 512 || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 2)
            {
                partial = true;
                break;
            }
            if (ReferenceEquals(grid, ownGrid))
                continue;

            double squared = (grid.Data.GetWorldTransform().Position - position).LengthSquared();
            if (!double.IsFinite(squared) || squared > (double)radius * radius)
                continue;

            count++;
            int index = 0;
            while (index < closest.Count && squared >= closest[index].Squared)
                index++;
            if (index >= 3)
                continue;
            if (closest.Count == 3)
                closest.RemoveAt(2);
            closest.Insert(index, (grid, squared));
        }

        if (closest.Count == 0)
            return new Scan(count, null, null, partial);

        var contacts = closest.Select(item => new GridContact(GridName(item.Grid) ?? "Unnamed grid",
            Math.Sqrt(item.Squared), item.Grid.Components.OfType<GridPhysicsComponent>().FirstOrDefault()?.GridMotionType
                == BodyArgs.Motion.Static, GridHelper.GetGridId(item.Grid.Data))).ToArray();
        var nearest = contacts[0];
        int id = GridHelper.GetGridId(closest[0].Grid.Data);
        return new Scan(count, nearest.IsStatic ? $"{nearest.Name} [static]" : nearest.Name, nearest.Metres, partial,
            id >= 0 ? id : null, nearest.IsStatic, contacts);
    }

    private static string? GridName(Entity? entity)
    {
        string? name = entity?.TryGet<CubeGridComponent>()?.DisplayName.EvaluateText();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}

