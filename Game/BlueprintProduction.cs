using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics.Data;
using GameBuffer = Keen.VRage.Library.Memory.Buffer;

namespace SE2TARIAN.Game;

internal static class BlueprintProduction
{
    internal readonly record struct ProjectionKey(int Root, Guid Definition, RelativeTransform Transform);
    internal sealed record ProjectionSelection(ProjectionSourceComponent Source, EntityObjectBuilder[] Blocks, ProjectionKey[] Keys);
    internal sealed record WeldTarget(string Name, ProjectionSelection[] Projections,
        CubeBlockComponent[] Blocks, CubeGridComponent? Grid = null, bool Repair = false, double? DistanceMetres = null)
    {
        public int ProjectedCount => Projections.Sum(projection => projection.Blocks.Length);

        internal bool SameProjectAs(WeldTarget other) =>
            Repair == other.Repair && (Grid is not null
                ? ReferenceEquals(Grid, other.Grid)
                : other.Grid is null && Projections.Any(projection =>
                    other.Projections.Any(previous => ReferenceEquals(previous.Source, projection.Source))));

        public override string ToString()
        {
            string distance = DistanceMetres is double metres ? $" · {metres:N0} m" : "";
            return Repair ? $"{Name}{distance} · {Blocks.Length} blocks to repair" :
                $"{Name}{distance} · {ProjectedCount} projected · {Blocks.Length} unfinished";
        }
    }
    internal sealed record Part(Guid Item, string Name, int Units);
    internal sealed record Manifest(string Name, int Projections, int Unfinished, Part[] Parts, string Diagnostics,
        WeldTarget[]? WeldTargets = null);
    internal sealed record Input(Guid Item, string Name, double Units, bool IsOre, bool IsIngot = false);
    internal sealed record Route(Guid Output, double UnitsPerRun, Input[] Inputs);
    internal sealed record Preview(Manifest Build, string[] Requirements, string[] Ore, string[] Unresolved, int Supported,
        string[]? Ingots = null);
    internal const int ScanRadiusMetres = 500;
    private const double ScanDistanceSquared = ScanRadiusMetres * ScanRadiusMetres;

    internal static bool WithinRange(Vector3D factoryOrigin, Vector3D target) =>
        (target - factoryOrigin).LengthSquared() <= ScanDistanceSquared;

    internal const float FinishedIntegrity = 1f - 0.00001f;

