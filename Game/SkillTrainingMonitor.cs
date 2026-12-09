using System.Collections.Concurrent;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class SkillTrainingMonitor
{
    private sealed record Snapshot(string Key, TrainingState? State, IReadOnlyList<GroundFinding> Findings,
        Session? TrainingWorld = null, TrainingEntry? Completed = null);
    private static Snapshot? _saved;
    private static Snapshot? _pending;
    private static readonly ConcurrentQueue<(string Key, string Action)> Requests = new();
    private static string? _key;
    private static Session? _session;
    private static double _last;
    private static double _elapsed;
    private static Feature _feature = null!;
    private static System.Runtime.CompilerServices.ConditionalWeakTable<ThrusterComponent, object> _boosted = new();
    private static readonly object Boosted = new();

    public static void Declare() => _feature = Feature.Define("TARIAN Skill Training", _ => { });
    public static void Act(string key, string action) => Requests.Enqueue((key, action));

    public static void SetSaved(string key, TrainingState? state, IReadOnlyList<GroundFinding> findings)
    {
        Volatile.Write(ref _saved, new Snapshot(key, state, findings));
        var pending = Volatile.Read(ref _pending);
        if (pending?.Key == key && state is not null && state.Revision >= pending.State!.Revision &&
            ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, pending), pending) &&
            pending.TrainingWorld is { } world && pending.Completed is { } completed &&
            SkillTree.Level(state, completed.Skill) >= completed.Level && SkillTree.Find(completed.Skill) is { } skill)
            CompletionNotifications.Add(world, key, "Research completed", $"{skill.Name} · Rank {completed.Level}");
    }

    public static TrainingState? Pending(string? key)
    {
        var pending = Volatile.Read(ref _pending);
        return pending?.Key == key ? pending?.State : null;
    }

    public static int Level(string key, string id, int legacy = 0)
    {
        var saved = Volatile.Read(ref _saved);
        return saved?.Key == key && saved.State is { } state ? SkillTree.Level(state, id) : legacy;
    }

    public static TrainingState? Read(string key)
    {
        var saved = Volatile.Read(ref _saved);
        return Pending(key) ?? (saved?.Key == key ? saved.State : null);
    }

    public static void Tick(Session server, string key) => _feature.Run(() => Sample(server, key));

    private static long _nextBackgroundRead;

    private static void Sample(Session server, string key)
    {
        if (_session != server || _key != key)
        {
            _session = server;
            _key = key;
            _elapsed = _last = 0;
            _boosted = new();
        }
        var snapshot = Volatile.Read(ref _saved);
        if (snapshot?.Key != key)
            return;
        double now = server.Get<IGameTime>().FrameTime.TotalSeconds;
        double delta = now - _last;
        _last = now;
        var saved = snapshot.State;
        var state = SkillTree.RemoveRetiredColonyTraining(saved ?? Migrate(snapshot.Findings));
        ApplyThrust(server, key, SkillTree.Level(state, "thrust"));
        if (Pending(key) is not null)
            return;
        if (state.StartingTrait is null && Environment.TickCount64 >= _nextBackgroundRead)
        {
            _nextBackgroundRead = Environment.TickCount64 + 2000;
            var dossier = TurnaroundProfile.Read().Identity;
            if (!string.IsNullOrWhiteSpace(dossier?.Character))
                state = SkillTree.ApplyBackground(state, dossier.Background);
        }
        if (saved is not null && !state.Paused && delta is > 0 and <= 4 && state.Queue.FirstOrDefault() is { } active &&
            SkillTree.Find(active.Skill) is { } definition && SkillTree.CanTrain(state, definition))
            _elapsed += delta;
        TrainingEntry? completed = null;
        if (_elapsed >= 10 || _elapsed > 0 && !Requests.IsEmpty)
        {
            var entry = state.Queue.FirstOrDefault();
            int previousLevel = entry is null ? 0 : SkillTree.Level(state, entry.Skill);
            state = SkillTree.Advance(state, _elapsed);
            if (entry is not null && SkillTree.Level(state, entry.Skill) > previousLevel)
                completed = entry;
            _elapsed = 0;
        }
        while (Requests.TryDequeue(out var request))
        {
            if (request.Key != key)
                continue;
            if (request.Action == "pause")
                state = state with { Paused = !state.Paused };
            else if (request.Action == "clear")
                state = state with { Queue = [] };
            else if (request.Action.Split(':') is [string edit, string index] && int.TryParse(index, out int position)
                && edit is "up" or "down" or "remove")
                state = SkillTree.EditQueue(state, position, edit == "up" ? -1 : edit == "down" ? 1 : 0);
            else if (SkillTree.Plans.TryGetValue(request.Action, out var plan))
                state = SkillTree.QueuePlan(state, plan);
            else
                state = SkillTree.Enqueue(state, request.Action);
        }
        if (saved is null || state != saved)
        {
            Publish();
        }

        void Publish() => Volatile.Write(ref _pending, new Snapshot(key,
            state with { Revision = (saved?.Revision ?? 0) + 1 }, snapshot.Findings, server, completed));
    }

    private static TrainingState Migrate(IReadOnlyList<GroundFinding> findings)
    {
        var state = TrainingState.Empty();
        var hydrogen = HydrogenEfficiencyResearch.Read(findings);
        state.Levels["hydrogen"] = hydrogen.Level;
        if (hydrogen.Level is > 0 and < 5 && hydrogen.Seconds > 0)
            state.Progress[$"hydrogen:{hydrogen.Level + 1}"] = hydrogen.Seconds;
        foreach (var branch in StorageTrialMonitor.Branches)
        {
            string id = branch.Available switch
            {
                StorageExperiment.Battery => "battery",
                StorageExperiment.Hydrogen => "hydrogen-tank",
                _ => "oxygen-tank"
            };
            var legacy = branch.ReadProgress(findings);
            state.Levels[id] = legacy.Level;
            if (legacy.Level < 5 && legacy.Seconds > 0)
                state.Progress[$"{id}:{legacy.Level + 1}"] = legacy.Seconds;
        }
        foreach (string tool in new[] { "Drill", "Welder", "Grinder" })
        {
            double seconds = findings.Where(finding => finding.Task.StartsWith($"Hand tools · {tool} / ", StringComparison.Ordinal))
                .Sum(finding => finding.Seconds);
            var skill = SkillTree.Find("hand-" + tool.ToLowerInvariant())!;
            int level = 0;
            while (level < 5 && seconds >= SkillTree.Seconds(skill, level + 1))
                seconds -= SkillTree.Seconds(skill, ++level);
            state.Levels[skill.Id] = level;
            if (level < 5 && seconds > 0)
                state.Progress[$"{skill.Id}:{level + 1}"] = seconds;
        }
        return state;
    }

    private static void ApplyThrust(Session server, string key, int level)
    {
        if (level == 0)
            return;
        var eligibility = RewardEligibility.Capture(server, key);
        foreach (var entity in server.GetEntitiesOfType<ThrusterComponent>())
        {
            if (entity.TryGet<ThrusterComponent>() is not { } engine ||
                !entity.Data.TryGet<ThrustData>(out var data) || data.MaxThrustPower <= 0)
                continue;
            bool eligible = eligibility.Includes(entity);
            if (!eligible && !_boosted.Remove(engine))
                continue;
            float stock = engine.Definition.ThrustPower;
            float target = eligible ? stock * (1 + 0.05f * level) : stock;
            if (data.MaxThrustPower != target)
                entity.Data.GetWritePtr<ThrustData>().MaxThrustPower = target;
            if (eligible)
                _boosted.GetValue(engine, _ => Boosted);
        }
    }
}
