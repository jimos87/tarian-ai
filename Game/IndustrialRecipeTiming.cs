using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class IndustrialRecipeTiming
{
    private const int TimeMultiplier = 2;
    // Crafting Overhaul's inventory item definitions for its refined bars.
    private static readonly HashSet<Guid> Bars =
    [
        new("4700e418-344b-4954-9470-b5ab91ba14fe"), // Chromium
        new("37478bb8-9b65-4a2a-a547-afa7d9baaf3c"), // Cobalt
        new("69777401-b3bc-45b7-b98b-ee9d7b4ee010"), // Copper
        new("4e442860-86bb-4e44-bbbf-16aac8e4cd5a"), // Gold
        new("688752e9-497a-4c73-b02f-425a6a42cf34"), // Iron
        new("ea8ec05f-8ab0-4e53-9feb-964969625744"), // Nickel
        new("312849f4-d9ff-4664-9001-0f79ce7b1651"), // Platinum
        new("aecebd32-38a4-44fd-9db7-e9aabc52aba2"), // Silicon
        new("9d4d9ad5-c5fa-40b8-8702-481d5dfc7b09"), // Silver
        new("72d0e662-c2f0-43a9-a14b-d9d04bd99358"), // Titanium
        new("fac4c5ce-ac04-4b9c-9721-439b11b17e37"), // Uranium
    ];

    private static MethodInfo? _setTime;
    internal static bool IsOverhaulBar(Guid item) => Bars.Contains(item);

    public static void Declare() => Feature.Define("TARIAN Industrial Recipe Timing", feature =>
    {
        _setTime = feature.NeedProperty(typeof(ItemRecipeDefinition), nameof(ItemRecipeDefinition.TimeToConvert))?.GetSetMethod(true);
        feature.Need("recipe time setter", () => _setTime is not null);
        feature.Postfix(typeof(ItemRecipeDefinition), "PostInit", typeof(IndustrialRecipeTiming), nameof(ApplyTiming), args: Type.EmptyTypes);
    });

    private static void ApplyTiming(ItemRecipeDefinition __instance)
    {
        var original = __instance.TimeToConvert;
        if (original.Ticks <= 0 || original.Ticks > TimeSpan.MaxValue.Ticks / TimeMultiplier)
            return;
        if (!__instance.Inputs.Any(input => input.Item is { } item && Bars.Contains(item.Guid)) &&
            !__instance.Outputs.Any(output => output.Item is { } item && Bars.Contains(item.Guid)))
            return;

        var duration = TimeSpan.FromTicks(original.Ticks * TimeMultiplier);
        _setTime!.Invoke(__instance, [duration]);
        Log.Write($"Industrial recipe timing · {__instance.DebugNameShort} · {original.TotalSeconds:0.###}s → {duration.TotalSeconds:0.###}s per run");
    }
}
