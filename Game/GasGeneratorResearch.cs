using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class GasGeneratorResearch
{
    private static readonly Guid Oxygen = new("d129d38e-116d-4424-a1a8-bbb298ac9dba");
    private static readonly Guid Hydrogen = new("a0e12811-7f81-4735-aef4-b74ef0c2d395");
    private sealed record Rating(MultipleResourceConversions Baseline, int Level);
    private static readonly ConditionalWeakTable<ItemToResourceConverterComponent, Rating> Ratings = new();
    private static Feature _feature = null!;
    private static FieldInfo _parameters = null!;

    public static void Declare() => _feature = Feature.Define("TARIAN O2/H2 Generator Output", feature =>
    {
        _parameters = feature.NeedField(typeof(ItemToResourceConverterComponent), "_parameters")!;
    });

    public static void Tick(Session server, string key) => _feature.Run(() =>
    {
        int trained = Math.Clamp(SkillTrainingMonitor.Level(key, "gas-generator"), 0, SkillTree.MaxLevel);
        var eligibility = RewardEligibility.Capture(server, key);
        foreach (var entity in server.GetEntitiesOfType<ItemToResourceConverterComponent>())
        {
            if (entity.TryGet<ItemToResourceConverterComponent>() is not { } generator)
                continue;
            Ratings.TryGetValue(generator, out var previous);
            int level = trained > 0 && eligibility.Includes(entity) ? trained : 0;
            if ((previous?.Level ?? 0) == level ||
                _parameters.GetValue(generator) is not MultipleResourceConversions current)
                continue;

            var baseline = previous?.Baseline ?? current;
            if (baseline.MaxItemConsumption <= 0 || baseline.Conversions.IsDefaultOrEmpty ||
                !baseline.Conversions.Any(conversion => conversion.Resource.Guid == Oxygen) ||
                !baseline.Conversions.Any(conversion => conversion.Resource.Guid == Hydrogen))
                continue;

            // Increase the native fuel throughput cap. Conversion ratios and consumption bookkeeping stay in the game.
            var rated = (FixedPoint)OperationsMath.GasGeneratorThroughput((double)baseline.MaxItemConsumption, level);
            _parameters.SetValue(generator, baseline with { MaxItemConsumption = rated });
            Ratings.Remove(generator);
            if (level > 0)
                Ratings.Add(generator, new Rating(baseline, level));

            string rates = string.Join(" · ", baseline.Conversions.Select(conversion =>
                $"{(conversion.Resource.Guid == Oxygen ? "O₂" : conversion.Resource.Guid == Hydrogen ? "H₂" : conversion.Resource.Guid.ToString())} " +
                $"{(double)(baseline.MaxItemConsumption * conversion.ConversionRate):0.##} → " +
                $"{(double)(rated * conversion.ConversionRate):0.##} L/s"));
            Log.Write($"Gas generator output L{level} · {rates}");
        }
    });
}