    internal static Manifest ScanRepairs(Session server, RewardEligibility eligibility, Vector3D origin,
        IReadOnlyList<ShipyardRecord> yards)
    {
        var targets = new List<WeldTarget>();
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (!WithinRange(origin, entity.Data.GetWorldTransform().Position) ||
                entity.TryGet<CubeGridComponent>() is not { } grid ||
                entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Dynamic ||
                ShipyardRegistry.Owner(grid) != eligibility.Player ||
                yards.Any(yard => yard.Grid == GridHelper.GetGridId(entity.Data)))
                continue;
            var blocks = new List<CubeBlockComponent>();
            bool inside = true;
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block is null)
                    continue;
                if (!WithinRange(origin, block.Entity.Data.GetWorldTransform().Position))
                {
                    inside = false;
                    break;
                }
                if (block.EffectiveBuildProgress < FinishedIntegrity)
                    blocks.Add(block);
            }
            if (inside && blocks.Count > 0)
                targets.Add(new WeldTarget(TargetName(grid), [], blocks.ToArray(), grid, Repair: true,
                    DistanceMetres: (entity.Data.GetWorldTransform().Position - origin).Length()));
        }
        return new Manifest("Nearby repairs", 0, targets.Sum(target => target.Blocks.Length), [],
            $"{targets.Count} owned mobile ships with damage within {ScanRadiusMetres} m of the antenna.",
            targets.ToArray());
    }

    internal static bool TryProjectedPosition(GridProjectionsSessionComponent? registry,
        ProjectionSourceComponent source, EntityObjectBuilder builder, out Vector3D position)
    {
        position = default;
        if (source.Entity is not { } entity || !EntityInternalSignalsApi.Constructed(entity) || source.ProjectionData is null)
            return false;
        var parent = ProjectionGrid(registry, source)?.Entity;
        var transform = parent is not null && EntityInternalSignalsApi.Constructed(parent)
            ? parent.Data.GetWorldTransform() : source.Data.GetWorldTransform();
        position = WorldTransform.Transform((Vector3D)builder.GetChildTransform().Position, transform);
        return true;
    }

    public static Manifest Scan(Session server, RewardEligibility eligibility, Vector3D factoryOrigin, bool collectParts = true)
    {

        int projected = 0, unfinished = 0, nearby = 0, excluded = 0, empty = 0, builders = 0;
        int unresolvedBlocks = 0, occupiedProjections = 0, grids = 0, unfinishedNearby = 0, unfinishedExcluded = 0;
        double nearest = double.PositiveInfinity;
        var items = new Dictionary<Guid, (string Name, double Units)>();
        var weldTargets = new List<WeldTarget>();
        var attached = new Dictionary<CubeGridComponent, List<ProjectionSelection>>();
        var registry = server.TryGet<GridProjectionsSessionComponent>();
        var sources = new Dictionary<ProjectionSourceComponent, GridProjectionAABBComponent?>();
        if (registry is not null)
            foreach (var bounds in registry.Projections)
                sources[bounds.Source] = bounds;
        int directSources = 0;
        foreach (var entity in server.GetEntitiesOfType<ProjectionSourceComponent>())
        {
            if (entity.TryGet<ProjectionSourceComponent>() is not { } source)
                continue;
            directSources++;
            sources.TryAdd(source, entity.TryGet<GridProjectionAABBComponent>());
        }
        foreach (var (source, bounds) in sources)
        {
            double distance = (source.Data.GetWorldTransform().Position - factoryOrigin).LengthSquared();
            if (bounds is not null)
            {
                var box = bounds.AggregatedWorldBoundingBox;
                if (box.Min.X <= box.Max.X && box.Min.Y <= box.Max.Y && box.Min.Z <= box.Max.Z)
                    distance = DistanceToBoundsSquared(factoryOrigin, box);
            }
            nearest = Math.Min(nearest, distance);
            if (!(distance <= ScanDistanceSquared))
                continue;
            nearby++;
            var owner = source.Entity.TryGet<OwnershipComponent>()?.Owner;
            var parent = ProjectionGrid(registry, source);
            if (owner is { } identity && (long)identity != 0 && identity != eligibility.Player &&
                (parent is null || !eligibility.Includes(parent.Entity)))
            {
                excluded++;
                continue;
            }
            if (source.ProjectionData is not { } bundle)
            {
                empty++;
                continue;
            }
            builders += bundle.Builders.Count;
            var holograms = new List<EntityObjectBuilder>();
            var keys = new List<ProjectionKey>();
            foreach (var (builder, path) in LiveProjectedBlocks(source))
            {
                if (!TryProjectedPosition(registry, source, builder, out var position) || !WithinRange(factoryOrigin, position))
                    continue;
                var definition = builder.Definition.Definitions.OfType<CubeBlockDefinition>().FirstOrDefault();
                if (definition is null)
                {
                    unresolvedBlocks++;
                    continue;
                }
                if (parent is not null && registry is not null &&
                    (registry.CanMaterializeBlock(source, path, eligibility.Player) & BuildResultEnum.FailedOccupiedGridCells) != 0)
                {
                    occupiedProjections++;
                    continue;
                }
                projected++;
                holograms.Add(builder);
                keys.Add(KeyFor(builder, path));
                if (collectParts)
                    foreach (var part in definition.Items)
                        Add(part.Item, (double)part.Amount);
            }
            if (holograms.Count == 0)
                continue;
            var selection = new ProjectionSelection(source, holograms.ToArray(), keys.ToArray());
            if (parent is null)
                weldTargets.Add(new($"Hologram {weldTargets.Count + 1}", [selection], [], DistanceMetres: Math.Sqrt(distance)));
            else
            {
                if (!attached.TryGetValue(parent, out var selections))
                    attached.Add(parent, selections = []);
                selections.Add(selection);
            }
        }

        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (entity.TryGet<CubeGridComponent>() is not { } grid)
                continue;
            grids++;
            var unfinishedBlocks = new List<CubeBlockComponent>();
            var damagedBlocks = new List<CubeBlockComponent>();
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block is null || block.EffectiveBuildProgress >= FinishedIntegrity ||
                    !WithinRange(factoryOrigin, block.Entity.Data.GetWorldTransform().Position))
                    continue;
                unfinishedNearby++;
                var owner = block.Entity.TryGet<OwnershipComponent>()?.Owner ?? entity.TryGet<OwnershipComponent>()?.Owner;
                if (owner is { } identity && (long)identity != 0 && identity != eligibility.Player && !eligibility.Includes(block.Entity))
                {
                    unfinishedExcluded++;
                    continue;
                }
                (block.BuildProgress < 1f ? unfinishedBlocks : damagedBlocks).Add(block);
            }
            attached.Remove(grid, out var projectionsOnGrid);
            if (unfinishedBlocks.Count > 0 || projectionsOnGrid is not null)
            {
                unfinishedBlocks.AddRange(damagedBlocks);
                unfinished += unfinishedBlocks.Count;
                weldTargets.Add(new(TargetName(grid), projectionsOnGrid?.ToArray() ?? [], unfinishedBlocks.ToArray(), grid,
                    DistanceMetres: (entity.Data.GetWorldTransform().Position - factoryOrigin).Length()));
                if (collectParts)
                {
                    using var required = GameBuffer.Inline10<ItemAmount>("TARIAN construction materials");
                    foreach (var block in unfinishedBlocks)
                    {
                        required.Clear();
                        block.Definition.GetItemsForProgress(required, block.EffectiveBuildProgress, 1f,
                            includeZeroItems: false, block.EphemeralFirstItem);
                        foreach (var part in required)
                            Add(part.Item, (double)(part.Amount - block.CountPrepaidItem(part.Item)));
                    }
                }
            }
        }
        foreach (var (grid, selections) in attached)
            weldTargets.Add(new(TargetName(grid), selections.ToArray(), [], grid,
                DistanceMetres: (grid.Entity.Data.GetWorldTransform().Position - factoryOrigin).Length()));
        string nearestLabel = double.IsFinite(nearest) ? $"{Math.Sqrt(nearest):N0} m" : "none";
        string diagnostics = $"{ScanRadiusMetres} m from shipyard grid origin · projection registry {registry?.Projections.Count ?? 0} · " +
            $"direct sources {directSources} · unique {sources.Count} · nearest {nearestLabel}\n" +
            $"Nearby sources {nearby} · ownership excluded {excluded} · missing bundle {empty} · builders {builders} · " +
            $"unresolved block definitions {unresolvedBlocks} · projected entries already occupied {occupiedProjections}\n" +
            $"Physical grids {grids} · nearby unfinished {unfinishedNearby} · ownership excluded {unfinishedExcluded}\n" +
            string.Join("\n", weldTargets.Select(target => target.ToString()));
        return new Manifest("Nearby construction", projected, unfinished, items.Select(entry =>
            new Part(entry.Key, entry.Value.Name, checked((int)Math.Ceiling(entry.Value.Units))))
            .OrderBy(part => part.Name).ToArray(), diagnostics, weldTargets.ToArray());

        void Add(ItemDefinition item, double amount)
        {
            if (amount <= 0)
                return;
            var current = items.GetValueOrDefault(item.Guid);
            items[item.Guid] = (FactoryProduction.ItemLabel(item), current.Units + amount);
        }
    }

    private static string TargetName(CubeGridComponent grid)
    {
        string name = grid.DisplayName.EvaluateText();
        return string.IsNullOrWhiteSpace(name) || name.Equals("Grid", StringComparison.OrdinalIgnoreCase)
            ? $"Grid {GridHelper.GetGridId(grid.Entity.Data)}" : name;
    }

    public static Preview Estimate(Manifest build, IReadOnlyDictionary<Guid, Route> routes, Func<Guid, double> inStock,
        bool creditIntermediateStock = false)
    {
        var ore = new Dictionary<Guid, (string Name, double Units)>();
        var ingots = new Dictionary<Guid, (string Name, double Units)>();
        var unresolved = new HashSet<string>();
        var requirements = new List<string>();
        var remainingStock = new Dictionary<Guid, double>();
        int supported = 0;
        var missingParts = build.Parts.Select(part => (Part: part, Missing: creditIntermediateStock
            ? Shortage(part.Item, part.Units) : Math.Max(0, part.Units - inStock(part.Item)))).ToArray();
        foreach (var (part, missing) in missingParts)
        {
            bool hasRecipe = routes.ContainsKey(part.Item);
            if (hasRecipe && missing > 0)
                supported++;
            requirements.Add($"{part.Name} · {missing:N0} short / {part.Units:N0} required" +
                (!hasRecipe && missing > 0 ? " · no factory recipe" : ""));
            if (missing > 0)
                Expand(part.Item, part.Name, missing, [], 0);
        }
        return new Preview(build, requirements.ToArray(),
            ore.Values.OrderBy(item => item.Name).Select(item => $"{item.Units:N2} × {item.Name}").ToArray(),
            unresolved.OrderBy(name => name).ToArray(), supported,
            ingots.Values.OrderBy(item => item.Name).Select(item => $"{item.Units:N2} × {item.Name}").ToArray());

        void Expand(Guid item, string name, double units, HashSet<Guid> path, int depth)
        {
            if (depth >= 12 || !routes.TryGetValue(item, out var route) || route.UnitsPerRun <= 0 || !path.Add(item))
            {
                unresolved.Add(name);
                return;
            }
            double runs = Math.Ceiling(units / route.UnitsPerRun);
            foreach (var input in route.Inputs)
            {
                double count = input.Units * runs;
                if (creditIntermediateStock) count = Shortage(input.Item, count);
                if (count <= 0) continue;
                if (input.IsOre)
                {
                    var current = ore.GetValueOrDefault(input.Item);
                    ore[input.Item] = (input.Name, current.Units + count);
                }
                else
                {
                    if (input.IsIngot)
                    {
                        var current = ingots.GetValueOrDefault(input.Item);
                        ingots[input.Item] = (input.Name, current.Units + count);
                    }
                    Expand(input.Item, input.Name, count, path, depth + 1);
                }
            }
            path.Remove(item);
        }

        double Shortage(Guid item, double units)
        {
            if (!remainingStock.TryGetValue(item, out double available))
                available = Math.Max(0, inStock(item));
            double used = Math.Min(available, units);
            remainingStock[item] = available - used;
            return units - used;
        }
    }

    internal readonly record struct HullValue(decimal Credits, bool Partial, decimal ConditionCredits = 0, int Blocks = 0)
    {
        internal string Display => Partial ? $"{Credits:N0} CR (partial)" : $"{Credits:N0} CR";
    }

    internal static HullValue ValueHull(WeldTarget target)
        => ValueHull(target.Grid, target.Projections.SelectMany(projection => projection.Blocks)
            .Select(builder => builder.Definition.Definitions.OfType<CubeBlockDefinition>().First()));

    internal static HullValue ValueHull(CubeGridComponent? grid, IEnumerable<CubeBlockDefinition>? projections = null)
    {
        var cached = new Dictionary<CubeBlockDefinition, HullValue>();
        decimal total = 0;
        decimal conditionTotal = 0;
        bool partial = false;
        int blocks = 0;
        if (grid is not null)
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
                if (block is not null)
                    Add(block.Definition, Math.Clamp(block.HealthIntegrity * block.EffectiveBuildProgress, 0f, 1f));
        if (projections is not null)
            foreach (var definition in projections)
                Add(definition, 1f);
        return new(total, partial, conditionTotal, blocks);

        void Add(CubeBlockDefinition definition, float condition)
        {
            if (!cached.TryGetValue(definition, out var estimate))
            {
                using var parts = GameBuffer.Inline10<ItemAmount>("Tarian hull valuation");
                definition.GetItemsForProgress(parts, 0f, 1f);
                decimal value = 0;
                bool missing = false;
                foreach (var part in parts)
                {
                    if (part.Amount <= 0) continue;
                    decimal unitPrice = CommodityPricing.KeenUnitPrice(part.Item.Guid);
                    missing |= unitPrice == 0;
                    value += unitPrice * (decimal)(double)part.Amount;
                }
                cached[definition] = estimate = new(value, missing);
            }
            total += estimate.Credits;
            conditionTotal += estimate.Credits * (decimal)condition;
            partial |= estimate.Partial;
            blocks++;
        }
    }

    public static Manifest ForDelivery(Manifest scan, WeldTarget target)
    {
        var parts = new Dictionary<ItemDefinition, double>();
        foreach (var hologram in target.Projections.SelectMany(projection => projection.Blocks))
        {
            using var required = GameBuffer.Inline10<ItemAmount>("Tarian blueprint requirements");
            var definition = hologram.Definition.Definitions.OfType<CubeBlockDefinition>().First();
            definition.GetItemsForProgress(required, 0f, 1f);
            foreach (var part in required)
                Add(part.Item, (double)part.Amount);
        }
        foreach (var block in target.Blocks)
        {
            if (block.Grid is not { } grid || !ContainsBlock(grid, block))
                continue;
            using var required = GameBuffer.Inline10<ItemAmount>("Tarian unfinished block requirements");
            block.Definition.GetItemsForProgress(required, block.EffectiveBuildProgress, 1f,
                includeZeroItems: false, block.EphemeralFirstItem);
            foreach (var part in required)
                Add(part.Item, (double)(part.Amount - block.CountPrepaidItem(part.Item)));
        }
        return scan with { Name = target.Name, Projections = target.ProjectedCount, Unfinished = target.Blocks.Length,
            Parts = parts.Select(entry => new Part(entry.Key.Guid, FactoryProduction.ItemLabel(entry.Key),
                checked((int)Math.Ceiling(entry.Value)))).OrderBy(part => part.Name).ToArray() };

        void Add(ItemDefinition item, double amount)
        {
            if (amount > 0)
                parts[item] = parts.GetValueOrDefault(item) + amount;
        }
    }

    internal static bool ContainsBlock(CubeGridComponent grid, CubeBlockComponent block)
    {
        foreach (var candidate in grid.CubeBlockStorage.GetAllCubeBlocks())
            if (ReferenceEquals(candidate, block))
                return true;
        return false;
    }

    internal static CubeGridComponent? ProjectionGrid(GridProjectionsSessionComponent? registry, ProjectionSourceComponent source) =>
        registry?.TryGetParentGrid(source) ??
        source.Entity.TryGet<AttachedToGridComponent>()?.AttachedGrid?.TryGet<CubeGridComponent>();

    internal static ProjectionKey KeyFor(EntityObjectBuilder builder, ProjectionSourceComponent.ChildRef path) =>
        new(path.Hierarchy[0], builder.Definition.Definitions.OfType<CubeBlockDefinition>().First().Guid, builder.GetChildTransform());

    internal static IEnumerable<(EntityObjectBuilder Builder, ProjectionSourceComponent.ChildRef Path)>
        LiveProjectedBlocks(ProjectionSourceComponent source)
    {
        if (source.ProjectionData is not { } bundle)
            yield break;
        var bounds = source.Entity.TryGet<GridProjectionAABBComponent>();
        var seen = new HashSet<EntityObjectBuilder>(ReferenceEqualityComparer.Instance);
        for (int root = 0; root < bundle.Roots; root++)
            for (int index = 0; ; index++)
            {
                var path = new ProjectionSourceComponent.ChildRef([root, index]);
                if (path.TryGet(bundle) is not { } builder)
                    break;
                if (!builder.Has<CubeBlockComponent>() || seen.Contains(builder))
                    continue;
                var definition = builder.Definition.Definitions.OfType<CubeBlockDefinition>().FirstOrDefault();
                if (bounds is not null && definition is not null)
                {
                    var cells = definition.GetTransformedOccupiedCellGroups(builder.GetChildTransform());
                    bool indexed = false;
                    foreach (var group in cells)
                    {
                        if (bounds.TryGetBlockAt(root, group.Min) is not { } indexedPath || !indexedPath.Equals(path))
                            continue;
                        indexed = true;
                        break;
                    }
                    if (!indexed)
                        continue;
                }
                seen.Add(builder);
                yield return (builder, path);
            }
    }

    private static double DistanceToBoundsSquared(Vector3D position, BoundingBoxD bounds)
    {
        double x = position.X - Math.Clamp(position.X, bounds.Min.X, bounds.Max.X);
        double y = position.Y - Math.Clamp(position.Y, bounds.Min.Y, bounds.Max.Y);
        double z = position.Z - Math.Clamp(position.Z, bounds.Min.Z, bounds.Max.Z);
        return x * x + y * y + z * z;
    }
}
