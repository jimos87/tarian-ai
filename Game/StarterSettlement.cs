using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Missions;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production.ItemConverters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class StarterSettlement
{
    internal readonly record struct Handover(int Core, int Production);
    private sealed record Survey(string Key, string Status, Scene Scene, Handover? Ready);
    private sealed record Candidate(int Id, string Name, double Distance, long Owner, bool Named,
        int Blocks, int Built, int Damaged, int ReadyMachines, int Machines, int Cargo, double X, double Y, double Z, string Details);
    private static Feature _feature = null!;
    private static Survey? _survey;
    private static Session? _session;
    private static string? _key, _lastReport;
    private static double _nextScan;
    private static long _lastCraftTrace;

    internal static void Declare() => _feature = Feature.Define("Tarian Starter Settlement Survey", feature =>
        feature.Prefix(typeof(BackpackItemConverterComponent), nameof(BackpackItemConverterComponent.CraftRecipe),
            typeof(StarterSettlement), nameof(TraceBackpackRecipe), args: [typeof(ItemRecipeDefinition)]));

    internal static string? Read(string key) =>
        Volatile.Read(ref _survey) is { } survey && survey.Key == key ? survey.Status : null;

    internal static Handover? ReadySite(string key) =>
        Volatile.Read(ref _survey) is { } survey && survey.Key == key ? survey.Ready : null;

    internal static void Tick(Session server, string key, double now) => _feature.Run(() =>
    {
        if (!ReferenceEquals(server, _session) || _key != key)
        {
            _session = server;
            _key = key;
            _nextScan = now;
            _lastReport = null;
            Volatile.Write(ref _survey, null);
            Interlocked.Exchange(ref _lastCraftTrace, 0);
        }
        if (now < _nextScan) return;
        _nextScan = now + 15;
        var missions = server.SessionComponents.Components.OfType<MissionSessionComponent>().FirstOrDefault();
        if (missions is null || missions.Objectives.Count == 0)
        {
            Volatile.Write(ref _survey, null);
            return;
        }

        bool story =
            missions.Objectives.Any(objective => objective.Id.StartsWith("$BuildaShip_", StringComparison.Ordinal)) ||
            missions.TryGetObjective("CrashSite") is not null && missions.TryGetObjective("ClearCrashSiteObj") is not null;
        var player = server.SessionComponents.Components.OfType<IdentitiesSessionComponent>().FirstOrDefault()?.LocalIdentity ?? default;
        var character = (long)player == 0 ? null : server.GetEntitiesOfType<CharacterComponent>()
            .FirstOrDefault(entity => entity.TryGet<OwnershipComponent>()?.Owner == player);
        var position = character?.Data.GetWorldTransform().Position;
        var candidates = new List<Candidate>();
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (entity.TryGet<CubeGridComponent>() is not { } grid) continue;
            string name = grid.DisplayName.EvaluateText() ?? "";
            bool named = IsStarterName(name);
            double distance = position is { } origin ? (entity.Data.GetWorldTransform().Position - origin).Length() : double.PositiveInfinity;
            if (!named && (!story || distance > 350)) continue;
            if (entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static) continue;
            var candidate = Inspect(entity, grid, name, named, distance);
            if (named || candidate.Machines > 0) candidates.Add(candidate);
        }
        var ordered = candidates.OrderByDescending(candidate => candidate.Named)
            .ThenByDescending(candidate => candidate.Machines > 0)
            .ThenBy(candidate => candidate.Distance).ThenBy(candidate => candidate.Id)
            .Take(8).ToArray();
        var likely = ordered.Where(candidate => candidate.Named && candidate.Machines > 0).ToArray();
        var cores = candidates.Where(candidate => story && candidate.Id >= 0 && (long)player != 0 &&
            IsStarterCoreName(candidate.Name) && candidate.Distance <= 350 &&
            (candidate.Owner == 0 || candidate.Owner == (long)player)).ToArray();
        Handover? handover = null;
        if (cores.Length == 1)
        {
            var core = cores[0];
            var production = candidates.Where(candidate => candidate.Id >= 0 && candidate.Machines > 0 &&
                candidate.ReadyMachines == candidate.Machines && candidate.Owner == core.Owner &&
                (candidate.Id == core.Id || IsNear(core, candidate))).OrderByDescending(candidate => candidate.Id == core.Id)
                .ThenByDescending(candidate => candidate.Named).ThenBy(candidate => candidate.Distance).FirstOrDefault();
            if (production is not null) handover = new(core.Id, production.Id);
        }
        string status = handover.HasValue ? $"Starter settlement ready · {cores[0].Name} · production restored." : likely.Length switch
        {
            1 => $"Starter settlement candidate · {likely[0].Name} · {likely[0].Built}/{likely[0].Blocks} blocks built · {likely[0].Damaged} damaged · {likely[0].ReadyMachines}/{likely[0].Machines} production machines operational.",
            > 1 => "Multiple starter settlement candidates detected. Check the survey log for their grid IDs and machines.",
            _ => "Starter settlement survey active. Approach the Farm to inspect nearby production grids."
        };
        Volatile.Write(ref _survey, new Survey(key, status, server.Scene, handover));
        string report = $"Story markers {(story ? "matched" : "unverified")} · handover {(handover is { } site ? $"{site.Core}/{site.Production}" : "pending")} · {string.Join(" | ", ordered.Select(Describe))}";
        if (report == _lastReport) return;
        _lastReport = report;
        Log.Write($"Starter settlement survey · {report}");
    });

    private static bool IsNear(Candidate core, Candidate other)
    {
        double x = core.X - other.X, y = core.Y - other.Y, z = core.Z - other.Z;
        return x * x + y * y + z * z <= 100 * 100;
    }

    private static bool IsStarterCoreName(string name) =>
        name.Equals("The Farm", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("The Barn", StringComparison.OrdinalIgnoreCase);

    private static bool IsStarterName(string name) =>
        name.Equals("The Farm", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("The Farm - ", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("The Barn", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("The Barn - ", StringComparison.OrdinalIgnoreCase);

    private static Candidate Inspect(Entity entity, CubeGridComponent grid, string name, bool named, double distance)
    {
        int count = 0, built = 0, damaged = 0, ready = 0, machines = 0, cargo = 0;
        var details = new List<string>();
        foreach (var component in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (component is null) continue;
            count++;
            bool complete = component.EffectiveBuildProgress >= BlueprintProduction.FinishedIntegrity;
            if (complete) built++;
            if (component.HealthIntegrity < .999f) damaged++;
            string definition = component.Definition.DebugNameShort;
            if (component.Entity.FirstOrDefault<InventoryComponent>() is not null &&
                (definition.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) ||
                 definition.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
                 definition.Contains("Barrel", StringComparison.OrdinalIgnoreCase))) cargo++;
            if (component is not FunctionalBlockComponent functional ||
                component.Entity.TryGet<ItemConverterComponent>() is null &&
                component.Entity.TryGet<AutoItemConverterComponent>() is null) continue;
            machines++;
            bool operational = complete && component.HealthIntegrity >= .95f && functional.Functional &&
                (functional is not PowerableBlockComponent powered || powered.Enabled);
            if (operational) ready++;
            if (details.Count < 12)
            {
                var label = functional.DisplayName.EvaluateText() ?? definition;
                long owner = (long)(component.Entity.TryGet<OwnershipComponent>()?.Owner ?? default);
                details.Add($"{label} [{definition}; owner {owner}; {(operational ? "operational" : complete ? "disabled or damaged" : "unfinished")}]");
            }
        }
        var pos = entity.Data.GetWorldTransform().Position;

        return new Candidate(GridHelper.GetGridId(entity.Data), name, distance, (long)ShipyardRegistry.Owner(grid),
            named, count, built, damaged, ready, machines, cargo, pos.X, pos.Y, pos.Z, string.Join(", ", details));
    }

    private static string Describe(Candidate candidate) =>
        $"grid {candidate.Id} {candidate.Name} · owner {candidate.Owner} · at {candidate.X:F0},{candidate.Y:F0},{candidate.Z:F0} · {candidate.Built}/{candidate.Blocks} built · {candidate.Damaged} damaged · " +
        $"{candidate.ReadyMachines}/{candidate.Machines} production · {candidate.Cargo} cargo · {candidate.Details}";

    // The survey records vanilla crafting requests before any requirement to source parts from a settlement is enforced.
    private static void TraceBackpackRecipe(BackpackItemConverterComponent __instance, ItemRecipeDefinition __0)
    {
        if (Volatile.Read(ref _survey) is not { } survey || !ReferenceEquals(__instance.Entity.Scene, survey.Scene)) return;
        long now = Stopwatch.GetTimestamp();
        long previous = Interlocked.Read(ref _lastCraftTrace);
        if (previous != 0 && Stopwatch.GetElapsedTime(previous, now).TotalSeconds < 5) return;
        if (Interlocked.CompareExchange(ref _lastCraftTrace, now, previous) != previous) return;
        string outputs = string.Join(", ", __0.Outputs.Select(output => FactoryProduction.ItemLabel(output.Item)));
        Log.Write($"Starter settlement survey · welder backpack requested {__0.DebugNameShort} · output {outputs}");
    }
}
