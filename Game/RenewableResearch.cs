using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class RenewableResearch
{
    private sealed record Rating(object Definition, FixedPoint Stock, int Level);
    private static readonly ConditionalWeakTable<Component, Rating> Ratings = new();
    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone",
        BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static Feature _feature = null!;
    private static FieldInfo _wind = null!, _solar = null!, _solarSource = null!;
    private static MethodInfo _windMax = null!, _solarMax = null!;

    public static void Declare() => _feature = Feature.Define("TARIAN Renewable Output", feature =>
    {
        _wind = feature.NeedField(typeof(WindTurbineComponent), "_definition")!;
        _solar = feature.NeedField(typeof(SolarGeneratorComponent), "_definition")!;
        _solarSource = feature.NeedField(typeof(SolarGeneratorComponent), "_source")!;
        _windMax = feature.NeedProperty(typeof(WindTurbineDefinition), nameof(WindTurbineDefinition.MaxOutput))?.GetSetMethod(true)!;
        _solarMax = feature.NeedProperty(typeof(SolarGeneratorDefinition), nameof(SolarGeneratorDefinition.MaxOutput))?.GetSetMethod(true)!;
    });

    public static void Tick(Session server, string key) => _feature.Run(() =>
    {
        int wind = Math.Clamp(SkillTrainingMonitor.Level(key, "wind"), 0, SkillTree.MaxLevel);
        int solar = Math.Clamp(SkillTrainingMonitor.Level(key, "solar"), 0, SkillTree.MaxLevel);
        var eligibility = RewardEligibility.Capture(server, key);
        foreach (var entity in server.GetEntitiesOfType<WindTurbineComponent>())
        {
            if (entity.TryGet<WindTurbineComponent>() is not { } turbine ||
                !entity.Data.TryGet<WindTurbineComponent.WindTurbineResourceData>(out var source) ||
                _wind.GetValue(turbine) is not WindTurbineDefinition definition)
                continue;
            Apply(turbine, definition, definition.MaxOutput, _wind, _windMax,
                new DEntityContext(entity.Scene, source.Source), eligibility.Includes(entity) ? wind : 0, "Wind");
        }
        foreach (var entity in server.GetEntitiesOfType<SolarGeneratorComponent>())
        {
            if (entity.TryGet<SolarGeneratorComponent>() is not { } panel ||
                _solar.GetValue(panel) is not SolarGeneratorDefinition definition ||
                _solarSource.GetValue(panel) is not DEntityContext source)
                continue;
            Apply(panel, definition, definition.MaxOutput, _solar, _solarMax, source,
                eligibility.Includes(entity) ? solar : 0, "Solar");
        }
    });

    private static void Apply(Component component, object definition, FixedPoint currentRating, FieldInfo field,
        MethodInfo setter, DEntityContext source, int level, string kind)
    {
        Ratings.TryGetValue(component, out var previous);
        if ((previous?.Level ?? 0) == level || currentRating <= 0 || setter is null ||
            !source.TryGet<ResourceNode>(out var node))
            return;

        var stockDefinition = previous?.Definition ?? definition;
        var stock = previous?.Stock ?? currentRating;
        var applied = (FixedPoint)((double)stock * (100 + SkillTree.RenewableOutputPercent(level)) / 100);
        object replacement = stockDefinition;
        if (level > 0)
        {
            replacement = Clone.Invoke(stockDefinition, null)!;
            setter.Invoke(replacement, [applied]);
        }

        var before = node.MaxResourcesOut;
        node.MaxResourcesOut = (FixedPoint)((double)before * (double)applied / (double)currentRating);
        field.SetValue(component, replacement);
        source.Set(node);
        Ratings.Remove(component);
        if (level > 0)
            Ratings.Add(component, new Rating(stockDefinition, stock, level));
        Log.Write($"{kind} output L{level} · rated {stock} → {applied} kW · available {before} → {node.MaxResourcesOut} kW.");
    }
}
