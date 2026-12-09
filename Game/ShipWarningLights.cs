using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ShipWarningLights
{
    private enum Role { Strobe, Hostile, Ground, Traffic, General }
    private enum Preset { Civilian, Freight, Military }
    private sealed class Lamp(Role role, LightComponent light)
    {
        public readonly Role Role = role;
        public ColorLinear Color = light.LightColor;
        public float Brightness = light.LightBrightness;
        public ColorLinear AppliedColor = light.LightColor;
        public float AppliedBrightness = light.LightBrightness;
    }

    private sealed class SceneLights
    {
        public Entity? Ship;
        public readonly Dictionary<LightComponent, Lamp> Lamps = [];
        public bool Hostile, Ground, Traffic;
        public double NextPulse;
        public string? LastAlert;
        public Preset Lighting;
    }

    private static readonly ConditionalWeakTable<Scene, SceneLights> Scenes = new();
    private static readonly ConditionalWeakTable<LightComponent, Lamp> Active = new();
    private static readonly ColorLinear Red = new(1f, .03f, .02f), Amber = new(1f, .42f, .06f), White = new(1f, 1f, 1f);
    private static readonly ColorLinear CoolWhite = new(.62f, .82f, 1f);
    private static int _enabled = 1;
    public static bool Enabled => Volatile.Read(ref _enabled) != 0;
    public static void Toggle() => Interlocked.Exchange(ref _enabled, Enabled ? 0 : 1);

    internal static void Refresh(Scene scene, Entity ship, EngineeringSnapshot? snapshot)
    {
        if (!Enabled || snapshot is null || ShipStartup.IsParked(ship) ||
            ship.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Dynamic ||
            ship.TryGet<CubeGridComponent>() is not { } grid)
        {
            Release(scene);
            return;
        }
        var state = Scenes.GetOrCreateValue(scene);
        if (!ReferenceEquals(state.Ship, ship))
        {
            Restore(state);
            state.Ship = ship;
        }
        string shipName = grid.DisplayName.EvaluateText() ?? "";
        state.Lighting = shipName.Contains("[Military]", StringComparison.OrdinalIgnoreCase) ||
            shipName.Contains("[Millitary]", StringComparison.OrdinalIgnoreCase) ? Preset.Military :
            shipName.Contains("[Freight]", StringComparison.OrdinalIgnoreCase) ? Preset.Freight : Preset.Civilian;
        var present = new HashSet<LightComponent>();
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is not FunctionalBlockComponent functional) continue;
            string name = functional.DisplayName.RawText ?? "";
            if (name.Length == 0) name = functional.DisplayName.EvaluateText() ?? "";
            Role? role = name.Contains("[Hostile Light]", StringComparison.OrdinalIgnoreCase) ? Role.Hostile :
                name.Contains("[GPWS Light]", StringComparison.OrdinalIgnoreCase) ? Role.Ground :
                name.Contains("[TCAS Light]", StringComparison.OrdinalIgnoreCase) ? Role.Traffic :
                name.Contains("[Warning Light]", StringComparison.OrdinalIgnoreCase) ? Role.General :
                name.Contains("[Strobe]", StringComparison.OrdinalIgnoreCase) ? Role.Strobe : null;
            if (role is null) continue;
            foreach (var component in block.Entity.Components)
            {
                if (component is not LightComponent light || !present.Add(light)) continue;
                if (state.Lamps.TryGetValue(light, out var existing))
                {
                    if (existing.Role == role) continue;
                    Restore(light, existing);
                }
                var lamp = new Lamp(role.Value, light);
                state.Lamps[light] = lamp;
                Active.Add(light, lamp);
            }
        }
        foreach (var (light, lamp) in state.Lamps.Where(entry => !present.Contains(entry.Key)).ToArray())
        {
            Restore(light, lamp);
            state.Lamps.Remove(light);
        }

        state.Hostile = snapshot.Hostile is not null;
        state.Ground = CockpitAlerts.GpwsEnabled && snapshot.GroundWarning is not
            (ShipGroundWarning.Warning.None or ShipGroundWarning.Warning.HostileContact);
        state.Traffic = CockpitAlerts.TcasEnabled && snapshot.Traffic is not null;
        var alert = state.Ground ? "terrain" : state.Traffic ? "traffic" : state.Hostile ? "hostile" : null;
        if (alert != state.LastAlert)
        {
            if (state.Lamps.Count > 0)
                Log.Write($"Ship warning lights · {ship.DEntity} · {alert ?? "clear"} · {state.Lamps.Count} tagged lights");
            state.LastAlert = alert;
        }
    }

    internal static void Tick(Scene scene, Entity? controlled, double now)
    {
        if (!Scenes.TryGetValue(scene, out var state)) return;
        if (!Enabled || !ReferenceEquals(state.Ship, controlled))
        {
            Release(scene);
            return;
        }
        if (now < state.NextPulse) return;
        state.NextPulse = now + .1;

        foreach (var (light, lamp) in state.Lamps)
        {
            if (!EntityInternalSignalsApi.Constructed(light.Entity) || QraLights.Owns(light)) continue;
            if (!light.LightColor.Equals(lamp.AppliedColor)) lamp.Color = light.LightColor;
            if (light.LightBrightness != lamp.AppliedBrightness) lamp.Brightness = light.LightBrightness;
            bool active = lamp.Role switch
            {
                Role.Strobe => true,
                Role.Hostile => state.Hostile,
                Role.Ground => state.Ground && CockpitAlerts.GpwsEnabled,
                Role.Traffic => state.Traffic && CockpitAlerts.TcasEnabled,
                _ => state.Hostile || (state.Ground && CockpitAlerts.GpwsEnabled) ||
                    (state.Traffic && CockpitAlerts.TcasEnabled)
            };
            bool urgent = lamp.Role is Role.Ground or Role.Hostile ||
                (lamp.Role == Role.General && (state.Hostile || state.Ground && CockpitAlerts.GpwsEnabled));
            bool strobe = lamp.Role == Role.Strobe;
            bool lit = active && (strobe ? StrobeOn(state.Lighting, now) : now % .8 < .4);
            ColorLinear strobeColor = state.Lighting switch { Preset.Freight => Amber, Preset.Military => CoolWhite, _ => White };
            lamp.AppliedColor = active ? (strobe ? strobeColor : urgent ? Red : Amber) : lamp.Color;
            lamp.AppliedBrightness = lit ? Math.Max(1f, lamp.Brightness) : 0f;
            light.LightColor = lamp.AppliedColor;
            light.LightBrightness = lamp.AppliedBrightness;
        }
    }

    private static bool StrobeOn(Preset preset, double now) => preset switch
    {
        Preset.Freight => now % 1.6 is < .2 or (>= .35 and < .55),
        Preset.Military => now % 2.2 is < .2 or (>= .32 and < .52),
        _ => now % 1.5 < .23
    };

    internal static void Preserve(LightComponent light, LightObjectBuilder builder)
    {
        if (!Active.TryGetValue(light, out var lamp)) return;
        if (builder.LightColor.Equals(lamp.AppliedColor)) builder.LightColor = lamp.Color;
        if (builder.LightBrightness == lamp.AppliedBrightness) builder.LightBrightness = lamp.Brightness;
    }

    internal static void Release(Scene scene)
    {
        if (!Scenes.TryGetValue(scene, out var state)) return;
        Restore(state);
        Scenes.Remove(scene);
    }

    private static void Restore(SceneLights state)
    {
        foreach (var (light, lamp) in state.Lamps) Restore(light, lamp);
        state.Lamps.Clear();
        state.LastAlert = null;
    }

    private static void Restore(LightComponent light, Lamp lamp)
    {
        if (EntityInternalSignalsApi.Constructed(light.Entity))
        {
            if (light.LightColor.Equals(lamp.AppliedColor)) light.LightColor = lamp.Color;
            if (light.LightBrightness == lamp.AppliedBrightness) light.LightBrightness = lamp.Brightness;
        }
        Active.Remove(light);
    }
}
