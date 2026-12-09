using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels.TerrainBrushes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class DrillResearch
{
    private sealed record World(Scene Scene, int GridLevel, HashSet<DEntity> Drills);
    private static World? _world;
    private static Feature _feature = null!;
    private static MethodInfo _setRadius = null!;
    private static readonly ConcurrentDictionary<(SphereShapeDefinition Shape, int Level), SphereShapeDefinition> Shapes = new();
    private static readonly ConcurrentDictionary<(bool Hand, int Level), byte> Reported = new();
    private static readonly ConditionalWeakTable<DrillComponent, CutBrush> CutBrushes = new();
    private static readonly ConditionalWeakTable<Entity, ConcurrentDictionary<ItemDefinition, long>> RecentOres = new();
    private static readonly ConditionalWeakTable<Entity, ConcurrentDictionary<ItemDefinition, decimal>> MinedOres = new();
    [ThreadStatic] private static InventoryComponent? _miningBackpack;

    internal static decimal ReadMinedValue(Entity grid) =>
        MinedOres.TryGetValue(grid, out var ores)
            ? ores.Sum(entry => entry.Value * (ColonyManagement.MarketPrice(entry.Key)?.Buyback ?? 0))
            : 0;

    internal static string[] ReadRecentOres(Entity grid)
    {
        if (!RecentOres.TryGetValue(grid, out var ores)) return [];
        long now = Environment.TickCount64;
        return ores.Where(entry => now - entry.Value <= 8000)
            .OrderByDescending(entry => entry.Value).Select(entry => FactoryProduction.ItemLabel(entry.Key))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private sealed class CutBrush
    {
        public SphereShapeDefinition? Shape;
        public float Radius;
    }

    internal static void Declare() => _feature = Feature.Define("TARIAN Drilling Research", feature =>
    {
        DrillRadiusOverlay.Bind(feature);
        _setRadius = feature.NeedProperty(typeof(SphereShapeDefinition), nameof(SphereShapeDefinition.Radius))?.GetSetMethod(true)!;
        feature.Need("drill brush radius setter", () => _setRadius is not null);
        feature.Postfix(typeof(DrillComponent), "GetShapeArgs", typeof(DrillResearch), nameof(GridRadius), args: [typeof(bool)]);
        feature.Postfix(typeof(DrillComponent), "GetYieldedItems", typeof(DrillResearch), nameof(OreYield));
    });

    internal static void DeclareBackpackLog() => Feature.Define("TARIAN Hand Mining Backpack Log", feature =>
    {
        feature.Prefix(typeof(DrillComponent), "Drill", typeof(DrillResearch), nameof(BeginBackpackMining), args: [typeof(bool)]);
        feature.Finalizer(typeof(DrillComponent), "Drill", typeof(DrillResearch), nameof(EndBackpackMining));
        feature.Postfix(typeof(InventoryComponent), nameof(InventoryComponent.AddItemByDef), typeof(DrillResearch),
            nameof(LogBackpackDeposit), args: [typeof(ItemDefinition), typeof(int?), typeof(FixedPoint), typeof(bool)]);
    });

    private static void BeginBackpackMining(DrillComponent __instance, bool __0,
        IInventoryAdapter ____inventory, out InventoryComponent? __state)
    {
        __state = _miningBackpack;
        _miningBackpack = __0 && __instance is DrillToolComponent && HandToolResearch.IsLocalDrill(__instance.Entity)
            ? ____inventory?.Inventory : null;
    }

    private static void EndBackpackMining(InventoryComponent? __state) => _miningBackpack = __state;

    private static void LogBackpackDeposit(InventoryComponent __instance, ItemDefinition __0, FixedPoint __2, FixedPoint __result)
    {
        if (!ReferenceEquals(__instance, _miningBackpack)) return;
        Log.Write($"Hand mining backpack · {FactoryProduction.ItemLabel(__0)} · added {__result} of {__2} offered · backpack total {__instance.CountItem(__0)}");
    }

    internal static void Tick(Session server, string key) => _feature.Run(() =>
    {
        int level = Math.Clamp(SkillTrainingMonitor.Level(key, "grid-drill"), 0, SkillTree.MaxLevel);
        var drills = new HashSet<DEntity>();
        var eligibility = RewardEligibility.Capture(server, key);
        foreach (var entity in server.GetEntitiesOfType<DrillBlockToolComponent>())
            if (eligibility.Includes(entity))
                drills.Add(entity.DEntity);
        if (!ReferenceEquals(Volatile.Read(ref _world)?.Scene, server.Scene))
            Reported.Clear();
        Volatile.Write(ref _world, new World(server.Scene, level, drills));
    });

    private static int GridLevel(DrillComponent drill)
    {
        var world = Volatile.Read(ref _world);
        return world is not null && ReferenceEquals(drill.Entity.Scene, world.Scene) && world.Drills.Contains(drill.Entity.DEntity)
            ? world.GridLevel : 0;
    }

    private static void GridRadius(DrillComponent __instance, bool primary, ref (ShapeDefinition Shape, WorldTransform WT) __result)
    {
        int level = GridLevel(__instance);
        if (__result.Shape is not SphereShapeDefinition sphere)
            return;
        var world = Volatile.Read(ref _world);
        if (!primary && world is not null && ReferenceEquals(__instance.Entity.Scene, world.Scene) &&
            world.Drills.Contains(__instance.Entity.DEntity) &&
            __instance.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity is { } grid &&
            grid.Data.TryGet<BoundingBoxData>(out var bounds))
        {
            float fitted = ShipCutRadius(grid, bounds.BoundingBox, __result.WT);
            float researched = sphere.Radius * (1 + level * SkillTree.GridDrillRadiusPercent / 100f);
            if (float.IsFinite(fitted) && fitted > researched)
            {
                var cached = CutBrushes.GetOrCreateValue(__instance);
                lock (cached)
                {
                    if (cached.Shape is null || cached.Radius != fitted)
                    {
                        var shape = new SphereShapeDefinition();
                        _setRadius.Invoke(shape, [fitted]);
                        cached.Shape = shape;
                        cached.Radius = fitted;
                        Log.Write($"Ship cutting drill · {__instance.Entity.DEntity} · grid-sized radius {fitted:0.00} m");
                    }
                    __result.Shape = cached.Shape;
                }
                return;
            }
        }
        if (level == 0)
            return;
        __result.Shape = Shapes.GetOrAdd((sphere, level), key =>
        {
            var shape = new SphereShapeDefinition();
            _setRadius.Invoke(shape, [key.Shape.Radius * (1 + key.Level * SkillTree.GridDrillRadiusPercent / 100f)]);
            return shape;
        });
    }

    private static float ShipCutRadius(Entity grid, BoundingBox bounds, WorldTransform brush)
    {
        var gridTransform = grid.Data.GetWorldTransform();
        var origin = (Vector3)(gridTransform.Position - brush.Position);
        float largestSquared = 0;
        for (int corner = 0; corner < 8; corner++)
        {
            var point = new Vector3(
                (corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
            var worldOffset = origin + WorldTransform.TransformDirection(point, gridTransform);
            var brushOffset = WorldTransform.TransformDirectionInv(worldOffset, brush);
            largestSquared = Math.Max(largestSquared, brushOffset.X * brushOffset.X + brushOffset.Y * brushOffset.Y);
        }
        return MathF.Ceiling((MathF.Sqrt(largestSquared) + .5f) * 4 - .0001f) / 4;
    }

    private static void OreYield(DrillComponent __instance, MapReference<ReferenceEquatable<ItemDefinition>, FixedPoint> yielded)
    {
        bool hand = __instance is DrillToolComponent;
        int level = hand ? Math.Clamp(HandToolResearch.DrillLevel(__instance.Entity), 0, SkillTree.MaxLevel) : GridLevel(__instance);
        var grid = !hand ? __instance.Entity.TryGet<CubeBlockComponent>()?.Grid?.Entity : null;
        if (level <= 0 && grid is null) return;
        long now = Environment.TickCount64;
        double multiplier = 1 + level * SkillTree.DrillYieldPercent / 100d;
        foreach (var (key, amount) in yielded)
        {
            if (amount <= 0 || (key.Value.Type & ItemTypes.Ore) == 0)
                continue;
            if (grid is not null)
            {
                var ores = RecentOres.GetOrCreateValue(grid);
                if (!ores.TryGetValue(key.Value, out long last) || now - last > 8000)
                    Log.Write($"Mining detected · grid {grid.DEntity} · {FactoryProduction.ItemLabel(key.Value)}");
                ores[key.Value] = now;
                var mined = MinedOres.GetOrCreateValue(grid);
                decimal extracted = (decimal)(double)(FixedPoint)((double)amount * multiplier);
                mined.AddOrUpdate(key.Value, extracted, (_, previous) => previous + extracted);
            }
            if (level <= 0) continue;
            var boosted = (FixedPoint)((double)amount * multiplier);
            yielded.GetValueRefOrNullRef(key) = boosted;
            if (Reported.TryAdd((hand, level), 0))
                Log.Write($"{(hand ? "Hand" : "Ship")} drill yield L{level} · {FactoryProduction.ItemLabel(key.Value)} · {amount} → {boosted} before storage limits");
        }
    }
}
