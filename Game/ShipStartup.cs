using System.Diagnostics;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lights;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ShipStartup
{
    private static readonly ColorLinear ParkedColor = new(1f, .26f, .03f);
    private static readonly ConditionalWeakTable<Entity, Sequence> Ships = new();
    private sealed record OriginalLight(ColorLinear Color, float Brightness);
    private static readonly ConditionalWeakTable<LightComponent, OriginalLight> ParkedLights = new();
    private const double BootSeconds = 4;
    private const string StandbyTag = "[APU]";

    internal static void Declare(Feature feature) => feature.Postfix(typeof(LightComponent), "Serialize",
        typeof(ShipStartup), nameof(PreserveLightColor), args: [typeof(LightObjectBuilder)]);

    private static void PreserveLightColor(LightComponent __instance, LightObjectBuilder __0)
    {
        QraLights.Preserve(__instance, __0);
        if (BerthSignals.TryReadOriginal(__instance, out var signalColor, out var signalBrightness))
        {
            __0.LightColor = signalColor;
            __0.LightBrightness = signalBrightness;
        }
        ShipWarningLights.Preserve(__instance, __0);
        if (ParkedLights.TryGetValue(__instance, out var original))
        {
            if (__0.LightColor.Equals(ParkedColor)) __0.LightColor = original.Color;
            __0.LightBrightness = original.Brightness;
        }
    }

    private sealed class Sequence
    {
        public (PowerableBlockComponent Block, bool Enabled)[] Thrusters = [];
        public (ResourceContainerComponent Block, ContainerMode Mode)[] Batteries = [];
        public ResourceContainerComponent? Standby;
        public (LightComponent Block, ColorLinear Color)[] Lights = [];
        public long Started;
        public int BatteriesStarted;
        public bool Parked;
        public bool Turnaround;
        public long Ready;
        public long Refused;
    }

    internal static void TagStandbyBattery(Entity ship)
    {
        if (ship.TryGet<GridPhysicsComponent>()?.GridMotionType is not { } motion ||
            motion == BodyArgs.Motion.Static || ship.TryGet<CubeGridComponent>() is not { } grid)
            return;

        FunctionalBlockComponent? best = null;
        double mostCharge = -1;
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        for (int i = 0; i < blocks.Length; i++)
        {
            if (blocks[i]?.Entity.TryGet<FunctionalBlockComponent>() is not { } block)
                continue;
            foreach (var component in block.Entity.Components)
            {
                if (component is not ResourceContainerComponent store || !ResourceTelemetry.Matches(store, StorageExperiment.Battery))
                    continue;
                if (IsTagged(block))
                    return;
                double charge = (double)store.CurrentChargeValue;
                if (block is PowerableBlockComponent { Enabled: true, Functional: true } && charge > mostCharge)
                {
                    best = block;
                    mostCharge = charge;
                }
            }
        }
        if (best is null)
            return;
        best.DisplayName = $"{StandbyTag} {BlockName(best)}".TrimEnd();
        Log.Write($"Ship startup · {ship.DEntity} · tagged standby battery {best.Entity.DEntity}");
    }

    internal static bool BeginTurnaround(Entity ship, bool inGravity, bool tintLights = true)
    {
        Toggle(ship, inGravity, parkOnly: true, tintLights: tintLights);
        if (!Ships.TryGetValue(ship, out var sequence) || !sequence.Parked || sequence.Started != 0) return false;
        sequence.Turnaround = true;
        SelectParkedThrusters(ship, sequence);
        return true;
    }

    private static void SelectParkedThrusters(Entity ship, Sequence sequence)
    {
        // A ship parked before Tarian captured its flight settings has no enabled baseline to restore.
        if (sequence.Thrusters.Any(entry => entry.Enabled)) return;
        for (int i = 0; i < sequence.Thrusters.Length; i++)
        {
            var (block, _) = sequence.Thrusters[i];
            if (OnShip(block, ship) && block.Functional)
                sequence.Thrusters[i] = (block, true);
        }
        Log.Write($"Turnaround startup · {ship.DEntity} · no saved enabled thrusters; selected {sequence.Thrusters.Count(entry => entry.Enabled)} functional thrusters");
    }

    internal static void EndTurnaround(Entity ship)
    {
        if (Ships.TryGetValue(ship, out var sequence) && sequence.Parked && sequence.Started == 0)
            Start(ship, sequence);
    }

    internal static bool ResetTurnaroundToFlight(Entity ship, bool inGravity)
    {
        if ((!Ships.TryGetValue(ship, out var current) || !current.Parked) && !BeginTurnaround(ship, inGravity))
            return false;
        if (!Ships.TryGetValue(ship, out var sequence) || !sequence.Parked)
            return false;

        sequence.Turnaround = true;
        for (int i = 0; i < sequence.Thrusters.Length; i++)
        {
            var (block, enabled) = sequence.Thrusters[i];
            if (!enabled && OnShip(block, ship) && block.Functional)
                sequence.Thrusters[i] = (block, true);
        }
        if (sequence.Started == 0)
            Start(ship, sequence, playAudio: false);
        Tick(ship, finishImmediately: true);
        return !sequence.Parked;
    }

    internal static bool CanRestoreThrusters(Entity ship, out bool usesHydrogen)
    {
        usesHydrogen = false;
        if (!Ships.TryGetValue(ship, out var sequence)) return false;
        bool usable = false;
        foreach (var (block, enabled) in sequence.Thrusters)
        {
            if (!enabled || !OnShip(block, ship) || !block.Functional ||
                block.Entity.TryGet<ThrusterComponent>() is not { } engine) continue;
            usable = true;
            usesHydrogen |= engine.Definition.ThrustClass.ToString() == "Hydrogen";
        }
        return usable;
    }

    internal static int StartupRemaining(Entity ship) => Ships.TryGetValue(ship, out var sequence) && sequence.Started != 0
        ? (int)Math.Ceiling(Math.Max(0, BootSeconds - Stopwatch.GetElapsedTime(sequence.Started).TotalSeconds)) : 0;

    internal static void PulseTurnaround(Keen.VRage.DCS.Scenes.Scene scene, double now)
    {
        bool lit = now % 1.2 < .6;
        foreach (var (ship, sequence) in Ships)
        {
            if (!sequence.Turnaround || !sequence.Parked || !ReferenceEquals(ship.Scene, scene)) continue;
            foreach (var (light, _) in sequence.Lights)
                if (OnShip(light, ship) && !QraLights.Owns(light) && ParkedLights.TryGetValue(light, out var original))
                {
                    float brightness = lit ? Math.Max(1f, original.Brightness) : 0f;
                    if (light.LightBrightness != brightness) light.LightBrightness = brightness;
                }
        }
    }

    internal static void Toggle(Entity ship, bool inGravity, bool parkOnly = false, bool tintLights = true)
    {
        var sequence = Ships.GetOrCreateValue(ship);
        if (sequence.Parked && sequence.Started == 0)
        {
            if (!parkOnly)
            {
                if (!ship.Data.Has<ConnectedToStaticEntity>()) sequence.Turnaround = false;
                Start(ship, sequence);
            }
            return;
        }

        if (ship.TryGet<CubeGridComponent>() is not { } grid)
            return;
        if (!sequence.Parked)
        {
            var thrusters = new List<(PowerableBlockComponent, bool)>();
            var batteries = new List<(ResourceContainerComponent, ContainerMode)>();
            var standbyCandidates = new List<(ResourceContainerComponent Block, bool Tagged)>();
            var lights = new List<(LightComponent, ColorLinear)>();
            var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
            for (int i = 0; i < blocks.Length; i++)
            {
                if (blocks[i] is not { } block)
                    continue;
                if (block.Entity.TryGet<ThrusterComponent>() is not null &&
                    block.Entity.TryGet<PowerableBlockComponent>() is { } thruster)
                    thrusters.Add((thruster, thruster.Enabled));
                foreach (var component in block.Entity.Components)
                {
                    if (component is ResourceContainerComponent store && ResourceTelemetry.Matches(store, StorageExperiment.Battery))
                    {
                        batteries.Add((store, store.Mode));
                        if (block.Entity.TryGet<PowerableBlockComponent>() is { Enabled: true, Functional: true })
                        {
                            standbyCandidates.Add((store, IsTagged(block.Entity.TryGet<FunctionalBlockComponent>())));
                        }
                    }
                    if (tintLights && component is LightComponent light)
                        lights.Add((light, QraLights.NormalColor(light)));
                }
            }
            if (thrusters.Count == 0)
                return;
            sequence.Standby = standbyCandidates.Where(entry => (double)entry.Block.CurrentChargeValue > 0)
                .OrderByDescending(entry => entry.Tagged)
                .ThenByDescending(entry => (double)entry.Block.CurrentChargeValue)
                .Select(entry => entry.Block).FirstOrDefault();
            // Native switch states survive reload. Recognize a fully parked ship even when
            // its original in-session settings are no longer available.
            int feeding = batteries.Count(entry => entry.Item2 != ContainerMode.Charge);
            bool standbyParked = feeding == 1 && batteries.Any(entry => entry.Item2 == ContainerMode.Auto &&
                (lights.Any(light => light.Item2.Equals(ParkedColor)) ||
                 standbyCandidates.Any(candidate => candidate.Tagged && ReferenceEquals(candidate.Block, entry.Item1))));
            if (thrusters.All(entry => !entry.Item2) && batteries.Count > 0 && (feeding == 0 || standbyParked))
            {
                sequence.Thrusters = thrusters.Select(entry => (entry.Item1, true)).ToArray();
                sequence.Batteries = batteries.ToArray();
                sequence.Lights = lights.Where(entry => entry.Item2.Equals(ParkedColor))
                    .Select(entry => (entry.Item1, RecoverLightColor(entry.Item1))).ToArray();
                sequence.Parked = true;
                if (!parkOnly)
                {
                    Start(ship, sequence);
                    return;
                }
            }
            else
            {
                sequence.Thrusters = thrusters.ToArray();
                sequence.Batteries = batteries.ToArray();
                sequence.Lights = lights.ToArray();
            }
        }

        bool anchored = ship.Data.Has<ConnectedToStaticEntity>() ||
            ship.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;
        if (sequence.Started == 0 && (!ship.Data.TryGet<RigidBodyData>(out var body) ||
            !(body.LinearVelocity.LengthSquared() < .25f) || (inGravity && !anchored)))
        {
            sequence.Refused = Stopwatch.GetTimestamp();
            Log.Write($"Ship shutdown blocked · {ship.DEntity} · stop and secure the ship first");
            return;
        }

        sequence.Refused = sequence.Ready = sequence.Started = 0;
        sequence.Parked = true;
        ShipSafetySystem.CancelCruise();
        foreach (var (block, _) in sequence.Thrusters)
            if (OnShip(block, ship))
                block.Enabled = false;
        foreach (var (block, _) in sequence.Batteries)
            if (OnShip(block, ship))
                block.Mode = ReferenceEquals(block, sequence.Standby) ? ContainerMode.Auto : ContainerMode.Charge;
        int tinted = 0;
        foreach (var (block, color) in sequence.Lights)
            if (tintLights && OnShip(block, ship) && !QraLights.Owns(block))
            {
                ParkedLights.GetValue(block, _ => new OriginalLight(color, block.LightBrightness));
                block.LightColor = ParkedColor;
                if (block.LightColor.Equals(ParkedColor))
                    tinted++;
            }
        Log.Write($"Ship shutdown · {ship.DEntity} · {sequence.Thrusters.Length} thrusters off · {tinted}/{sequence.Lights.Length} lights amber · standby battery {sequence.Standby?.Entity.DEntity.ToString() ?? "unavailable"}");
        CockpitVoice.Announce(ship, CockpitVoice.Cue.Shutdown);
    }

    internal static bool IsParked(Entity ship) => Ships.TryGetValue(ship, out var sequence) && sequence.Parked;

    internal static bool HasPage(Entity ship) => Ships.TryGetValue(ship, out var sequence) &&
        (sequence.Parked || Recent(sequence.Ready) || Recent(sequence.Refused));

    internal static InstrumentPanel? Tick(Entity ship, bool finishImmediately = false)
    {
        if (!Ships.TryGetValue(ship, out var sequence))
            return null;
        string binding = PluginKeys.Label("ship-startup", "Keyboard::Numpad5");
        if (Recent(sequence.Refused))
            return new("TARIAN AI", "SHUTDOWN BLOCKED", "Stop and secure the ship first", [new("Start / shut down", binding)],
                Tone: "caution");
        if (!sequence.Parked)
            return Recent(sequence.Ready) ? new("TARIAN AI", "FLIGHT READY", "THRUSTERS ONLINE",
                [new("Start / shut down", binding)]) : null;
        if (sequence.Started == 0)
            return new("TARIAN AI", sequence.Turnaround ? "TURNAROUND" : "PARKED", "THRUSTERS OFF",
                [new("Standby battery", sequence.Standby is { } standby && OnShip(standby, ship) &&
                    (double)standby.CurrentChargeValue > 0 ? "Auto" : "Unavailable"),
                 new("Other batteries", sequence.Batteries.Length > (sequence.Standby is null ? 0 : 1) ? "Recharge" : "None"),
                 new("Start", binding)], Tone: "caution");

        if (sequence.Turnaround && !ship.Data.Has<ConnectedToStaticEntity>())
        {
            Toggle(ship, inGravity: true, parkOnly: true);
            return null;
        }
        double seconds = finishImmediately ? BootSeconds : Stopwatch.GetElapsedTime(sequence.Started).TotalSeconds;
        int ready = Math.Min(sequence.Batteries.Length, (int)(seconds / 2 * sequence.Batteries.Length) + 1);
        while (sequence.BatteriesStarted < ready)
        {
            var (block, mode) = sequence.Batteries[sequence.BatteriesStarted++];
            if (OnShip(block, ship) && !ReferenceEquals(block, sequence.Standby))
                block.Mode = sequence.Turnaround || mode == ContainerMode.Charge ? ContainerMode.Auto : mode;
        }
        if (seconds < BootSeconds)
            return new("TARIAN AI", "STARTING UP", "AVIONICS CHECK",
                [new("Battery bus", $"{sequence.BatteriesStarted}/{sequence.Batteries.Length}"),
                 new("Flight computers", seconds < 2 ? "Waiting" : "Booting"),
                 new("Thrusters", "Inhibited"), new("Cancel startup", binding)], seconds / BootSeconds);

        foreach (var (block, mode) in sequence.Batteries)
            if (ReferenceEquals(block, sequence.Standby) && OnShip(block, ship))
                block.Mode = sequence.Turnaround || mode == ContainerMode.Charge ? ContainerMode.Auto : mode;
        int restored = 0;
        foreach (var (block, color) in sequence.Lights)
        {
            if (OnShip(block, ship) && QraLights.Owns(block))
            {
                if (QraLights.NormalColor(block).Equals(ParkedColor))
                    QraLights.RestoreNormalWhenReleased(block, color,
                        ParkedLights.TryGetValue(block, out var parked) ? parked.Brightness : null);
            }
            else if (OnShip(block, ship) && block.LightColor.Equals(ParkedColor))
            {
                block.LightColor = color;
                restored++;
            }
            if (OnShip(block, ship) && !QraLights.Owns(block) && ParkedLights.TryGetValue(block, out var original))
                block.LightBrightness = original.Brightness;
            ParkedLights.Remove(block);
        }
        int enabledThrusters = 0;
        foreach (var (block, enabled) in sequence.Thrusters)
            if (OnShip(block, ship))
            {
                block.Enabled = enabled;
                if (block.Enabled && block.Functional) enabledThrusters++;
            }
        bool fromTurnaround = sequence.Turnaround;
        sequence.Parked = false;
        sequence.Turnaround = false;
        sequence.Started = 0;
        sequence.Ready = Stopwatch.GetTimestamp();
        sequence.Thrusters = [];
        sequence.Batteries = [];
        sequence.Standby = null;
        sequence.Lights = [];
        Log.Write($"Ship startup · {ship.DEntity} · sequence complete · {enabledThrusters} functional thrusters enabled · {restored} light colours restored");
        if (!fromTurnaround || !CockpitVoice.HasClip(CockpitVoice.Cue.TakeoffClear))
            CockpitVoice.Announce(ship, CockpitVoice.Cue.Startup);
        return new("TARIAN AI", "FLIGHT READY", "THRUSTERS ONLINE", [new("Start / shut down", binding)]);
    }

    private static bool Recent(long time) => time != 0 && Stopwatch.GetElapsedTime(time).TotalSeconds < 4;

    private static ColorLinear RecoverLightColor(LightComponent light) =>
        light.Entity.TryGet<BlockColorLightComponent>() is not null &&
        light.Entity.TryGet<CubeBlockComponent>()?.Color is { } paint ? paint.ToLinear() : new ColorLinear(1f, 1f, 1f);

    private static string BlockName(FunctionalBlockComponent? block) =>
        block?.DisplayName.EvaluateText() ?? block?.DisplayName.RawText ?? "";

    private static bool IsTagged(FunctionalBlockComponent? block) =>
        BlockName(block).Contains(StandbyTag, StringComparison.OrdinalIgnoreCase);

    private static void Start(Entity ship, Sequence sequence, bool playAudio = true)
    {
        ShipSafetySystem.CancelCruise();
        sequence.Started = Stopwatch.GetTimestamp();
        sequence.BatteriesStarted = 0;
        sequence.Refused = 0;
        Log.Write($"Ship startup · {ship.DEntity} · starting battery bus");
        if (playAudio)
            CockpitVoice.Announce(ship, CockpitVoice.Cue.ApuStart);
    }

    private static bool OnShip(Component component, Entity ship) => EntityInternalSignalsApi.Constructed(component.Entity) &&
        ReferenceEquals(component.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity, ship);
}
