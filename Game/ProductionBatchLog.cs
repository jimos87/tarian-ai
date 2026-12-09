using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Converter = Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.ItemConverterComponent;

namespace SE2TARIAN.Game;

internal static class ProductionBatchLog
{
    private static readonly Guid IronBarId = new("688752e9-497a-4c73-b02f-425a6a42cf34");
    private readonly record struct BatchKey(DEntity Machine, Guid Recipe, object? Requester);
    private static readonly ConditionalWeakTable<Scene, ConcurrentDictionary<BatchKey, Batch>> Worlds = new();
    private static FieldInfo _scene = null!;

    private sealed class Batch(string recipe, ItemDefinition? ironBar)
    {
        public readonly long Started = Stopwatch.GetTimestamp();
        public readonly string Recipe = recipe;
        public readonly ItemDefinition? IronBar = ironBar;
        public int Runs;
        public FixedPoint BarsUsed;
        public bool Paused;
    }

    private readonly record struct Sample(ConcurrentDictionary<BatchKey, Batch> Batches, BatchKey Key,
        Batch Batch, int Remaining, FixedPoint Before);

    public static void Declare() => Feature.Define("TARIAN Production Batch Log", feature =>
    {
        _scene = feature.NeedField(typeof(EntityData<Converter.ConversionQueueItem>), "_scene")!;
        feature.Prefix(typeof(Converter), "ConvertItems", typeof(ProductionBatchLog), nameof(BeforeTick));
        feature.Postfix(typeof(Converter), "ConvertItems", typeof(ProductionBatchLog), nameof(AfterTick));
        feature.Postfix(typeof(Converter), "StopCurrentRecipe", typeof(ProductionBatchLog), nameof(ReportStop));
    });

    private static void BeforeTick(DEntity entity, in Converter.StaticItemConverterData converterData,
        ref Converter.CurrentRecipeData recipeData, Writable<InventoryComponent.InventoryData> inventoryData,
        EntityData<Converter.ConversionQueueItem> currentItems, out Sample? __state)
    {
        __state = null;
        ref readonly var current = ref currentItems.TryGetReadPtr(entity);
        if (Unsafe.IsNullRef(in current) || current.Recipe.Value is not { } recipe || current.Times <= 0)
            return;

        var batches = Worlds.GetOrCreateValue((Scene)_scene.GetValue(currentItems)!);
        var key = new BatchKey(entity, recipe.Guid, current.Requester?.Value);
        if (!batches.TryGetValue(key, out var batch))
        {
            string product = recipe.Outputs.IsDefaultOrEmpty ? recipe.DebugNameShort : FactoryProduction.ItemLabel(recipe.Outputs[0].Item);
            batch = new Batch(product, recipe.Inputs.FirstOrDefault(input => input.Item?.Guid == IronBarId).Item);
            batches[key] = batch;
            var estimate = (recipe.TimeToConvert / converterData.SpeedMultiplier) * current.Times;
            Log.Write($"Production batch started · machine {entity} · {product} · {current.Times} runs · {estimate:c} estimated machine time");
        }
        else if (batch.Paused)
        {
            batch.Paused = false;
            Report("resumed", key, batch, current.Times);
        }

        if (recipeData.TimeLeft <= UpdateTime.TIME_PER_FRAME)
            __state = new Sample(batches, key, batch, current.Times,
                CountBars(inventoryData, converterData.InputInventory, batch.IronBar));
    }

    private static void AfterTick(in Converter.StaticItemConverterData converterData,
        Writable<InventoryComponent.InventoryData> inventoryData, Sample? __state)
    {
        if (__state is not { } sample)
            return;

        var batch = sample.Batch;
        batch.Runs++;
        if (batch.IronBar is { } bar)
        {
            var spent = sample.Before - CountBars(inventoryData, converterData.InputInventory, bar);
            batch.BarsUsed += spent;
            if (batch.Runs == 1)
                Log.Write($"Production input debit · machine {sample.Key.Machine} · {batch.Recipe} · {spent} Iron Bars consumed on first run");
        }

        if (sample.Remaining == 1)
        {
            sample.Batches.TryRemove(sample.Key, out _);
            Report("finished", sample.Key, batch, 0);
        }
    }

    private static void ReportStop(DEntity entity, EntityData<Converter.ConversionQueueItem> currentItems,
        Converter.ConversionQueueItem current, bool reinsert)
    {
        var batches = Worlds.GetOrCreateValue((Scene)_scene.GetValue(currentItems)!);
        var key = new BatchKey(entity, current.Recipe.Value.Guid, current.Requester?.Value);
        var found = reinsert ? batches.TryGetValue(key, out var batch) : batches.TryRemove(key, out batch);
        if (found && batch is not null)
        {
            batch.Paused = reinsert;
            Report(reinsert ? "paused" : "cancelled", key, batch, current.Times);
        }
    }

    private static void Report(string status, BatchKey key, Batch batch, int remaining)
    {
        string bars = batch.IronBar is null ? "" : $" · {batch.BarsUsed} Iron Bars consumed";
        Log.Write($"Production batch {status} · machine {key.Machine} · {batch.Recipe} · {batch.Runs} runs completed · " +
            $"{remaining} remaining · {Stopwatch.GetElapsedTime(batch.Started):c} elapsed{bars}");
    }

    private static FixedPoint CountBars(Writable<InventoryComponent.InventoryData> inventoryData, int input, ItemDefinition? bar)
    {
        if (bar is null)
            return default;
        var inventory = inventoryData.Value;
        return inventory.CountItem(in inventory.PerInventoryData[input], bar);
    }
}
