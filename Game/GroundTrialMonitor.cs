using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class GroundTrialMonitor
{
    private sealed record Display(string Key, IReadOnlyList<DashboardRow> Rows);
    private sealed record Persisted(string Key, IReadOnlyList<GroundFinding> Findings);
    private static readonly ConcurrentDictionary<(string World, string Task), GroundFinding> Pending = new();
    private static Persisted? _persisted;
    private static Display? _display;
    private static Session? _session;
    private static string? _world;
    private static double _nextScan;
    private static GroundResearch _trials = new();
    private static GroundResearch _efficiencyTrial = new();
    private static int _sampledEfficiencyLevel;
    private static GroundFinding? _lastFailedCheck;
    private static readonly Dictionary<string, GroundFinding> Completed = new(StringComparer.Ordinal);
    private static Feature _feature = null!;
    private sealed record Reward(Session Session, string World, int Hydrogen, int Atmospheric, int Ion, RewardEligibility Eligibility);
    private static Reward? _reward;
    private sealed record LabReset(string Key, bool Saved);
    private static LabReset? _labReset;
    private static bool _freshBaseline;
    private static string? _lastLabStatus;
    private static readonly Dictionary<string, int> RecentStations = new(StringComparer.OrdinalIgnoreCase);

    public static void RequestLabReset(string key)
    {
        if (Volatile.Read(ref _labReset)?.Key != key)
            Volatile.Write(ref _labReset, new LabReset(key, false));
    }

    public static bool NeedsLabReset(string? key) =>
        Volatile.Read(ref _labReset) is { Saved: false } reset && reset.Key == key;

    public static void LabResetSaved(string key)
    {
        if (Volatile.Read(ref _labReset) is { Saved: false } reset && reset.Key == key)
            Interlocked.CompareExchange(ref _labReset, reset with { Saved = true }, reset);
    }

    public static void Declare() => _feature = Feature.Define("TARIAN Ground Research", feature =>
        feature.Postfix(typeof(ThrusterComponent), nameof(ThrusterComponent.RecomputeConsumedResource),
            typeof(GroundTrialMonitor), nameof(ApplyThrusterEfficiency), args: []));

    private static void ApplyThrusterEfficiency(ThrusterComponent __instance, ref FixedPoint __result)
    {
        var reward = Volatile.Read(ref _reward);
        if (_feature.On && reward is not null &&
            Volatile.Read(ref _persisted)?.Key == reward.World &&
            EngineeringTelemetry.IsCurrentServer(reward.Session) &&
            ReferenceEquals(__instance.Entity.Scene, reward.Session.Scene) &&
            reward.Eligibility.Includes(__instance.Entity))
        {
            int bonus = __instance.Definition.ThrustClass.ToString() switch
            {
                "Hydrogen" when Volatile.Read(ref _labReset)?.Key != reward.World => reward.Hydrogen,
                "Atmospheric" => reward.Atmospheric,
                "Ion" => reward.Ion,
                _ => 0
            };
            if (bonus > 0)
                __result = (FixedPoint)((double)__result * (1 - bonus / 100.0));
        }
    }

    public static void SetFindings(string key, IReadOnlyList<GroundFinding> findings)
    {
        var previous = Volatile.Read(ref _persisted);
        if (previous?.Key != key || !ReferenceEquals(previous.Findings, findings))
        {
            Volatile.Write(ref _persisted, new Persisted(key, findings));
            foreach (var finding in findings)
                Pending.TryRemove((key, finding.Task), out _);
        }
    }

    public static void RefreshSkillRewards(Session server, string key)
    {
        int hydrogen = SkillTree.EfficiencyPercent(SkillTrainingMonitor.Level(key, "hydrogen"));
        int atmosphere = SkillTree.EfficiencyPercent(SkillTrainingMonitor.Level(key, "atmospheric"));
        int ion = SkillTree.EfficiencyPercent(SkillTrainingMonitor.Level(key, "ion"));
        Volatile.Write(ref _reward, hydrogen + atmosphere + ion == 0 ? null :
            new Reward(server, key, hydrogen, atmosphere, ion, RewardEligibility.Capture(server, key)));
    }

    public static IReadOnlyList<GroundFinding> ReadPending(string? key)
    {
        bool resetting = Volatile.Read(ref _labReset)?.Key == key;
        return key is null || Pending.IsEmpty ? [] : Pending.Where(entry => entry.Key.World == key &&
            (!resetting || !GroundResearch.IsPropulsionTrial(entry.Key.Task)))
            .Select(entry => entry.Value).ToArray();
    }

    public static IReadOnlyList<DashboardRow> Read(string? key)
    {
        if (!_feature.On)
            return [new("Ground research unavailable")];
        var view = Volatile.Read(ref _display);
        return view?.Key == key && view is not null ? view.Rows : [new("Waiting for research readings")];
    }

    public static void Tick(Session server, string key, double now) => _feature.Run(() => Sample(server, key, now));

    private static void Sample(Session server, string key, double now)
    {
        if (!ReferenceEquals(_session, server) || _world != key)
        {
            _session = server;
            _world = key;
            _nextScan = 0;
            _trials = new GroundResearch();
            _efficiencyTrial = new GroundResearch();
            _sampledEfficiencyLevel = 0;
            _lastFailedCheck = null;
            _freshBaseline = false;
            _lastLabStatus = null;
            RecentStations.Clear();
            Completed.Clear();
            Volatile.Write(ref _reward, null);
            Volatile.Write(ref _display, null);
        }
        if (now < _nextScan)
            return;
        _nextScan = now + 1;
        var persisted = Volatile.Read(ref _persisted);
        if (persisted?.Key != key)
            return;
        ColonyOrderMonitor.Tick(server, key);
        SkillTrainingMonitor.Tick(server, key);
        var found = FindStations(server, ResearchMonitor.Registered(key)
            .Where(asset => asset.Role != ResearchRole.SupplyDepot &&
                (asset.Role != ResearchRole.ColonyOutpost || ColonyOrderMonitor.IsCommissioned(key, asset.GridKey)))
            .ToArray(), out bool partial);
        var rows = new List<DashboardRow>();
        var saved = persisted.Findings;
        var reset = Volatile.Read(ref _labReset);
        bool resetting = reset?.Key == key;
        if (resetting && reset is { Saved: true })
        {
            saved = Volatile.Read(ref _persisted)!.Findings;
            _trials.Pause(GroundResearch.Lab);
            _efficiencyTrial.Pause(GroundResearch.Lab);
            _sampledEfficiencyLevel = 0;
            _lastFailedCheck = null;
            _freshBaseline = true;
            _lastLabStatus = null;
            foreach (string task in new[] { GroundResearch.Lab, GroundResearch.LabVerification, GroundResearch.LabHalfThrottle })
            {
                Completed.Remove(task);
                Pending.TryRemove((key, task), out _);
            }
            foreach (var pending in Pending.Keys)
                if (pending.World == key && GroundResearch.IsPropulsionTrial(pending.Task))
                    Pending.TryRemove(pending, out _);
            Volatile.Write(ref _reward, null);
            Interlocked.CompareExchange(ref _labReset, null, reset);
            resetting = false;
        }
        var baseline = saved.FirstOrDefault(f => f.Task == GroundResearch.Lab);
        StorageTrialMonitor.Tick(server, key, found, partial, saved);
        HandToolResearch.Tick(server, key);
        var efficiency = HydrogenEfficiencyResearch.Read(saved);
        int trainedHydrogen = SkillTrainingMonitor.Level(key, "hydrogen", efficiency.Level);
        int hydrogenBonus = SkillTree.EfficiencyPercent(trainedHydrogen);
        int atmosphereBonus = SkillTree.EfficiencyPercent(SkillTrainingMonitor.Level(key, "atmospheric"));
        int ionBonus = SkillTree.EfficiencyPercent(SkillTrainingMonitor.Level(key, "ion"));
        Volatile.Write(ref _reward, hydrogenBonus + atmosphereBonus + ionBonus == 0 ? null :
            new Reward(server, key, hydrogenBonus, atmosphereBonus, ionBonus, RewardEligibility.Capture(server, key)));
        if (!resetting)
            rows.Add(new("Hydrogen efficiency", $"Level {trainedHydrogen}/{SkillTree.MaxLevel} · {hydrogenBonus}% savings", Heading: true));
        if (!resetting && baseline is not null && trainedHydrogen > 1)
            SampleEfficiencyVerification(server, key, found, partial, saved, baseline, trainedHydrogen, hydrogenBonus, rows);
        bool baselinesReady = saved.Any(f => f.Task == GroundResearch.Temperate);
        var tasks = new List<string> { GroundResearch.Lab };
        if (baseline is not null)
            tasks.Add(GroundResearch.LabVerification);
        if (saved.Any(f => f.Task == GroundResearch.LabVerification))
            tasks.Add(GroundResearch.LabHalfThrottle);
        tasks.Add(GroundResearch.Temperate);
        tasks.Add(GroundResearch.Mountain);
        foreach (string task in tasks)
        {
            bool verification = task == GroundResearch.LabVerification;
            bool halfThrottle = task == GroundResearch.LabHalfThrottle;
            string name = verification || halfThrottle ? GroundResearch.Lab : task;
            string label = verification ? "Reward verification" : halfThrottle ? "Half-throttle trial" : task;
            if (resetting && name == GroundResearch.Lab)
            {
                if (!verification && !halfThrottle)
                    rows.Add(new(name, "Resetting"));
                continue;
            }
            if (saved.FirstOrDefault(f => f.Task == task) is { } complete)
            {
                if (verification && baseline is not null)
                {
                    if (efficiency.Level == 1)
                        AddComparison(rows, baseline, complete, 1, GroundResearch.HydrogenSavingsPercent);
                }
                else if (halfThrottle)
                {
                    rows.Add(new(task, "Complete", Heading: true, Positive: true));
                    if (complete.HydrogenLitres is double litres && complete.Seconds > 0)
                        rows.Add(new("Fuel use at 50% override", $"{litres / complete.Seconds:0.00} L/s"));
                    if (complete.EstimatedFullTankSeconds is double duration)
                        rows.Add(new("Estimated tank endurance", $"{duration / 60:0.0} min"));
                }
                else
                {
                    rows.Add(new(task, "Complete", Positive: true));
                    if (task == GroundResearch.Lab)
                    {
                        AddBaseline(rows, complete);
                    }
                    if (complete.AirDensity is double density && complete.GravityG is double gravity)
                        rows.Add(new("Atmosphere / gravity", $"{density:0.000} kg/m³ / {gravity:0.00} g"));
                }
                continue;
            }
            if (Completed.TryGetValue(task, out var pending))
            {
                rows.Add(new(label, "Saving", Heading: true));
                if (task == GroundResearch.Lab)
                    AddBaseline(rows, pending);
                if (verification && baseline is not null)
                    AddComparison(rows, baseline, pending, 1, GroundResearch.HydrogenSavingsPercent);
                continue;
            }
            if (partial || !found.TryGetValue(name, out var grid) || grid is null)
            {
                if (!partial)
                    _trials.Pause(name);
                rows.Add(new(label, partial ? "Waiting for grid scan" : found.ContainsKey(name) ? "Multiple eligible grids" : "Not loaded"));
                continue;
            }
            if (name == GroundResearch.Mountain && !baselinesReady)
            {
                rows.Add(new(name, "Temperate required"));
                continue;
            }

            var result = Observe(name, server, grid, verification || halfThrottle ? baseline : null, halfThrottle);
            if (name == GroundResearch.Lab && result.Status.StartsWith("Burn", StringComparison.Ordinal) &&
                _trials.BurnSecondsRemaining is double seconds)
            {
                rows.Add(new(label, $"{Math.Ceiling(seconds):0} s left",
                    1 - seconds / GroundResearch.BurnDurationSeconds, Heading: true));
                rows.Add(new("Hydrogen used so far", $"{_trials.BurnHydrogenUsed:0.0} L"));
                if (_lastLabStatus != "Running")
                    Log.Write($"{label}: burn running.");
                _lastLabStatus = "Running";
            }
            else
            {
                rows.Add(new(label, result.Finding is null ? null : "Saving", Heading: true));
                if (result.Finding is null)
                    rows.Add(new(result.Status));
                else if (task == GroundResearch.Lab)
                    AddBaseline(rows, result.Finding);
                else if (verification && baseline is not null)
                    AddComparison(rows, baseline, result.Finding, 1, GroundResearch.HydrogenSavingsPercent);
                if (name == GroundResearch.Lab && result.Status != _lastLabStatus)
                {
                    Log.Write($"{label}: {result.Status}.");
                    _lastLabStatus = result.Status;
                }
            }
            if (result.Finding is { } finding)
            {
                finding = finding with { Task = task };
                Completed.Add(task, finding);
                Pending.TryAdd((key, finding.Task), finding);
                Log.Write($"Ground research measurement complete: {task}. Awaiting journal write.");
            }
        }
        bool qualified = GroundResearch.Qualified(saved);
        rows.Add(new("Atmospheric flight", qualified ? "Qualified" : "Ground trials required", Positive: qualified));
        rows.Add(new("Spaceflight", "Flight trial required"));
        Volatile.Write(ref _display, new Display(key, rows));
    }

    private static void SampleEfficiencyVerification(Session server, string key, Dictionary<string, CubeGridComponent?> stations,
        bool partial, IReadOnlyList<GroundFinding> saved, GroundFinding baseline, int level, int bonus,
        List<DashboardRow> rows)
    {
        if (_sampledEfficiencyLevel != level)
        {
            _sampledEfficiencyLevel = level;
            _lastFailedCheck = null;
            _efficiencyTrial.Pause(GroundResearch.Lab);
        }
        string verification = HydrogenEfficiencyResearch.Verification(level);
        var measured = saved.FirstOrDefault(finding => finding.Task == verification);
        if ((measured ?? _lastFailedCheck) is { } comparison)
            AddComparison(rows, baseline, comparison, level, bonus);
        if (measured is not null)
            return;

        bool saving = Pending.ContainsKey((key, verification));
        string? status = null;
        if (!saving && !partial && stations.GetValueOrDefault(GroundResearch.Lab) is { } grid)
        {
            var entity = grid.Entity;
            int id = GridHelper.GetGridId(entity.Data);
            if (id >= 0 && ResearchBiome.At(server, entity, nearSurface: true) is not null)
            {
                double time = server.Get<IGameTime>().FrameTime.TotalSeconds;
                var result = ObserveLab(grid, id, time, baseline, false, _efficiencyTrial);
                if (result.Finding is { } check)
                {
                    double? measuredSavings = HydrogenEfficiencyResearch.FuelSavings(baseline, check);
                    Log.Write($"Hydrogen Efficiency {level} check: {measuredSavings:P1} measured, {bonus}% expected.");
                    if (check.Seconds >= GroundResearch.BurnDurationSeconds &&
                        HydrogenEfficiencyResearch.Verifies(measuredSavings, bonus))
                    {
                        saving = true;
                        Pending.TryAdd((key, verification), check with { Task = verification });
                    }
                    else if (check.Seconds >= GroundResearch.BurnDurationSeconds)
                        _lastFailedCheck = check;
                    else
                        status = "Tank depleted · refill for a full two-minute verification";
                }
                else if (_efficiencyTrial.BurnSecondsRemaining is double remaining)
                    status = $"{Math.Ceiling(remaining):0} s left";
                else
                    status = result.Status;
            }
        }
        rows.Add(new($"Optional Level {level} verification", $"Target {bonus}%", Heading: true));
        rows.Add(new(saving ? "Saving verification" : status ?? "Load the baseline lab to measure the reward"));
    }

    private static Dictionary<string, CubeGridComponent?> FindStations(Session server,
        IReadOnlyList<ResearchAsset> registered, out bool partial)
    {
        var stations = new Dictionary<string, CubeGridComponent?>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<CubeGridComponent>();
        var registeredIds = registered.Select(asset => asset.GridKey).ToHashSet();
        partial = false;
        long started = Stopwatch.GetTimestamp();
        int count = 0;
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (++count > 4096 || (count % 32 == 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds > 4))
            {
                partial = true;
                break;
            }
            var grid = entity.TryGet<CubeGridComponent>();
            if (grid is not null && registeredIds.Contains(GridHelper.GetGridId(entity.Data)))
                candidates.Add(grid);
            string? name = grid?.DisplayName.EvaluateText()?.Trim();
            if (name is not null && (GroundResearch.Names.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                StorageTrialMonitor.StationNames.Contains(name)) &&
                !stations.TryAdd(name, grid))
                stations[name] = null;
        }
        if (partial)
            return stations;
        var inferred = new Dictionary<string, CubeGridComponent?>(StringComparer.OrdinalIgnoreCase);
        var preferred = new Dictionary<string, CubeGridComponent>(StringComparer.OrdinalIgnoreCase);
        foreach (var grid in candidates)
        {
            var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
            if (blocks.Length > 4096)
                continue;
            foreach (var branch in StorageTrialMonitor.Branches)
                if (!stations.ContainsKey(branch.Station) &&
                    StorageTrialMonitor.FindStore(grid, branch.Available!.Value) is not null)
                    AddCandidate(branch.Station, grid);
            if (grid.Entity.Components.OfType<GridPhysicsComponent>().FirstOrDefault()?.GridMotionType == BodyArgs.Motion.Static)
            {
                string? survey = ResearchBiome.At(server, grid.Entity, nearSurface: true) switch
                {
                    "temperate" => GroundResearch.Temperate,
                    "mountain" => GroundResearch.Mountain,
                    _ => null
                };
                if (survey is not null)
                    AddCandidate(survey, grid);
            }
            if (!stations.ContainsKey(GroundResearch.Lab) &&
                ResourceTelemetry.Capture(grid) is { Partial: false, HydrogenTankCount: 1 })
            {
                int countThrusters = 0;
                bool hydrogen = false;
                foreach (var block in blocks)
                {
                    if (block is null)
                        continue;
                    foreach (var component in block.Entity.Components)
                        if (component is ThrusterComponent engine)
                        {
                            countThrusters++;
                            hydrogen |= engine.Definition.ThrustClass.ToString() == "Hydrogen";
                        }
                }
                if (countThrusters == 1 && hydrogen)
                    AddCandidate(GroundResearch.Lab, grid);
            }
        }
        foreach (var pair in inferred)
        {
            var chosen = preferred.GetValueOrDefault(pair.Key) ?? pair.Value;
            stations.TryAdd(pair.Key, chosen);
            if (chosen is not null)
                RecentStations[pair.Key] = GridHelper.GetGridId(chosen.Entity.Data);
        }
        return stations;

        void AddCandidate(string task, CubeGridComponent grid)
        {
            if (RecentStations.TryGetValue(task, out int id) && id == GridHelper.GetGridId(grid.Entity.Data))
                preferred[task] = grid;
            if (!stations.ContainsKey(task) && !inferred.TryAdd(task, grid))
                inferred[task] = null;
        }
    }

    private static (string Status, GroundFinding? Finding) Observe(string name, Session server, CubeGridComponent grid,
        GroundFinding? baseline, bool halfThrottle)
    {
        var entity = grid.Entity;
        int id = GridHelper.GetGridId(entity.Data);
        if (id < 0)
            return ("Grid identity unavailable", null);
        double time = server.Get<IGameTime>().FrameTime.TotalSeconds;
        string? biome = ResearchBiome.At(server, entity, nearSurface: true);
        if (biome is null)
        {
            _trials.Pause(name);
            return ("A verified site near Verdure's surface is required", null);
        }
        if (name == GroundResearch.Lab)
            return ObserveLab(grid, id, time, baseline, halfThrottle, _trials);

        if (entity.Components.OfType<GridPhysicsComponent>().FirstOrDefault()?.GridMotionType != BodyArgs.Motion.Static ||
            biome != (name == GroundResearch.Temperate ? "temperate" : "mountain") ||
            !entity.Data.TryGet<AirData>(out var air) || !entity.Data.TryGet<GravityEffectData>(out var gravity))
        {
            _trials.Pause(name);
            return ($"Static grid in the required biome with live air and gravity readings · detected {biome}", null);
        }
        return _trials.ObserveAtmosphere(name, id, time, air.Density, gravity.GravitySum.Length() / 9.80665);
    }

    private static (string Status, GroundFinding? Finding) ObserveLab(CubeGridComponent grid, int id, double time,
        GroundFinding? baseline, bool halfThrottle, GroundResearch trial)
    {
        var resources = ResourceTelemetry.Capture(grid);
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        if (resources.Partial)
            return ("Waiting for a complete resource scan", null);
        if (resources.HydrogenTankCount != 1)
        {
            trial.Pause(GroundResearch.Lab);
            return ($"Exactly one hydrogen tank required · found {resources.HydrogenTankCount}", null);
        }
        ThrusterComponent? engine = null;
        foreach (var block in blocks)
        {
            if (block is null)
                continue;
            foreach (var component in block.Entity.Components)
            {
                if (component is not ThrusterComponent thruster)
                    continue;
                if (engine is not null)
                {
                    trial.Pause(GroundResearch.Lab);
                    return ("Use exactly one test thruster", null);
                }
                engine = thruster;
            }
        }
        if (engine is null || !string.Equals(engine.Definition.ThrustClass.ToString(), "Hydrogen", StringComparison.Ordinal))
        {
            trial.Pause(GroundResearch.Lab);
            return ("One hydrogen thruster is required", null);
        }
        bool thrusting = engine.Entity.Data.Has<IsThrusting>();
        float thrustOverride = engine.ThrustOverride;
        bool atTarget = thrusting && (halfThrottle ? thrustOverride is >= 0.49f and <= 0.51f : thrustOverride >= 0.999f);
        double force = engine.Entity.Data.TryGet<ThrustData>(out var thrust) ? thrust.MaxThrustPower : 0;
        if (baseline is not null &&
            (baseline.HydrogenCapacityLitres is { } capacity && Math.Abs(capacity - (resources.HydrogenCapacityLitres ?? 0)) > 0.01 ||
             atTarget && force > 0 && baseline.ThrustNewtons is { } rated && Math.Abs(rated - force) > rated * 0.01))
        {
            trial.Pause(GroundResearch.Lab);
            return ("Use the baseline tank and thruster", null);
        }
        return trial.ObserveBurn(id, time, resources.HydrogenCapacityLitres ?? 0,
            resources.HydrogenLitres ?? 0, atTarget, force, requireArmed: baseline is not null || _freshBaseline,
            halfThrottle: halfThrottle, idle: !thrusting);
    }

    private static void AddBaseline(List<DashboardRow> rows, GroundFinding finding)
    {
        if (finding.HydrogenLitres is double used)
            rows.Add(new("Baseline fuel used", $"{used:N1} L / {finding.Seconds:0.0} s"));
        if (finding.EstimatedFullTankSeconds is double duration)
            rows.Add(new("Baseline tank endurance", $"{duration / 60:0.0} min"));
    }

    private static void AddComparison(List<DashboardRow> rows, GroundFinding baseline, GroundFinding repeat, int level, int target)
    {
        var comparableBaseline = baseline with
        {
            HydrogenCapacityLitres = baseline.HydrogenCapacityLitres ?? repeat.HydrogenCapacityLitres
        };
        if (comparableBaseline.EstimatedFullTankSeconds is not { } before ||
            repeat.EstimatedFullTankSeconds is not { } after)
        {
            rows.Add(new("Reward check complete", "No endurance estimate"));
            return;
        }
        double? fuelSavings = HydrogenEfficiencyResearch.FuelSavings(baseline, repeat);
        double enduranceGain = after / before - 1;
        bool verified = HydrogenEfficiencyResearch.Verifies(fuelSavings, target);
        rows.Add(new(verified ? $"Level {level} reward verified" : $"Level {level} reward differs from target", Heading: true, Positive: verified));
        rows.Add(new("Estimated tank endurance", Heading: true));
        double maximum = Math.Max(before, after);
        rows.Add(new("Baseline", $"{before / 60:0.0} min", before / maximum));
        rows.Add(new("Rewarded", $"{after / 60:0.0} min", after / maximum, Positive: verified));
        rows.Add(new("Measured fuel savings", $"{fuelSavings:P1} / {target}% target", Positive: verified));
        rows.Add(new("Endurance change", $"{enduranceGain:+0.0%;-0.0%;0.0%}", Positive: verified));
    }
}
