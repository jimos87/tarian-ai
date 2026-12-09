using System.Collections.Concurrent;
using System.Collections.Immutable;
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
using ConverterInventory = Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters.InventoryDataExtensions;

namespace SE2TARIAN.Game;

internal static class ProductionResearch
{
    private sealed record World(Scene Scene, int Level, int Bulk, int Smelting, int Fabrication,
        HashSet<DEntity> Machines, HashSet<DEntity>? ColonyMachines, int ColonyBonus);
    private sealed record IngredientAudit(ItemDefinition Item, FixedPoint Stock, FixedPoint Expected, FixedPoint Before);
    private sealed record Audit(Guid Recipe, int Level, string Product, IngredientAudit[] Inputs, int Inventory);
    private static readonly ConditionalWeakTable<ItemRecipeDefinition, ConcurrentDictionary<int, ItemRecipeDefinition>> Recipes = new();
    private static readonly ConcurrentDictionary<(Guid Recipe, int Level), byte> Verified = new();
    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static MethodInfo _setInputs = null!;
    private static FieldInfo _scene = null!;
    private static Feature _feature = null!;
    private static World? _world;
    private sealed record Verification(Scene Scene, string Text);
    private static Verification? _verification;
    [ThreadStatic] private static int _activeLevel;

    public static void Declare() => _feature = Feature.Define("TARIAN Production Efficiency", feature =>
    {
        _setInputs = feature.NeedProperty(typeof(ItemRecipeDefinition), nameof(ItemRecipeDefinition.Inputs))?.GetSetMethod(true)!;
        _scene = feature.NeedField(typeof(EntityData<ItemConverterComponent.ConversionQueueItem>), "_scene")!;
        feature.Need("recipe input setter", () => _setInputs is not null);
        foreach (string method in new[] { "TryGetCraftableRecipe", "OnInventoryChangedWhileCrafting", "ConvertItems" })
        {
            feature.Prefix(typeof(ItemConverterComponent), method, typeof(ProductionResearch), nameof(EnterConverter));
            feature.Finalizer(typeof(ItemConverterComponent), method, typeof(ProductionResearch), nameof(LeaveConverter));
        }
        feature.Prefix(typeof(ConverterInventory), nameof(ConverterInventory.CanRunRecipeOnce), typeof(ProductionResearch), nameof(AdjustCheck));
        feature.Prefix(typeof(ConverterInventory), nameof(ConverterInventory.CraftRecipe), typeof(ProductionResearch), nameof(AdjustCraft));
        feature.Postfix(typeof(ConverterInventory), nameof(ConverterInventory.CraftRecipe), typeof(ProductionResearch), nameof(VerifyCraft));
        feature.Prefix(typeof(ItemConverterComponent), "ConvertItems", typeof(ProductionResearch), nameof(Accelerate));
    });

    public static void Tick(Session server, string key) => _feature.Run(() =>
    {
        int level = Math.Clamp(SkillTrainingMonitor.Level(key, "production"), 0, SkillTree.MaxLevel);
        int bulk = Math.Clamp(SkillTrainingMonitor.Level(key, "bulk"), 0, SkillTree.MaxLevel);
        int smelting = Math.Clamp(SkillTrainingMonitor.Level(key, "smelting"), 0, SkillTree.MaxLevel);
        int fabrication = Math.Clamp(SkillTrainingMonitor.Level(key, "fabrication"), 0, SkillTree.MaxLevel);
        var previous = Volatile.Read(ref _world);
        if (!ReferenceEquals(previous?.Scene, server.Scene))
            Verified.Clear();
        var machines = new HashSet<DEntity>();
        if (level + bulk + smelting + fabrication > 0)
        {
            var eligibility = RewardEligibility.Capture(server, key);
            foreach (var entity in server.GetEntitiesOfType<ItemConverterComponent>()
                .Concat(server.GetEntitiesOfType<AutoItemConverterComponent>()))
                if (eligibility.Includes(entity))
                    machines.Add(entity.DEntity);
        }
        var colony = ColonyManagement.ColonyProductionMachines(server);
        Volatile.Write(ref _world, new World(server.Scene, level, bulk, smelting, fabrication, machines,
            colony.Machines, colony.Percent));
        if (level > 0 && (previous?.Level != level || previous.Machines.Count != machines.Count ||
            !ReferenceEquals(previous.Scene, server.Scene)))
            Log.Write($"Production Efficiency L{level} · {level * 3}% reduction on eligible inputs · {machines.Count} machines");
    });

    internal static double Speed(ItemConverterComponent converter, ItemRecipeDefinition recipe) =>
        Volatile.Read(ref _world) is { } world && ReferenceEquals(world.Scene, converter.Entity.Scene)
            ? 1 + Bonus(world, converter.Entity.DEntity, recipe) / 100d : 1;

    private static int Bonus(World world, DEntity entity, ItemRecipeDefinition recipe)
    {
        int colony = world.ColonyMachines?.Contains(entity) == true ? world.ColonyBonus : 0;
        if (!world.Machines.Contains(entity)) return colony;
        bool refined = world.Smelting > 0 && recipe.Inputs.Any(input => (input.Item.Type & ItemTypes.Ore) != 0)
            && recipe.Outputs.Any(output => (output.Item.Type & ItemTypes.Material) != 0 ||
                IndustrialRecipeTiming.IsOverhaulBar(output.Item.Guid));
        bool component = world.Fabrication > 0 && recipe.Outputs.Any(output => (output.Item.Type & ItemTypes.Component) != 0);
        return colony + 2 * world.Bulk + (refined ? 4 * world.Smelting : 0) + (component ? 4 * world.Fabrication : 0);
    }

