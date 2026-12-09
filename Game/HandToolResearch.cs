using System.Collections.Concurrent;
using System.Reflection;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels.TerrainBrushes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class HandToolResearch
{
    private enum Tool { Drill, Welder, Grinder }
    private sealed record Skill(Tool Tool, string Label, string Stat, string Qualification);
    private sealed record World(Session Session, string Key, IdentityId Player, int[] Levels, Measurement?[] Measurements);
    private sealed record Measurement(int Level, float Stock, float Applied);
    private sealed record Reading(string Key, DashboardRow[] Rows);
    private static readonly Skill[] Skills =
    [
        new(Tool.Drill, "Hand drill", "Cut radius", "Complete a cut in terrain."),
        new(Tool.Welder, "Hand welder", "Weld work per tick", "Weld a block with the hand welder."),
        new(Tool.Grinder, "Hand grinder", "Grind work per tick", "Grind a block with the hand grinder.")
    ];
    private static readonly ConcurrentDictionary<(SphereShapeDefinition Stock, int Level), SphereShapeDefinition> Shapes = new();
    private static readonly MethodInfo RadiusSetter = typeof(SphereShapeDefinition).GetProperty(nameof(SphereShapeDefinition.Radius))!.GetSetMethod(true)!;
    private static World? _world;
    private static Reading? _reading;
    private static readonly Measurement?[] LastLogged = new Measurement?[3];
    private static Feature _feature = null!;

    public static void Declare() => _feature = Feature.Define("TARIAN Hand Tool Research", feature =>
    {
        feature.Prefix(typeof(IntegrityToolComponent), "GetIntegrityChange", typeof(HandToolResearch), nameof(BoostIntegrity));
        feature.Postfix(typeof(IntegrityToolComponent), "GetIntegrityChange", typeof(HandToolResearch), nameof(MeasureIntegrity));
        feature.Postfix(typeof(DrillToolComponent), "GetShapeArgs", typeof(HandToolResearch), nameof(BoostBrush), args: [typeof(bool)]);
    });

    private static World? LocalWorld(Entity tool)
    {
        var world = Volatile.Read(ref _world);
        if (!_feature.On || world is null || (long)world.Player == 0 ||
            !EngineeringTelemetry.IsCurrentServer(world.Session) || !ReferenceEquals(tool.Scene, world.Session.Scene))
            return null;
        var holder = tool.TryGet<ToolComponent>()?.Holder;
        if (holder is null)
            return null;
        var owner = holder.TryGet<OwnershipComponent>()?.Owner ?? tool.TryGet<ParentOwnerProviderComponent>()?.Owner;
        return owner is { } identity && (long)identity == (long)world.Player ? world : null;
    }

    internal static int DrillLevel(Entity tool) => LocalWorld(tool)?.Levels[(int)Tool.Drill] ?? 0;
    internal static bool IsLocalDrill(Entity tool) => LocalWorld(tool) is not null;

    private static void BoostIntegrity(IntegrityToolComponent __instance, ref float buildDeltaTime,
        CubeBlockDefinition def, out (World? World, Tool Tool, int Level, float Stock) __state)
    {
        __state = default;
        if (__instance is not IntegrityHandToolComponent || buildDeltaTime == 0 ||
            LocalWorld(__instance.Entity) is not { } world)
            return;

        Tool tool = buildDeltaTime > 0 ? Tool.Welder : Tool.Grinder;
        int level = world.Levels[(int)tool];
        float stock = Math.Clamp(Math.Abs(buildDeltaTime / def.BuildTime), 0f, 1f);
        __state = (world, tool, level, stock);
        buildDeltaTime *= 1 + 0.05f * level;
    }

    private static void MeasureIntegrity(float __result, (World? World, Tool Tool, int Level, float Stock) __state)
    {
        if (__state.World is { } world)
            Capture(world, __state.Tool, __state.Level, __state.Stock, Math.Abs(__result));
    }

    private static void BoostBrush(DrillToolComponent __instance, ref (ShapeDefinition Shape, WorldTransform WT) __result)
    {
        if (__result.Shape is not SphereShapeDefinition sphere || LocalWorld(__instance.Entity) is not { } world)
            return;

        int level = world.Levels[(int)Tool.Drill];
        if (level > 0)
            __result.Shape = Shapes.GetOrAdd((sphere, level), key =>
            {
                var shape = new SphereShapeDefinition();
                RadiusSetter.Invoke(shape, [key.Stock.Radius * (1 + SkillTree.HandDrillRadiusPercent / 100f * key.Level)]);
                return shape;
            });

        if (__instance.ContactKind == HandDrillContactKind.Voxel && __result.Shape is SphereShapeDefinition applied)
            Capture(world, Tool.Drill, level, sphere.Radius, applied.Radius);
    }

    private static void Capture(World world, Tool tool, int level, float stock, float applied)
    {
        if (!(stock > 0) || !float.IsFinite(stock) || !float.IsFinite(applied))
            return;

        ref var slot = ref world.Measurements[(int)tool];
        var current = Volatile.Read(ref slot);
        if (current is null || current.Level != level || current.Stock != stock || current.Applied != applied)
            Volatile.Write(ref slot, new Measurement(level, stock, applied));
    }

    public static string Verify(string? key, string skill, int level) => Verify(key, skill, level, null);

    private static string Verify(string? key, string skill, int level, Measurement? reading)
    {
        if (!_feature.On)
            return "Verification unavailable";
        var world = Volatile.Read(ref _world);
        var tool = skill switch
        {
            "hand-drill" => Tool.Drill,
            "hand-welder" => Tool.Welder,
            _ => Tool.Grinder
        };
        var sample = reading ?? (world is not null && world.Key == key && (long)world.Player != 0
            ? Volatile.Read(ref world.Measurements[(int)tool]) : null);
        if (sample is null || sample.Level != level)
            return tool == Tool.Drill
                ? "Drill terrain, then reopen Research to verify."
                : "Use this tool on a block, then reopen Research to verify.";

        float measured = (sample.Applied / sample.Stock - 1) * 100;
        string values = tool == Tool.Drill
            ? $"Radius {sample.Stock:0.000} → {sample.Applied:0.000} m"
            : $"Integrity per update {sample.Stock:P3} → {sample.Applied:P3}";
        int expected = level * PercentPerLevel(tool);
        string status = level == 0 ? "Baseline" :
            Math.Abs(measured - expected) < 0.2f ? "Verified" : "Outside expected gain";
        if (tool != Tool.Drill && sample.Applied >= 1 && measured < expected - 0.2f)
            status = "Capped · try a larger block";
        return $"{values}\n{status} · {measured:+0.0;-0.0;0.0}% measured / +{expected}% expected";
    }

    private static int PercentPerLevel(Tool tool) => tool == Tool.Drill ? SkillTree.HandDrillRadiusPercent : 5;

    public static IReadOnlyList<DashboardRow> Read(string? key)
    {
        var reading = Volatile.Read(ref _reading);
        return !_feature.On ? [new("Hand tool research unavailable")] :
            reading?.Key == key && reading is not null ? reading.Rows : [new("Open a local saved world")];
    }

    public static void Tick(Session server, string key) => _feature.Run(() => Sample(server, key));

    private static void Sample(Session server, string key)
    {
        var levels = new int[Skills.Length];
        var rows = new List<DashboardRow>();
        foreach (var skill in Skills)
        {
            int i = (int)skill.Tool;
            int level = SkillTrainingMonitor.Level(key, "hand-" + skill.Tool.ToString().ToLowerInvariant());
            levels[i] = level;
            rows.Add(new(skill.Label, $"Level {level}/{SkillTree.MaxLevel}", Heading: true));
            rows.Add(new(skill.Stat, $"+{level * PercentPerLevel(skill.Tool)}%", Positive: level > 0));
        }
        rows.Add(new("Train via Skills → Hand tools"));
        var player = RewardEligibility.Capture(server, key).Player;
        var previous = Volatile.Read(ref _world);
        var measurements = previous is not null && previous.Session == server && previous.Key == key && previous.Player.Equals(player)
            ? previous.Measurements : new Measurement?[Skills.Length];
        if (!ReferenceEquals(measurements, previous?.Measurements) || !levels.SequenceEqual(previous!.Levels))
        {
            Array.Clear(LastLogged);
            Log.Write($"Hand tools ready: drill L{levels[0]}, welder L{levels[1]}, grinder L{levels[2]}; player detected: {(long)player != 0}.");
        }

        Volatile.Write(ref _world, new World(server, key, player, levels, measurements));
        foreach (var skill in Skills)
        {
            int index = (int)skill.Tool;
            var sample = Volatile.Read(ref measurements[index]);
            if (sample is null || sample.Level != levels[index] || LastLogged[index] is { } logged &&
                logged.Level == sample.Level && (logged.Applied >= 1) == (sample.Applied >= 1) && skill.Tool != Tool.Drill)
                continue;
            if (sample == LastLogged[index])
                continue;

            LastLogged[index] = sample;
            Log.Write($"Tool verification: {skill.Label} L{sample.Level} · {Verify(key, "hand-" + skill.Tool.ToString().ToLowerInvariant(), sample.Level, sample).Replace('\n', ' ')}");
        }
        Volatile.Write(ref _reading, new Reading(key, rows.ToArray()));
    }
}




