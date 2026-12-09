using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using System.Diagnostics;
using SE2Core;
using GameBuffer = Keen.VRage.Library.Memory.Buffer;

namespace SE2TARIAN.Game;

internal sealed class ConstructionDelivery(Guid factory, int shipyardGrid, BlueprintProduction.WeldTarget target,
    ShipyardPricing pricing, string? shipClass = null, string? shipName = null, Guid? loan = null, long financedCredits = 0)
{
    public Guid Factory { get; } = factory;
    public int ShipyardGrid { get; } = shipyardGrid;
    public string? ShipClass { get; } = shipClass;
    public string? ShipName { get; } = shipName;
    public CubeGridComponent? CompletedShip { get; private set; }
    public bool ReachedCompletion { get; private set; }
    public bool WorkStarted { get; private set; }
    public ShipyardPricing Pricing { get; } = pricing;
    public Guid? Loan { get; } = loan;
    public string PaymentReceipt => Loan.HasValue
        ? $"{financedCredits:N0} CR paid by {YardLoan.Lender}" : $"{Pricing.Credits:N0} CR paid";
    public string TargetName => target.Name;
    public bool IsRepair => target.Repair;
    public int TotalBlocks => _initialBlocks;
    public int WeldedBlocks => Math.Min(_totalWelded, _initialBlocks);
    public int SecondsToPass => _seconds;
    public int InitialParts { get; } = BlueprintProduction.ForDelivery(new(target.Name, 0, 0, [], ""), target).Parts.Sum(part => part.Units);
    private const int CycleSeconds = 10;
    private int _seconds = Math.Min(CycleSeconds, pricing.Seconds);
    private int _scheduledSeconds;
    private readonly int _initialBlocks = target.ProjectedCount + target.Blocks.Length;
    private int _totalWelded;
    private int _totalGone;
    private bool _started;
    private string? _lastWait;
    private string? _lastCycle;
    private readonly Dictionary<ProjectionSourceComponent, HashSet<BlueprintProduction.ProjectionKey>> _remaining =
        target.Projections.ToDictionary(projection => projection.Source, projection => projection.Keys.ToHashSet());
    private readonly HashSet<(ProjectionSourceComponent Source, BlueprintProduction.ProjectionKey Key)> _previouslyMissing = [];
    private readonly List<CubeBlockComponent> _blocks = [.. target.Blocks];
    private readonly List<CubeBlockComponent> _registrationBlocks = shipClass is null ? [] : [.. target.Blocks];

    internal BlueprintProduction.Manifest RemainingMaterials()
    {
        var projections = target.Projections.Select(projection =>
        {
            var blocks = _remaining.TryGetValue(projection.Source, out var remaining)
                ? projection.Blocks.Zip(projection.Keys).Where(entry => remaining.Contains(entry.Second)).ToArray() : [];
            return projection with { Blocks = blocks.Select(entry => entry.First).ToArray(),
                Keys = blocks.Select(entry => entry.Second).ToArray() };
        }).Where(projection => projection.Keys.Length > 0).ToArray();
        return BlueprintProduction.ForDelivery(new(target.Name, 0, 0, [], ""),
            target with { Projections = projections, Blocks = [.. _blocks] });
    }

    public (string Status, bool Complete) Tick(Session server, RewardEligibility eligibility,
        Vector3D? factoryOrigin, (string Name, InventoryComponent Inventory)[] inventories, InventoryComponent[] supplyOutputs)
    {
        var owner = eligibility.Player;
        if (factoryOrigin is not { } origin)
            return WaitFor("Delivery paused · [Shipyard] antenna unavailable");
        if ((long)owner == 0 || inventories.Length == 0)
            return WaitFor("Delivery waiting for shipyard storage");
        if (target.Repair && target.Grid is { } repairGrid)
        {
            if (ShipyardRegistry.Owner(repairGrid) != owner)
                return Stop("Repair stopped because ship ownership changed");
            if (!PhysicalShipyard.IsInside(server, target, origin))
                return WaitFor("Repair paused · the whole ship must be within 500 m of the antenna");
        }
        if (!_started)
        {
            _started = true;
            Log.Write($"Construction delivery timer started · {target.Name} · {_seconds} seconds");
            return Countdown();
        }
        if (_seconds > 0 && --_seconds > 0)
            return Countdown();
        int scheduled = Math.Min(Pricing.Seconds, _scheduledSeconds + CycleSeconds);
        int released = (int)((long)_initialBlocks * scheduled / Pricing.Seconds);
        int budget = Math.Max(0, released - (_initialBlocks - _blocks.Count - _remaining.Values.Sum(keys => keys.Count)));
        long passStarted = Stopwatch.GetTimestamp();

        var registry = server.TryGet<GridProjectionsSessionComponent>();
        var registered = registry?.Projections.Select(bounds => bounds.Source).ToHashSet() ?? [];
        foreach (var entity in server.GetEntitiesOfType<ProjectionSourceComponent>())
            if (entity.TryGet<ProjectionSourceComponent>() is { } source)
                registered.Add(source);
        foreach (var source in _remaining.Keys)
            if (registered.Contains(source) &&
                source.Entity.TryGet<OwnershipComponent>()?.Owner is { } projectionOwner &&
                (long)projectionOwner != 0 && projectionOwner != owner &&
                (BlueprintProduction.ProjectionGrid(registry, source) is not { } parent || !eligibility.Includes(parent.Entity)))
                return Stop("Delivery stopped because hologram ownership changed");
        var projections = FindProjections();
        var confirmed = projections.Select(projection => (projection.Source, projection.Key)).ToHashSet();
        var missingNow = _remaining.SelectMany(entry => entry.Value.Select(key => (Source: entry.Key, Key: key)))
            .Where(entry => !confirmed.Contains(entry)).ToArray();
        int changedHolograms = 0;
        foreach (var entry in missingNow)
        {
            if (!_previouslyMissing.Contains(entry))
            {
                changedHolograms++;
                continue;
            }
            RemoveProjection(entry.Source, entry.Key);
            _totalGone++;
        }
        _previouslyMissing.Clear();
        foreach (var entry in missingNow)
            if (_remaining.TryGetValue(entry.Source, out var keys) && keys.Contains(entry.Key))
                _previouslyMissing.Add(entry);

        var plans = new List<(CubeBlockComponent Block, float Progress, ItemAmount[] Parts)>();
        int distantPhysical = 0;
        foreach (var block in _blocks)
        {
            if (block.Grid is not { } grid || !BlueprintProduction.ContainsBlock(grid, block))
                return Stop("Delivery stopped because a selected block was removed");
            if (target.Repair && !ReferenceEquals(grid, target.Grid))
                return Stop("Repair stopped because a selected block moved to another grid");
            var blockOwner = block.Entity.TryGet<OwnershipComponent>()?.Owner ?? grid.Entity.TryGet<OwnershipComponent>()?.Owner;
            if (blockOwner is { } identity && (long)identity != 0 && identity != owner && !eligibility.Includes(block.Entity))
                return Stop("Delivery stopped because block ownership changed");
            if (block.EffectiveBuildProgress >= CompletionIntegrity)
                continue;
            if (!BlueprintProduction.WithinRange(origin, block.Entity.Data.GetWorldTransform().Position))
            {
                distantPhysical++;
                continue;
            }
            float progress = 1f;
            var parts = PartsFor(block, ref progress);
            plans.Add((block, progress, parts));
        }

        var debits = new Dictionary<(string Container, ItemDefinition Item), FixedPoint>();
        var missingHolograms = new HashSet<(ProjectionSourceComponent Source, BlueprintProduction.ProjectionKey Key)>();
        var distantHolograms = new HashSet<(ProjectionSourceComponent Source, BlueprintProduction.ProjectionKey Key)>();
        var placementFailures = new Dictionary<(ProjectionSourceComponent Source, BlueprintProduction.ProjectionKey Key), BuildResultEnum>();
        var missingItems = new HashSet<string>();
        string? nextPart = null;
        int missingPhysicalBlocks = 0;
        int welded = 0, blocked = 0;
        foreach (var (block, progress, parts) in plans)
        {
            if (!HasParts(parts))
            {
                missingPhysicalBlocks++;
                continue;
            }
            if (budget <= 0)
                continue;
            if (Weld(block, progress))
            {
                welded++;
                budget--;
            }
            else
                blocked++;
        }

        // The game checks mount points against the blocks already placed. Retry blocked cells
        // after a successful placement so later blocks can connect to their new neighbours.
        while (projections.Count > 0 && budget > 0)
        {
            bool advanced = false;
            for (int i = projections.Count - 1; i >= 0 && budget > 0; i--)
            {
                var (source, builder, path, projectionKey) = projections[i];
                if (missingHolograms.Contains((source, projectionKey)) || !ReferenceEquals(source.TryGetOB(path), builder))
                    continue;
                var key = (source, projectionKey);
                if (!BlueprintProduction.TryProjectedPosition(registry, source, builder, out var position) ||
                    !BlueprintProduction.WithinRange(origin, position))
                {
                    distantHolograms.Add(key);
                    continue;
                }
                distantHolograms.Remove(key);
                var placement = registry!.CanMaterializeBlock(source, path, owner);
                if (placement != BuildResultEnum.Success)
                {
                    placementFailures[key] = placement;
                    continue;
                }
                placementFailures.Remove(key);
                var projectedDefinition = builder.Definition.Definitions.OfType<CubeBlockDefinition>().First();
                using var requirements = GameBuffer.Inline10<ItemAmount>("Tarian hologram requirements");
                projectedDefinition.GetItemsForProgress(requirements, 0f, 1f);
                var requiredParts = new List<ItemAmount>();
                foreach (var part in requirements)
                    requiredParts.Add(part);
                if (!HasParts(requiredParts))
                {
                    missingHolograms.Add(key);
                    continue;
                }
                var (result, entity) = registry.TryMaterializeBlock(source, path, owner);
                if (entity?.TryGet<CubeBlockComponent>() is not { } block)
                {
                    placementFailures[key] = result;
                    continue;
                }
                var definition = block.Definition;
                budget--;
                WorkStarted = true;
                if (ShipClass is not null)
                    _registrationBlocks.Add(block);
                using var initial = GameBuffer.Inline10<ItemAmount>("Tarian delivery placement");
                definition.GetItemsForProgress(initial, 0f, definition.GetInitialBuildProgress());
                foreach (var part in initial)
                    Consume(part.Item, part.Amount);
                float progress = 1f;
                if (HasParts(PartsFor(block, ref progress)) && Weld(block, progress))
                    welded++;
                else
                {
                    blocked++;
                    _blocks.Add(block);
                }
                projections.RemoveAt(i);
                RemoveProjection(source, projectionKey);
                advanced = true;
            }
            if (!advanced)
                break;
            projections = FindProjections();
        }

        int missing = missingHolograms.Count + missingPhysicalBlocks;
        int outOfRange = distantPhysical + distantHolograms.Count;
        blocked += _remaining.Values.Sum(blocks => blocks.Count) - missingHolograms.Count - changedHolograms - distantHolograms.Count;
        _blocks.RemoveAll(block => block.EffectiveBuildProgress >= CompletionIntegrity);
        _totalWelded += welded;
        int left = _blocks.Count + _remaining.Values.Sum(blocks => blocks.Count);
        double elapsedMs = Stopwatch.GetElapsedTime(passStarted).TotalMilliseconds;
        if (elapsedMs >= 8)
            Log.Write($"Construction delivery timing · {elapsedMs:F1} ms · {left} blocks left");
        foreach (var (key, amount) in debits)
            Log.Write($"Construction delivery debit · {key.Container} · {amount} × {FactoryProduction.ItemLabel(key.Item)}");
        if (_blocks.Count == 0 && _remaining.Count == 0)
        {
            ReachedCompletion = _totalGone == 0;
            if (ShipClass is not null && ReachedCompletion && _registrationBlocks.Count > 0 &&
                _registrationBlocks[0].Grid is { } ship)
            {
                var live = new HashSet<CubeBlockComponent>();
                foreach (var block in ship.CubeBlockStorage.GetAllCubeBlocks())
                    if (block is not null)
                        live.Add(block);
                if (_registrationBlocks.All(block => live.Contains(block) && block.EffectiveBuildProgress >= 1f))
                    CompletedShip = ship;
            }
            return ReachedCompletion
                ? Stop($"{(target.Repair ? "Repair complete" : "Delivery complete")} · {_totalWelded} blocks welded")
                : Stop($"Delivery stopped · {_totalWelded} blocks welded · {_totalGone} projections changed or disappeared. Rescan the target.");
        }

        string shortages = string.Join(", ", missingItems.OrderBy(item => item));
        int noMount = placementFailures.Values.Count(result => result.HasFlag(BuildResultEnum.FailedMissingMountPoint));
        string cycle = $"{left} blocks left · {welded} welded this pass · {missing} need parts · {noMount} need a mount point" +
            (outOfRange == 0 ? "" : $" · {outOfRange} beyond {BlueprintProduction.ScanRadiusMetres} m from shipyard") +
            (blocked > noMount ? $" · {blocked - noMount} otherwise blocked" : "") +
            (changedHolograms == 0 ? "" : $" · {changedHolograms} holograms changed") +
            (nextPart is null ? "" : $"\nNext block needs {nextPart}");
        if (_lastCycle != cycle)
        {
            Log.Write($"Construction delivery cycle · {cycle.Replace("\n", " · ")}" +
                (missingItems.Count == 0 ? "" : $" · Shortages {shortages}"));
            foreach (var failure in placementFailures.Values.GroupBy(result => result).OrderByDescending(group => group.Count()))
            {
                string reason = failure.Key == BuildResultEnum.Success ? "Block entity unavailable after placement" : failure.Key.ToString();
                Log.Write($"Construction delivery placement rejected · {failure.Count()} · {reason}");
            }
            foreach (var (source, builder, _, key) in projections.Where(entry =>
                placementFailures.GetValueOrDefault((entry.Source, entry.Key)).HasFlag(BuildResultEnum.FailedMissingMountPoint)).Take(4))
            {
                string blockName = builder.Definition.Definitions.OfType<CubeBlockDefinition>()
                    .FirstOrDefault()?.LocalizableBlockTypeDisplayName.EvaluateText() ?? key.Definition.ToString();
                if (BlueprintProduction.TryProjectedPosition(registry, source, builder, out var position))
                {
                    var offset = position - origin;
                    Log.Write($"Construction delivery mount point · {blockName} · antenna offset X {offset.X:F2}, Y {offset.Y:F2}, Z {offset.Z:F2} m");
                }
            }
        }
        _lastCycle = cycle;
        _scheduledSeconds = scheduled;
        _seconds = scheduled < Pricing.Seconds ? Math.Min(CycleSeconds, Pricing.Seconds - scheduled) : CycleSeconds;
        return Countdown();

        bool HasParts(IEnumerable<ItemAmount> parts)
        {
            bool ready = true;
            foreach (var group in parts.GroupBy(part => part.Item))
            {
                FixedPoint amount = 0;
                foreach (var part in group)
                    amount += part.Amount;
                var available = Available(group.Key);
                foreach (var output in supplyOutputs)
                {
                    if (available >= amount)
                        break;
                    Stage(group.Key, amount - available, output);
                    available = Available(group.Key);
                }
                if (available >= amount)
                    continue;
                missingItems.Add(FactoryProduction.ItemLabel(group.Key));
                nextPart ??= $"{amount - available} × {FactoryProduction.ItemLabel(group.Key)} · {available} available / {amount} required in shipyard supply";
                ready = false;
            }
            return ready;
        }

        bool Weld(CubeBlockComponent block, float progress)
        {
            float before = block.EffectiveBuildProgress;
            block.ChangeBuildProgress(progress);
            float after = block.EffectiveBuildProgress;
            if (after <= before)
                return false;
            WorkStarted = true;
            using var actual = GameBuffer.Inline10<ItemAmount>("Tarian delivery components used");
            block.Definition.GetItemsForProgress(actual, before, after, includeZeroItems: false, block.EphemeralFirstItem);
            foreach (var part in actual)
            {
                var amount = part.Amount;
                while (amount >= 1 && block.TryConsumePrepaidItem(part.Item))
                    amount -= 1;
                Consume(part.Item, amount);
            }
            return after >= CompletionIntegrity;
        }

        List<(ProjectionSourceComponent Source, EntityObjectBuilder Builder, ProjectionSourceComponent.ChildRef Path,
            BlueprintProduction.ProjectionKey Key)> FindProjections()
        {
            var found = new List<(ProjectionSourceComponent, EntityObjectBuilder, ProjectionSourceComponent.ChildRef, BlueprintProduction.ProjectionKey)>();
            foreach (var (source, selected) in _remaining)
            {
                if (!registered.Contains(source))
                    continue;
                foreach (var (builder, path) in BlueprintProduction.LiveProjectedBlocks(source))
                {
                    if (!builder.Definition.Definitions.OfType<CubeBlockDefinition>().Any())
                        continue;
                    var key = BlueprintProduction.KeyFor(builder, path);
                    if (selected.Contains(key))
                        found.Add((source, builder, path, key));
                }
            }
            return found;
        }

        void RemoveProjection(ProjectionSourceComponent source, BlueprintProduction.ProjectionKey key)
        {
            var remainingOnSource = _remaining[source];
            remainingOnSource.Remove(key);
            if (remainingOnSource.Count == 0)
                _remaining.Remove(source);
        }

        FixedPoint Available(ItemDefinition item)
        {
            FixedPoint available = 0;
            foreach (var (_, inventory) in inventories)
                available += inventory.CountItem(item);
            return available;
        }

        void Stage(ItemDefinition item, FixedPoint missing, InventoryComponent output)
        {
            foreach (var (container, inventory) in inventories)
            {
                if (ReferenceEquals(output, inventory))
                    continue;
                FixedPoint moved = 0;
                for (int slot = output.Items.Length - 1; slot >= 0 && missing > 0; slot--)
                {
                    if (output.Items[slot].Definition != item)
                        continue;
                    var transferred = output.TransferByIdx(inventory, slot, null, missing, allowPartial: true);
                    missing -= transferred;
                    moved += transferred;
                }
                if (moved > 0)
                    Log.Write($"Construction delivery staged · {container} · {moved} × {FactoryProduction.ItemLabel(item)} from assembler output");
                if (missing <= 0)
                    break;
            }
        }

        void Consume(ItemDefinition item, FixedPoint amount)
        {
            foreach (var (container, inventory) in inventories)
            {
                while (amount > 0)
                {
                    var removed = inventory.RemoveItemByDef(item, amount).Amount;
                    if (removed <= 0)
                        break;
                    var key = (container, item);
                    debits[key] = debits.GetValueOrDefault(key) + removed;
                    amount -= removed;
                }
                if (amount <= 0)
                    return;
            }
            if (amount > 0)
                Log.Write($"Construction delivery could not debit {amount} × {FactoryProduction.ItemLabel(item)}.");
        }
    }

    private (string, bool) Countdown()
    {
        string time = $"{(target.Repair ? "Shipyard repair" : "Construction delivery")} · next pass in {_seconds}s · paid {Pricing.Credits:N0} CR";
        return (_lastCycle is null ? time : $"{time}\n{_lastCycle}", false);
    }

    private float CompletionIntegrity => target.Repair ? BlueprintProduction.FinishedIntegrity : 1f;

    private (string, bool) WaitFor(string message)
    {
        if (_lastWait != message)
        {
            _lastWait = message;
            Log.Write(message);
        }
        return (message, false);
    }

    private static ItemAmount[] PartsFor(CubeBlockComponent block, ref float progress)
    {
        using var buffer = GameBuffer.Inline10<ItemAmount>("Tarian delivery weld");
        block.GetItemsDelta(buffer, ref progress);
        var parts = new List<ItemAmount>();
        foreach (var part in buffer)
        {
            var needed = part.Amount - block.CountPrepaidItem(part.Item);
            if (needed > 0)
                parts.Add(new(part.Item, needed));
        }
        return parts.ToArray();
    }

    private static (string, bool) Stop(string message)
    {
        Log.Write(message);
        return (message, true);
    }
}