    [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
    private static void Accelerate(DEntity entity, ref ItemConverterComponent.CurrentRecipeData recipeData,
        EntityData<ItemConverterComponent.ConversionQueueItem> currentItems)
    {
        var world = Volatile.Read(ref _world);
        if (world is null || (world.ColonyMachines?.Contains(entity) != true &&
            (world.Bulk + world.Smelting + world.Fabrication == 0 || !world.Machines.Contains(entity))) ||
            !ReferenceEquals(world.Scene, _scene.GetValue(currentItems)))
            return;
        ref readonly var current = ref currentItems.TryGetReadPtr(entity);
        if (Unsafe.IsNullRef(in current) || current.Recipe.Value is not { } recipe)
            return;
        recipeData.TimeLeft -= TimeSpan.FromTicks(UpdateTime.TIME_PER_FRAME.Ticks * Bonus(world, entity, recipe) / 100);
    }

    public static ImmutableArray<ItemAmount> Inputs(ItemConverterComponent converter, ItemRecipeDefinition recipe)
    {
        var world = Volatile.Read(ref _world);
        int level = _feature.On && world is not null && ReferenceEquals(world.Scene, converter.Entity.Scene) &&
            world.Machines.Contains(converter.Entity.DEntity) ? world.Level : 0;
        return AdjustedRecipe(recipe, level).Inputs;
    }

    public static string? ReadVerification()
    {
        var reading = Volatile.Read(ref _verification);
        return reading is not null && ReferenceEquals(reading.Scene, Sessions.Server?.Scene) ? reading.Text : null;
    }

    private static void EnterConverter(DEntity entity, EntityData<ItemConverterComponent.ConversionQueueItem> currentItems, out int __state)
    {
        __state = _activeLevel;
        _activeLevel = 0;
        var world = Volatile.Read(ref _world);
        if (_feature.On && world is { Level: > 0 } && world.Machines.Contains(entity) &&
            ReferenceEquals(world.Scene, _scene.GetValue(currentItems)))
            _activeLevel = world.Level;
    }

    private static void LeaveConverter(int __state) => _activeLevel = __state;

    private static void AdjustCheck(ref ItemRecipeDefinition recipe) => recipe = AdjustedRecipe(recipe, _activeLevel);

    private static void AdjustCraft(ref ItemRecipeDefinition recipe, ref InventoryComponent.InventoryData writeInventoryData,
        int inputInventory, out Audit? __state)
    {
        __state = null;
        var stock = recipe;
        recipe = AdjustedRecipe(stock, _activeLevel);
        if (ReferenceEquals(recipe, stock) || Verified.ContainsKey((stock.Guid, _activeLevel)))
            return;
        var amounts = new Dictionary<ItemDefinition, (FixedPoint Stock, FixedPoint Expected)>();
        for (int i = 0; i < stock.Inputs.Length; i++)
        {
            var input = stock.Inputs[i];
            var previous = amounts.GetValueOrDefault(input.Item);
            amounts[input.Item] = (previous.Stock + input.Amount, previous.Expected + recipe.Inputs[i].Amount);
        }
        var samples = new List<IngredientAudit>();
        foreach (var (item, amount) in amounts)
            if (amount.Stock != amount.Expected)
                samples.Add(new(item, amount.Stock, amount.Expected,
                    writeInventoryData.CountItem(in writeInventoryData.PerInventoryData[inputInventory], item)));
        string product = stock.Outputs.IsDefaultOrEmpty ? stock.DebugNameShort : FactoryProduction.ItemLabel(stock.Outputs[0].Item);
        __state = new Audit(stock.Guid, _activeLevel, product, samples.ToArray(), inputInventory);
    }

    private static void VerifyCraft(ref InventoryComponent.InventoryData writeInventoryData, Audit? __state)
    {
        if (__state is not { } audit || !Verified.TryAdd((audit.Recipe, audit.Level), 0))
            return;
        var results = new List<string>();
        bool matched = true;
        foreach (var input in audit.Inputs)
        {
            var spent = input.Before - writeInventoryData.CountItem(in writeInventoryData.PerInventoryData[audit.Inventory], input.Item);
            matched &= spent == input.Expected;
            results.Add($"{FactoryProduction.ItemLabel(input.Item)} {input.Stock} vanilla · {input.Expected} expected · {spent} consumed");
        }
        string message = $"Production Efficiency {(matched ? "verified" : "debit mismatch")} · L{audit.Level} · " +
            $"{audit.Product} · {string.Join(" · ", results)}";
        if (Volatile.Read(ref _world) is { } world)
            Volatile.Write(ref _verification, new Verification(world.Scene, message));
        Log.Write(message);
    }

    private static ItemRecipeDefinition AdjustedRecipe(ItemRecipeDefinition recipe, int level)
    {
        if (level == 0)
            return recipe;
        return Recipes.GetOrCreateValue(recipe).GetOrAdd(level, rank =>
        {
            var inputs = recipe.Inputs.ToBuilder();
            bool changed = false;
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                if (!input.Item.IsStackable || !input.Item.IsDivisible ||
                    (input.Item.Type & (ItemTypes.Ore | ItemTypes.Material)) == 0)
                    continue;
                var amount = (FixedPoint)OperationsMath.RecipeInput((double)input.Amount, rank);
                if (amount <= 0 || amount == input.Amount)
                    continue;
                inputs[i] = new ItemAmount(input.Item, amount);
                changed = true;
            }
            if (!changed)
                return recipe;
            var copy = (ItemRecipeDefinition)Clone.Invoke(recipe, null)!;
            _setInputs.Invoke(copy, [inputs.MoveToImmutable()]);
            return copy;
        });
    }
}
