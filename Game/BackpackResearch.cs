using System.Runtime.CompilerServices;
using System.Reflection;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Client.UI.TerminalScreen.Character;
using Keen.Game2.Client.UI.HUD.Character;
using Keen.Game2.Client.UI.TerminalScreen.Inventory;
using Keen.Game2.Simulation.StreamedUI.Terminal.Inventories;
using Keen.VRage.Core;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class BackpackResearch
{
    private sealed record Reading(Session Server, string Key, IdentityId Player, int Level, double Stock, double Applied)
    {
        public string Summary => $"Backpack capacity {Stock:0.##} → {Applied:0.##} kg · +{(Applied / Stock - 1):P0}";
    }

    private static Feature _feature = null!;
    private static Reading? _reading;
    private static Reading? _displayReported;
    private static Reading? _carryReported;
    private sealed record BackpackModel(Session Server, InventoryDefinition Definition);
    private static readonly ConditionalWeakTable<InventoryModel, BackpackModel> PersonalModels = new();
    private sealed record StockBackpack(InventoryDefinition Definition, FixedPoint Mass);
    private static readonly ConditionalWeakTable<InventoryComponent, StockBackpack> StockDefinitions = new();
    private static readonly MethodInfo CopyDefinition = typeof(object)
        .GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static MethodInfo _setDefinition = null!;
    private static MethodInfo _setMaxMass = null!;

    public static void Declare()
    {
        _feature = Feature.Define("TARIAN Suit Logistics", _ => { });
        Feature.Define("TARIAN Backpack Capacity Display", feature =>
        {
            feature.NeedField(typeof(InventoryViewModel), "_parentContainer");
            feature.Postfix(typeof(InventoryViewModel), "get_MaxMass", typeof(BackpackResearch), nameof(ShowInventoryCapacity));
            feature.Postfix(typeof(InventoryContainerViewModel), "get_TotalMaxMass", typeof(BackpackResearch), nameof(ShowContainerCapacity));
            feature.Postfix(typeof(CharacterInventoryViewModel), "get_FilledRatio", typeof(BackpackResearch), nameof(ShowFilledRatio));
            feature.Postfix(typeof(CharacterScreenViewModel), "get_CharacterInventory", typeof(BackpackResearch), nameof(TrackPersonalInventory));
            _setDefinition = feature.NeedProperty(typeof(InventoryModel), nameof(InventoryModel.Definition))?.GetSetMethod(true)!;
            _setMaxMass = feature.NeedProperty(typeof(InventoryDefinition), nameof(InventoryDefinition.MaxMass))?.GetSetMethod(true)!;
            feature.Prefix(typeof(CharacterScreenViewModel), "set_CharacterInventory", typeof(BackpackResearch), nameof(PreparePersonalInventory));
            feature.Postfix(typeof(InventoryModel), nameof(InventoryModel.CanFitItem), typeof(BackpackResearch), nameof(CheckLocalServerModel));
        });
    }

    private static Reading? CurrentBonus()
    {
        var reading = Volatile.Read(ref _reading);
        return reading is { Level: > 0 } && EngineeringTelemetry.IsCurrentServer(reading.Server) ? reading : null;
    }

    private static bool IsBackpack(InventoryContainerViewModel? container, Reading reading)
    {
        if (container is not { IsCharacter: true })
            return false;

        var character = container.Entity;
        if (character.TryGet<OwnershipComponent>()?.Owner is { } owner && (long)owner != 0)
            return owner == reading.Player;

        var controller = Sessions.Client?.SessionComponents.Components
            .OfType<ClientPlayersSessionComponent>().FirstOrDefault()?.LocalPlayerController;
        return controller?.GetTopControllable<CharacterControllableComponent>()?.Entity == character;
    }

    private static void ShowInventoryCapacity(InventoryViewModel __instance,
        InventoryContainerViewModel? ____parentContainer, ref float __result)
    {
        if (CurrentBonus() is not { } reading)
            return;
        if (IsBackpack(____parentContainer, reading) &&
            ReferenceEquals(____parentContainer!.Model.Inventories.FirstOrDefault(IsMainInventory), __instance.Model))
            Track(__instance.Model, reading);
        if (IsTracked(__instance.Model, reading))
            __result = (float)reading.Applied;
    }

    private static bool IsMainInventory(InventoryModel model) =>
        (model.Definition.WhitelistedTypes & ItemTypes.Consumable) == 0;

    private static void Track(InventoryModel model, Reading reading)
    {
        // Replicated client models carry the stock definition. Give the local backpack its
        // own definition so native acceptance checks see the same limit as the server.
        if (model is StreamedInventorySessionComponent.InventoryModelImpl)
            return;
        var tracked = PersonalModels.GetValue(model, item =>
        {
            var definition = WithCapacity(item.Definition, (FixedPoint)reading.Applied);
            _setDefinition.Invoke(item, [definition]);
            Log.Write($"Backpack client acceptance limit: {reading.Applied:0.##} kg.");
            return new BackpackModel(reading.Server, definition);
        });
        if (tracked.Server == reading.Server && tracked.Definition.MaxMass != (FixedPoint)reading.Applied)
            _setMaxMass.Invoke(tracked.Definition, [(FixedPoint)reading.Applied]);
    }

    private static InventoryDefinition WithCapacity(InventoryDefinition source, FixedPoint capacity)
    {
        // Named game definitions can preserve identity through DeepClone. Copy the instance
        // explicitly and only change the numeric limit, leaving shared recipe/filter data alone.
        var copy = (InventoryDefinition)CopyDefinition.Invoke(source, null)!;
        _setMaxMass.Invoke(copy, [capacity]);
        return copy;
    }

    private static bool IsTracked(InventoryModel model, Reading reading) =>
        PersonalModels.TryGetValue(model, out var tracked) && tracked.Server == reading.Server;

    private static void CheckLocalServerModel(InventoryModel __instance, ItemDefinition item, ref bool __result)
    {
        if (__instance is not StreamedInventorySessionComponent.InventoryModelImpl model ||
            CurrentBonus() is not { } reading)
            return;

        var character = model.Component.Entity;
        if (character.Scene == reading.Server.Scene && character.TryGet<CharacterComponent>() is not null &&
            character.TryGet<OwnershipComponent>()?.Owner == reading.Player &&
            ReferenceEquals(FindBackpack(character), model.Component))
            __result = model.Component.Mass.Current < model.Component.Mass.Max &&
                (item.IsStackable || model.Items.Count != model.MaxStacks);
    }

    private static void PreparePersonalInventory(InventoryViewModel? __0) => TrackPersonalInventory(__0);

    private static void TrackPersonalInventory(InventoryViewModel? __result)
    {
        if (__result is not null && CurrentBonus() is { } reading)
            Track(__result.Model, reading);
    }

    private static void ShowContainerCapacity(InventoryContainerViewModel __instance, ref float __result)
    {
        if (CurrentBonus() is { } reading && IsBackpack(__instance, reading) &&
            __instance.Model.Inventories.FirstOrDefault(IsMainInventory) is { ShowInStats: true } model)
        {
            Track(model, reading);
            __result = (float)__instance.Model.MaxMass;
            if (Interlocked.Exchange(ref _displayReported, reading) != reading)
                Log.Write($"Backpack capacity display: {__result:0.##} kg (Suit Logistics L{reading.Level}).");
        }
    }

    private static void ShowFilledRatio(CharacterInventoryViewModel __instance, ref FixedPoint __result)
    {
        if (CurrentBonus() is { } reading &&
            __instance.Inventory is { } inventory &&
            inventory.Inventories.FirstOrDefault(IsMainInventory) is { ShowInStats: true } backpack)
        {
            var capacity = (FixedPoint)reading.Applied;
            foreach (var model in inventory.Inventories)
                if (model.ShowInStats && !ReferenceEquals(model, backpack))
                    capacity += model.MaxMass;
            if (capacity > 0)
                __result = inventory.Mass / capacity;
        }
    }

    public static void Tick(Session server, string key) => _feature.Run(() => Apply(server, key));

    public static string Read(string key, int level)
    {
        var reading = Volatile.Read(ref _reading);
        return reading?.Key == key && reading.Level == level ? reading.Summary :
            "Waiting for a backpack capacity reading.";
    }

    private static void Apply(Session server, string key)
    {
        int level = Math.Clamp(SkillTrainingMonitor.Level(key, "suit"), 0, SkillTree.MaxLevel);
        var previous = Volatile.Read(ref _reading);
        var player = RewardEligibility.Capture(server, key).Player;
        if ((long)player == 0)
        {
            Volatile.Write(ref _reading, null);
            return;
        }

        Reading? latest = null;
        foreach (var entity in server.GetEntitiesOfType<CharacterComponent>())
        {
            if (entity.TryGet<OwnershipComponent>()?.Owner != player ||
                FindBackpack(entity) is not { } inventory ||
                inventory.Definition.MaxMass <= 0 ||
                !entity.Data.TryGet<InventoryComponent.InventoryData>(out var data) ||
                (uint)inventory.InventoryIndex >= (uint)data.PerInventoryData.Count)
                continue;

            var baseline = StockDefinitions.GetValue(inventory, item => new StockBackpack(item.Definition, item.Definition.MaxMass));
            var stock = baseline.Mass;
            var capacity = (FixedPoint)SkillTree.BackpackCapacity((double)stock, level);
            if (_setMaxMass is not null && inventory.Definition.MaxMass != capacity)
                inventory.Definition = level == 0 ? baseline.Definition : WithCapacity(baseline.Definition, capacity);
            if (inventory.Mass.Max != capacity)
            {
                ref var shared = ref entity.Data.GetWritePtr<InventoryComponent.InventoryData>();
                var entry = shared.PerInventoryData[inventory.InventoryIndex];
                entry.MassMax = capacity;
                shared.PerInventoryData[inventory.InventoryIndex] = entry;
            }
            latest = new Reading(server, key, player, level, (double)stock, (double)inventory.Mass.Max);
            if (inventory.Mass.Current > stock && latest != _carryReported)
            {
                _carryReported = latest;
                Log.Write($"Backpack carry verified: {inventory.Mass.Current} kg carried above the {stock} kg stock limit.");
            }
        }

        if (latest != previous)
        {
            Volatile.Write(ref _reading, latest);
            if (latest is not null)
                Log.Write($"Suit Logistics L{level} · {latest.Summary} / +{level * 10}% expected");
        }
    }

    private static InventoryComponent? FindBackpack(Entity character)
    {
        foreach (var inventory in character.All<InventoryComponent>())
            if ((inventory.Definition.WhitelistedTypes & ItemTypes.Consumable) == 0)
                return inventory;
        return null;
    }
}



