using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class EngineeringTelemetry
{
    private sealed record World(Session Client, Session Server, string? Container, string? Key);
    private sealed record Target(World World, Entity ServerGrid, Entity Cockpit);
    private sealed record Sample(Target Target, double SampledAt, EngineeringSnapshot Snapshot);
    private sealed record DockedShip(Entity Cockpit, DepartureView Departure);
    private sealed record DockedReadings(World World, DepartureView[] Ships);

    private static Feature _feature = null!;
    private static World? _world;
    private static Target? _target;
    private static Sample? _latest;
    private static World? _dockedWorld;
    private static readonly Dictionary<Entity, DockedShip> DockedShips = new();
    private static DockedReadings? _dockedReadings;
    private static Target? _startupRequest;
    private static double _nextStartupRead, _nextTurnaroundPulse;
    private static bool _startupShown;

    internal static void RequestStartup() => Interlocked.Exchange(ref _startupRequest, Volatile.Read(ref _target));

    internal static void RequestGridScan()
    {
        if (Volatile.Read(ref _target) is { } target && ReferenceEquals(target.World, Volatile.Read(ref _world)))
            GridScanner.Request();
    }

    internal static void CycleCockpitPage()
    {
        if (Volatile.Read(ref _target) is { } target && ReferenceEquals(target.World, Volatile.Read(ref _world)))
            CockpitDisplays.Cycle(target.Cockpit);
        else
            Log.Write("Cockpit page request ignored · no active cockpit");
    }

    internal static bool ResetCockpitDisplays()
    {
        if (Volatile.Read(ref _target) is not { } target || !ReferenceEquals(target.World, Volatile.Read(ref _world)))
            return false;
        CockpitDisplays.ResetToFlight(target.Cockpit);
        return true;
    }

    internal static bool IsCurrentServer(Session session) =>
        ReferenceEquals(Volatile.Read(ref _world)?.Server, session);

    public static Entity? ReadControlledGrid(object? client)
    {
        var world = Volatile.Read(ref _world);
        var target = Volatile.Read(ref _target);
        return world is not null && ReferenceEquals(world.Client, client) && ReferenceEquals(target?.World, world)
            ? target?.ServerGrid : null;
    }

    private static double _nextServerRead;

    public static void Declare() => _feature = Feature.Define("TARIAN Engineering Intelligence", feature =>
    {
        CockpitDisplays.Declare(feature);
        ShipStartup.Declare(feature);
        feature.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(EngineeringTelemetry), nameof(SceneTickPostfix),
            args: [typeof(bool)]);
    });

    public static void SetSessions(Session? client, Session? server, string? container = null)
    {
        var world = Volatile.Read(ref _world);
        if (client is null || server is null || ReferenceEquals(client, server))
        {
            Volatile.Write(ref _world, null);
            return;
        }
        if (world is null || !ReferenceEquals(world.Client, client) || !ReferenceEquals(world.Server, server) || world.Container != container)
            Volatile.Write(ref _world, new World(client, server, container, MemoryIdentity.Compose(container)));
    }

    public static EngineeringSnapshot? Read(object? client)
    {
        var world = Volatile.Read(ref _world);
        var target = Volatile.Read(ref _target);
        var sample = Volatile.Read(ref _latest);
        return _feature.On && world is not null && ReferenceEquals(world.Client, client)
            && ReferenceEquals(target?.World, world) && sample is not null
            && ReferenceEquals(sample.Target, target) && SecondsNow() - sample.SampledAt < 3
            ? sample.Snapshot : null;
    }

    internal static DepartureView[] ReadDocked(object? client)
    {
        var world = Volatile.Read(ref _world);
        var readings = Volatile.Read(ref _dockedReadings);
        return world is not null && ReferenceEquals(world.Client, client) && ReferenceEquals(readings?.World, world)
            ? readings!.Ships : [];
    }

    internal static DepartureView? ReadDeparture(object? client) =>
        Read(client)?.Departure ?? ReadDocked(client).FirstOrDefault();

    private static void SceneTickPostfix(Scene __instance)
    {
        var world = Volatile.Read(ref _world);
        if (!_feature.On || !__instance.IsCurrentThreadDCS())
            return;
        if (world is null)
        {
            GridScanner.Clear();
            _feature.Run(() => ShipGroundWarning.ClearScene(__instance, SecondsNow()));
            ShipSafetySystem.SetPilot(null, default, default);
            _feature.Run(() => CockpitDisplays.Release(__instance));
            _feature.Run(() => ShipWarningLights.Release(__instance));
            BaseDisplays.Release(__instance);
            QraLights.Release(__instance);
            return;
        }
        if (ReferenceEquals(__instance, world.Server.Scene))
        {
            Hooks.SampleResearch(world.Server, world.Container, SecondsNow());
            _feature.Run(() => ReadServer(world));
        }
    }

    private static void ReadServer(World world)
    {
        double now = SecondsNow();
        var previous = Volatile.Read(ref _target);
        DrillRadiusOverlay.Update(world.Server,
            previous is not null && ReferenceEquals(previous.World, world) &&
            Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(previous.Cockpit) &&
            previous.Cockpit.TryGet<SeatComponent>()?.Pilot is not null ? previous.ServerGrid : null);
        if (previous is not null && ReferenceEquals(previous.World, world) &&
            Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(previous.Cockpit) &&
            previous.Cockpit.TryGet<SeatComponent>()?.Pilot is not null)
            GridScanner.Tick(world.Server, previous.ServerGrid,
                Volatile.Read(ref _latest) is { } sample && ReferenceEquals(sample.Target, previous)
                    ? sample.Snapshot.Hostile?.Grid : null, now);
        var requested = Interlocked.Exchange(ref _startupRequest, null);
        if (previous is not null && ReferenceEquals(previous.World, world) &&
            (requested == previous || ShipStartup.HasPage(previous.ServerGrid) || _startupShown) &&
            (requested == previous || now >= _nextStartupRead) && ReferenceEquals(FindSeat(world, previous), previous))
        {
            _nextStartupRead = now + .125;
            if (requested == previous)
            {
                ShipWarningLights.Release(world.Server.Scene);
                var dock = Volatile.Read(ref _latest) is { } previousSample && ReferenceEquals(previousSample.Target, previous)
                    ? previousSample.Snapshot.Departure?.Turnaround : null;
                if (dock?.Id is { } berth)
                    FlightDeparture.Submit(berth, dock.Phase is "Active" or "Starting" ? "EndTurnaround" : "StartTurnaround");
                else
                    ShipStartup.Toggle(previous.ServerGrid, ThrustTelemetry.Read(world.Server, previous.ServerGrid).Gravity?.Length is not < .05);
            }
            var page = ShipStartup.Tick(previous.ServerGrid);
            _startupShown = page is not null;
            if (Volatile.Read(ref _latest)?.Snapshot is { } cached)
                CockpitDisplays.Update(world.Server.Scene, previous.Cockpit, cached, page);
        }
        ShipWarningLights.Tick(world.Server.Scene, previous is not null && ReferenceEquals(previous.World, world) &&
            Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(previous.Cockpit) &&
            previous.Cockpit.TryGet<SeatComponent>()?.Pilot is not null && !ShipStartup.IsParked(previous.ServerGrid)
                ? previous.ServerGrid : null, now);
        if (now >= _nextTurnaroundPulse)
        {
            _nextTurnaroundPulse = now + .1;
            ShipStartup.PulseTurnaround(world.Server.Scene, now);
        }
        if (now < _nextServerRead && (previous is null || (ReferenceEquals(previous.World, world) &&
            Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(previous.Cockpit) &&
            previous.Cockpit.TryGet<SeatComponent>()?.Pilot is not null)))
            return;
        _nextServerRead = now + 1;


        var target = FindSeat(world, previous);
        Volatile.Write(ref _target, target);
        UpdateDockedShips(world, target?.ServerGrid, now);
        if (target is null)
        {
            if (world.Key is { } key) FlightCertification.Tick(key, null, null, default, default, null, true, now);
            GridScanner.Clear();
            ShipGroundWarning.UpdateSound(null, ShipGroundWarning.Warning.None, now);
            ShipSafetySystem.SetPilot(null, default, default);
            CockpitDisplays.Release(world.Server.Scene);
            ShipWarningLights.Release(world.Server.Scene);
            Volatile.Write(ref _latest, null);
            return;
        }

        var physics = world.Server.SessionComponents.Components.OfType<IPhysics>().FirstOrDefault();
        ShipSafetySystem.SetPilot(world.Server.Scene, target.ServerGrid.DEntity,
            physics is null ? default : physics.GlobalGravity * physics.GravityMultiplier);
        if (!ReferenceEquals(previous?.ServerGrid, target.ServerGrid))
            ShipStartup.TagStandbyBattery(target.ServerGrid);
        var snapshot = Capture(world.Server, target.ServerGrid, target.Cockpit, physics, now, world.Key);
        if (snapshot?.Departure is { Turnaround.Phase: not null } departure)
            DockedShips[target.ServerGrid] = new(target.Cockpit, departure);
        else
            DockedShips.Remove(target.ServerGrid);
        PublishDocked(world);
        ShipWarningLights.Refresh(world.Server.Scene, target.ServerGrid, snapshot);
        if (snapshot?.Hostile is { } hostile && Volatile.Read(ref _latest)?.Snapshot.Hostile?.Grid != hostile.Grid)
            Log.Write($"IFF · hostile grid {hostile.Name} · {hostile.Range:0} m");
        if (snapshot?.Traffic is { } traffic)
        {
            var previousTraffic = Volatile.Read(ref _latest)?.Snapshot.Traffic;
            if (previousTraffic?.Grid != traffic.Grid || previousTraffic.Resolution != traffic.Resolution)
                Log.Write($"TCAS · {traffic.Resolution} · {traffic.Vessel} · {traffic.Range:0} m · closest pass in {traffic.Seconds:0.0} s");
        }
        if (snapshot is not null && !ReferenceEquals(previous, target))
            Log.Write($"Engineering telemetry · occupied cockpit {target.Cockpit.DEntity} · {snapshot.GridName}");
        Volatile.Write(ref _latest, snapshot is null ? null : new Sample(target, now, snapshot));
        if (snapshot is null)
        {
            CockpitDisplays.Release(world.Server.Scene);
            return;
        }
        CockpitDisplays.Update(world.Server.Scene, target.Cockpit, snapshot, ShipStartup.Tick(target.ServerGrid));
    }

    private static void UpdateDockedShips(World world, Entity? occupiedGrid, double now)
    {
        if (!ReferenceEquals(_dockedWorld, world))
        {
            DockedShips.Clear();
            _dockedWorld = world;
        }
        foreach (var (entity, tracked) in DockedShips.ToArray())
        {
            if (ReferenceEquals(entity, occupiedGrid)) continue;
            if (EngineeringGrid.Validate(world.Server, entity)?.TryGet<CubeGridComponent>() is not { } grid)
            {
                DockedShips.Remove(entity);
                continue;
            }
            var departure = IffService.IdentifyDeparture(entity, FlightDeparture.Capture(world.Server, tracked.Cockpit, grid,
                grid.DisplayName.EvaluateText(), EngineeringGrid.ReadMass(entity), ResourceTelemetry.Capture(grid),
                ThrustTelemetry.Read(world.Server, entity), IsSecured(entity), now));
            if (departure.Turnaround?.Phase is null)
                DockedShips.Remove(entity);
            else
            {
                DockedShips[entity] = tracked with { Departure = departure };
                if (departure.Turnaround.Phase == "Starting") ShipStartup.Tick(entity);
            }
        }
        if (occupiedGrid is null) PublishDocked(world);
    }

    private static void PublishDocked(World world) => Volatile.Write(ref _dockedReadings,
        new DockedReadings(world, DockedShips.Values.Reverse().Select(ship => ship.Departure).ToArray()));

    private static bool IsSecured(Entity entity) => entity.Data.Has<ConnectedToStaticEntity>() ||
        entity.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;

    private static Target? FindSeat(World world, Target? previous)
    {
        var player = world.Server.TryGet<IdentitiesSessionComponent>()?.LocalIdentity;
        if (player is null || (long)player.Value == 0)
            return null;
        if (ReferenceEquals(previous?.World, world) &&
            Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(previous!.Cockpit) &&
            previous.Cockpit.TryGet<SeatComponent>()?.Pilot?.TryGet<OwnershipComponent>()?.Owner == player &&
            ReferenceEquals(previous.Cockpit.TryGet<CubeBlockComponent>()?.Grid?.Entity, previous.ServerGrid))
            return previous;

        foreach (var entity in world.Server.GetEntitiesOfType<SeatComponent>())
        {
            if (entity.TryGet<CockpitComponent>() is null ||
                entity.TryGet<SeatComponent>()?.Pilot?.TryGet<OwnershipComponent>()?.Owner != player ||
                entity.TryGet<CubeBlockComponent>()?.Grid?.Entity is not { } grid)
                continue;
            return new Target(world, grid, entity);
        }
        return null;
    }

    private static EngineeringSnapshot? Capture(Session server, Entity pairedGrid, Entity cockpit, IPhysics? physics, double now, string? certificationKey)
    {
        var entity = EngineeringGrid.Validate(server, pairedGrid);
        var grid = entity?.TryGet<CubeGridComponent>();
        if (entity is null || grid is null)
            {
            if (certificationKey is { } missingKey) FlightCertification.Tick(missingKey, null, null, default, default, null, true, now);
            return null;
        }

        var mass = EngineeringGrid.ReadMass(entity);
        var resources = ResourceTelemetry.Capture(grid);
        var thrust = ThrustTelemetry.Read(server, entity);
        bool secured = IsSecured(entity);
        if (certificationKey is { } key)
            FlightCertification.Tick(key, entity, grid, thrust, resources, mass.CargoKg, secured, now);
        var warning = CockpitAlerts.GpwsEnabled ?
            ShipGroundWarning.Read(physics, entity, cockpit, thrust.Gravity, secured || ShipStartup.HasPage(entity) &&
                thrust.Velocity is not { Length: > 1 }) : ShipGroundWarning.Warning.None;
        var hostile = ShipHostileWarning.Read(server, entity);
        var audio = hostile is not null && warning == ShipGroundWarning.Warning.None
            ? ShipGroundWarning.Warning.HostileContact : warning;
        ShipGroundWarning.UpdateSound(entity, audio, now);
        var traffic = !CockpitAlerts.TcasEnabled || secured || warning == ShipGroundWarning.Warning.PullUp ? null :
            ShipTrafficWarning.Read(server, entity, cockpit, thrust.Gravity, physics);
        if (traffic is not null && ShipSafetySystem.QuietLowLevelAlerts)
            traffic = traffic with { Resolution = "TRAFFIC" };
        FlightEstimate estimate = thrust.MassKg is double physicsMass && thrust.Capacity is { } capacity
            && thrust.Gravity is { } gravity && thrust.Velocity is { } velocity
            ? EngineeringAssessment.Estimate(physicsMass, capacity, gravity, velocity) : default;
        string shipName = grid.DisplayName.EvaluateText();
        var departure = IffService.IdentifyDeparture(entity,
            FlightDeparture.Capture(server, cockpit, grid, shipName, mass, resources, thrust, secured, now));
        if (certificationKey is { } orderKey && CockpitDisplays.IsMiningVessel(shipName, departure.IffSquawk))
            departure = departure with { MiningOrder = FactoryProduction.Read(orderKey)?.MiningOrder };
        bool UsesPage(CockpitDisplays.Page page) => CockpitDisplays.UsesPage(cockpit, shipName, departure.IffSquawk, page);
        var terrain = UsesPage(CockpitDisplays.Page.Radar) || UsesPage(CockpitDisplays.Page.Survey) || DisplayRouting.Wants("Radar")
            ? TerrainRadar.Scan(physics, entity, cockpit, thrust.Gravity) : null;
        var operations = CockpitOperations.Read(UsesPage, server, entity, grid, physics, thrust, mass, estimate);
        return new EngineeringSnapshot(shipName, mass.TotalKg, mass.CargoKg,
            thrust.ForceN, estimate, resources.BatteryStoredMWh, resources.BatteryCapacityMWh,
            resources.BatteryChargeMW, resources.BatteryDischargeMW, resources.HydrogenFraction, resources.OxygenFraction,
            mass.ScanLimited || resources.Partial, ShipSafetySystem.Read(), warning, traffic, terrain, hostile,
            ReadAttitude(entity, cockpit, thrust.Gravity) with
            {
                PlanarSpeedKph = thrust.Velocity is { } local ?
                    Math.Sqrt(local.X * local.X + local.Z * local.Z) * 3.6 : null
            }, departure, operations, certificationKey is { } readKey ? FlightCertification.Status(readKey) : null);
    }

    private static FlightAttitude ReadAttitude(Entity ship, Entity cockpit, ShipVector? gravity)
    {
        var transform = cockpit.Data.GetWorldTransform();
        var nose = WorldTransform.TransformDirection(Vector3.Forward, transform);
        var right = WorldTransform.TransformDirection(Vector3.Right, transform);
        var cabinUp = WorldTransform.TransformDirection(Vector3.Up, transform);
        bool hasGravity = gravity is { Length: >= .05 };
        var horizonUp = Vector3.Up;
        if (gravity is { Length: >= .05 } g)
        {
            var localUp = -new Vector3((float)g.X, (float)g.Y, (float)g.Z) / (float)g.Length;
            horizonUp = WorldTransform.TransformDirection(localUp, ship.Data.GetWorldTransform());
        }

        // Project a fixed world axis onto the gravity horizon to make yaw repeatable.
        var northAxis = Math.Abs(Vector3.Dot(Vector3.Forward, horizonUp)) < .999f ? Vector3.Forward : Vector3.Right;
        var north = northAxis - horizonUp * Vector3.Dot(northAxis, horizonUp);
        float northLength = north.Length();
        north = northLength > .001f ? north / northLength : Vector3.Zero;
        var east = Vector3.Cross(north, horizonUp);
        var velocity = ship.Data.TryGet<RigidBodyData>(out var body) ? body.LinearVelocity : new Vector3(float.NaN);
        return EngineeringAssessment.Attitude(Vector3.Dot(nose, horizonUp), Vector3.Dot(right, horizonUp),
            Vector3.Dot(cabinUp, horizonUp), Vector3.Dot(nose, north), Vector3.Dot(nose, east),
            Vector3.Dot(velocity, nose), Vector3.Dot(velocity, cabinUp), velocity.Length(),
            Vector3.Dot(velocity, horizonUp), hasGravity);
    }

    private static double SecondsNow() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}
