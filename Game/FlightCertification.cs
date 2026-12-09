using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class FlightCertification
{
    private const double RequiredSeconds = 420;
    private const double InventoryInterval = 5;
    private const double CheckpointSeconds = 60;
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarian AI", "Certification");

    private sealed record Inventory(string Signature, int Batteries, int Oxygen, int Hydrogen, int Cargo,
        int Solar, int Reactors, string[] Engines);
    internal sealed record Flight(double Mass, double? Cargo, double Gravity, double? LiftRatio, double? MaxLiftAcceleration,
        double? Forward, double? Reverse, double? Climb, double? BatteryMWh, double? HydrogenLitres,
        double? OxygenLitres, double? BatteryMWhPerHour, double? HydrogenLitresPerHour, double? OxygenLitresPerHour,
        double Seconds = RequiredSeconds, string? Conditions = null, double? MinimumLiftRatio = null, bool Sustained = false);
    internal sealed record Certificate(string Signature, Flight[] Flights, bool Qualified = false, double RecordedSeconds = 0)
    {
        internal bool Certified => Qualified || Flights.Any(flight => flight.Conditions is null);
        internal double TotalSeconds => RecordedSeconds > 0 ? RecordedSeconds : Flights.Sum(flight => flight.Seconds);
    }
    internal enum Command { StartTest, StartContinuous, Stop, Export }
    private sealed class Trial
    {
        public double Seconds;
        public double? MinimumLiftRatio;
        public ResourceReading LatestResources;
        public double? LatestCargo;
        public readonly Queue<(double Time, Vector3 Velocity)> Acceleration = new();
        public Vector3? Velocity;
        public double LastSample;
        public double? Forward, Reverse, Climb;
        public double MassSum, GravitySum, RatioSum, LiftAccelerationSum;
        public int Samples, LiftSamples, RatioSamples;
        public readonly Reserve Battery = new();
        public readonly Reserve Hydrogen = new();
        public readonly Reserve Oxygen = new();
    }
    private sealed class Reserve
    {
        private double? _previous;
        private double _used, _seconds;
        public double? PerHour => _seconds > 0 && _used > 0 ? _used * 3600 / _seconds : null;

        internal void Observe(double? amount, double seconds)
        {
            if (amount is double current && _previous is double previous && seconds > 0)
            {
                _used += previous - current;
                _seconds += seconds;
            }
            _previous = amount;
        }
    }

    private sealed record Published(string Key, string Text, string? Status);
    private static readonly ConcurrentQueue<(string Key, Command Action)> Commands = new();
    private static Published? _published;
    private static string? _key, _notice, _path;
    private static Entity? _entity;
    private static Inventory? _inventory;
    private static Certificate? _certificate;
    private static Trial? _trial;
    private static bool _continuous;
    private static string? _conditions;
    private static readonly Dictionary<string, Trial> Checkpoints = new();
    private static double _nextInventory;

    internal static string Read(string key) =>
        Volatile.Read(ref _published) is { } view && view.Key == key ? view.Text : "Sit in a cockpit to inspect or certify this vessel.";

    internal static string? Status(string key) =>
        Volatile.Read(ref _published) is { } view && view.Key == key ? view.Status : null;

    internal static void Request(string key, Command action) => Commands.Enqueue((key, action));

    internal static void Tick(string key, Entity? entity, CubeGridComponent? grid, ThrustSample thrust,
        ResourceReading resources, double? cargo, bool secured, double now)
    {
        if (_key != key || !ReferenceEquals(_entity, entity))
        {
            bool interrupted = _key == key && !_continuous && _trial is not null;
            FlushCheckpoints();
            _key = key;
            _entity = entity;
            _notice = interrupted ? "Certification interrupted. The test flight did not certify the vessel." : null;
            _inventory = null;
            _certificate = null;
            ResetRecording();
            int id = entity is null ? -1 : GridHelper.GetGridId(entity.Data);
            _path = id < 0 ? null : Path.Combine(Folder, Hash(key) + "-" + id + ".json");
        }

        if (entity is not null && grid is not null && (_inventory is null || now >= _nextInventory))
        {
            _nextInventory = now + InventoryInterval;
            var inventory = Scan(grid);
            if (_inventory?.Signature != inventory.Signature)
            {
                if (_trial is not null)
                    Warn("Vessel configuration changed. Restart the certification flight.");
                ResetRecording();
                _inventory = inventory;
                _certificate = Load(_path, inventory.Signature);
                _continuous = ReadEnrollment(_path, inventory.Signature);
            }
        }

        while (Commands.TryDequeue(out var command))
        {
            if (command.Key != key) continue;
            if (command.Action == Command.Export)
            {
                Export(grid, resources);
                continue;
            }
            if (command.Action == Command.Stop)
            {
                if (_continuous && !SaveEnrollment(false)) continue;
                if (_trial is not null || _continuous)
                    Warn(_certificate?.Certified == true ? "Recording stopped. Saved results and certification still apply." :
                        "Recording stopped. This vessel is not certified.");
                FlushCheckpoints();
                ResetRecording();
                continue;
            }
            if (_trial is not null || _continuous) continue;
            if (_inventory is null || _path is null)
                Warn("Certification requires a cockpit in a vessel with a saved grid ID.");
            else
            {
                if (command.Action == Command.StartContinuous)
                    _continuous = SaveEnrollment(true);
                else
                    _trial = new Trial();
                if (_continuous || _trial is not null) _notice = null;
            }
        }

        if (_continuous && !secured && thrust.MassKg is > 0 && thrust.Gravity is { } environment)
        {
            string band = Conditions(thrust.MassKg.Value, environment.Length);
            if (_conditions != band || _trial is null)
            {
                if (_trial is { } previousBand) BreakSample(previousBand);
                _conditions = band;
                if (!Checkpoints.TryGetValue(band, out _trial))
                {
                    _trial = new Trial();
                    Checkpoints[band] = _trial;
                }
            }
        }

        if (_trial is { } trial && entity is not null && !secured && thrust.MassKg is > 0 &&
            thrust.Gravity is { } gravity && thrust.Velocity is { } velocity && thrust.Capacity is { } capacity)
        {
            var transform = entity.Data.GetWorldTransform();
            var worldVelocity = WorldTransform.TransformDirection(new Vector3((float)velocity.X, (float)velocity.Y, (float)velocity.Z), transform);
            double elapsed = now - trial.LastSample;
            bool measuring = thrust.ForceN is > 0 || velocity.Length > 1;
            double step = measuring && trial.Velocity is not null && elapsed is > 0 and <= 3 ? elapsed : 0;
            if (step > 0)
            {
                var liftAxis = gravity.Length >= .05 ? gravity.Scale(-1 / gravity.Length) : new ShipVector(0, 1, 0);
                trial.Acceleration.Enqueue((now, worldVelocity));
                while (trial.Acceleration.TryPeek(out var window) && now - window.Time > 5)
                    trial.Acceleration.Dequeue();
                if (trial.Acceleration.TryPeek(out var first) && now - first.Time >= 3)
                {
                    var acceleration = WorldTransform.TransformDirectionInv(
                        (worldVelocity - first.Velocity) / (float)(now - first.Time), transform);
                    trial.Forward = Peak(trial.Forward, -acceleration.Z);
                    trial.Reverse = Peak(trial.Reverse, acceleration.Z);
                    trial.Climb = Peak(trial.Climb, acceleration.X * liftAxis.X + acceleration.Y * liftAxis.Y + acceleration.Z * liftAxis.Z);
                }
                trial.MassSum += thrust.MassKg.Value;
                trial.GravitySum += gravity.Length;
                trial.Samples++;
                var estimate = EngineeringAssessment.Estimate(thrust.MassKg.Value, capacity, gravity, velocity);
                if (estimate.LiftRatio is double ratio)
                {
                    trial.RatioSum += ratio;
                    trial.MinimumLiftRatio = Math.Min(trial.MinimumLiftRatio ?? ratio, ratio);
                    trial.RatioSamples++;
                }
                trial.LiftAccelerationSum += EngineeringAssessment.ForceAlong(capacity, liftAxis) / thrust.MassKg.Value;
                trial.LiftSamples++;
                trial.Seconds += step;
                trial.LatestResources = resources;
                trial.LatestCargo = cargo;
            }
            if (step == 0) trial.Acceleration.Clear();
            trial.Battery.Observe(resources.BatteryStoredMWh, step);
            trial.Hydrogen.Observe(resources.HydrogenCapacityLitres is > 0 ? resources.HydrogenLitres : null, step);
            trial.Oxygen.Observe(resources.OxygenCapacityLitres is > 0 ? resources.OxygenLitres : null, step);
            trial.Velocity = measuring ? worldVelocity : null;
            trial.LastSample = now;
            if (trial.Seconds >= (_continuous ? CheckpointSeconds : RequiredSeconds))
            {
                SaveSample(trial, _continuous ? _conditions : null);
                if (_continuous && _conditions is { } band) Checkpoints.Remove(band);
                _trial = null;
            }
        }
        else if (_trial is { } paused)
            BreakSample(paused);

        string text = grid is null || _inventory is null ? _notice ?? "Sit in a cockpit to inspect or certify this vessel." :
            Describe(grid.DisplayName.EvaluateText() ?? "Vessel", _inventory, resources);
        Volatile.Write(ref _published, new Published(key, text, grid is null ? null : _continuous ? (_certificate?.Certified == true ? "Certified · recording" : "Learning · not certified") :
            _trial is not null ? "Test in progress" :
            _certificate?.Certified == true ? "Certified" : "Not certified"));
    }

    private static string Conditions(double mass, double gravity)
    {
        // Logarithmic mass bands keep roughly the same relative spread for every hull size.
        double lowerMass = Math.Pow(1.2, Math.Floor(Math.Log(mass, 1.2)));
        double gravityBand = Math.Round(gravity * 2) / 2;
        return FormattableString.Invariant($"{lowerMass:0}–{lowerMass * 1.2:0} kg · {gravityBand:0.0} m/s² · limiter {(ShipSafetySystem.SpeedLimitEnabled ? ShipSafetySystem.SpeedModeLabel : "off")} · safety {(ShipSafetySystem.Read().Enabled ? "on" : "off")}");
    }

    private static void ResetRecording()
    {
        _trial = null;
        _continuous = false;
        _conditions = null;
        Checkpoints.Clear();
    }

    private static void BreakSample(Trial trial)
    {
        trial.Velocity = null;
        trial.Acceleration.Clear();
        trial.Battery.Observe(null, 0);
        trial.Hydrogen.Observe(null, 0);
        trial.Oxygen.Observe(null, 0);
    }

    private static bool ReadEnrollment(string? path, string signature)
    {
        if (path is null || !File.Exists(path + ".recording")) return false;
        try
        {
            return File.ReadAllText(path + ".recording") == signature;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn($"Continuous recording setting could not be loaded. {ex.Message}");
            return false;
        }
    }

    private static bool SaveEnrollment(bool enabled)
    {
        if (_path is null || _inventory is null) return false;
        try
        {
            Directory.CreateDirectory(Folder);
            if (enabled) File.WriteAllText(_path + ".recording", _inventory.Signature);
            else File.Delete(_path + ".recording");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn($"Continuous recording setting could not be saved. {ex.Message}");
            return false;
        }
    }

    private static void Export(CubeGridComponent? grid, ResourceReading resources)
    {
        if (_path is null || _inventory is null || _certificate is null || grid is null)
        {
            Warn("Record a flight before exporting a report.");
            return;
        }
        string path = Path.ChangeExtension(_path, ".txt");
        try
        {
            var report = new StringBuilder();
            report.AppendLine("Tarian RP · Vessel certification report");
            report.AppendLine($"Exported {DateTimeOffset.Now:O}");
            report.AppendLine(_certificate.Certified ? "Certified" : "Not certified · recording in progress");
            report.AppendLine(Describe(grid.DisplayName.EvaluateText() ?? "Vessel", _inventory, resources));
            report.AppendLine();
            report.AppendLine("Recorded flight samples (SI units, one JSON record per sample)");
            foreach (var flight in _certificate.Flights)
                report.AppendLine(JsonSerializer.Serialize(flight));
            File.WriteAllText(path + ".tmp", report.ToString());
            File.Move(path + ".tmp", path, overwrite: true);
            _notice = $"Text report saved to {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn($"Certification export failed. {ex.Message}");
        }
    }

    private static Inventory Scan(CubeGridComponent grid)
    {
        int batteries = 0, oxygen = 0, hydrogen = 0, cargo = 0, solar = 0, reactors = 0;
        var layout = new List<string>();
        var thrusters = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is null) continue;
            string kind = block.Definition.DebugNameShort;
            string layoutEntry = $"{kind} {block.AABB.Min} {block.AABB.Max}" + (block.EffectiveBuildProgress >= 1f ? "" : " (unfinished)");
            if (kind.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) ||
                kind.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
                kind.Contains("Barrel", StringComparison.OrdinalIgnoreCase)) cargo++;
            if (kind.Contains("SolarPanel", StringComparison.OrdinalIgnoreCase)) solar++;
            if (kind.Contains("Reactor", StringComparison.OrdinalIgnoreCase)) reactors++;
            var stores = block.Entity.Components.OfType<ResourceContainerComponent>();
            bool battery = false, o2 = false, h2 = false;
            foreach (var store in stores)
            {
                battery |= ResourceTelemetry.Matches(store, StorageExperiment.Battery);
                o2 |= ResourceTelemetry.Matches(store, StorageExperiment.Oxygen);
                h2 |= ResourceTelemetry.Matches(store, StorageExperiment.Hydrogen);
            }
            if (battery) batteries++;
            if (o2) oxygen++;
            if (h2) hydrogen++;
            if (block.Entity.TryGet<ThrusterComponent>() is { } engine)
            {
                var thrust = block.BlockOrientation.TransformDirection(engine.Definition.ThrustDirection);
                var nozzle = Base6Directions.GetOppositeDirection(thrust);
                string entry = $"{engine.Definition.ThrustClass} · faces {nozzle} · thrust {thrust}";
                thrusters[entry] = thrusters.GetValueOrDefault(entry) + 1;
                layoutEntry += " " + entry;
            }
            layout.Add(layoutEntry);
        }
        layout.Sort(StringComparer.Ordinal);
        return new Inventory(Hash(string.Join("\n", layout)), batteries, oxygen, hydrogen, cargo, solar, reactors,
            thrusters.OrderBy(pair => pair.Key).Select(pair => $"{pair.Value} × {pair.Key}").ToArray());
    }

    private static double? Peak(double? best, double measured) =>
        double.IsFinite(measured) && measured >= .05 ? Math.Max(best ?? 0, measured) : best;

    private static void FlushCheckpoints()
    {
        if (!_continuous) return;
        foreach (var (condition, trial) in Checkpoints)
            if (trial.Seconds >= 10) SaveSample(trial, condition);
    }

    private static void SaveSample(Trial trial, string? condition)
    {
        var resources = trial.LatestResources;
        var cargo = trial.LatestCargo;
        if (_path is null || _inventory is null || trial.Samples == 0) return;
        var flight = new Flight(trial.MassSum / trial.Samples, cargo, trial.GravitySum / trial.Samples,
            trial.RatioSamples > 0 ? trial.RatioSum / trial.RatioSamples : null,
            trial.LiftSamples > 0 ? trial.LiftAccelerationSum / trial.LiftSamples : null,
            trial.Forward, trial.Reverse, trial.Climb, resources.BatteryCapacityMWh, resources.HydrogenCapacityLitres,
            resources.OxygenCapacityLitres, trial.Battery.PerHour, trial.Hydrogen.PerHour, trial.Oxygen.PerHour,
            trial.Seconds, condition, trial.MinimumLiftRatio, Sustained: true);
        var flights = (_certificate?.Flights ?? []).Append(flight).TakeLast(24).ToArray();
        double recorded = (_certificate?.TotalSeconds ?? 0) + trial.Seconds;
        bool qualified = condition is null || _certificate?.Certified == true || recorded >= RequiredSeconds;
        var certificate = new Certificate(_inventory.Signature, flights, qualified, recorded);
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(certificate));
            File.Move(_path + ".tmp", _path, overwrite: true);
            _certificate = certificate;
            _notice = _continuous ? "Flight sample saved." : "Certification flight complete. Profile saved.";
            Log.Write($"Certification · {(_continuous ? "checkpoint" : "completed")} · {flight.Mass:N0} kg · {flight.Gravity:F2} m/s² gravity · {(qualified ? "certified" : "collecting data")}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn($"Certification profile could not be saved. {ex.Message}");
        }
    }

    private static Certificate? Load(string? path, string signature)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var record = JsonSerializer.Deserialize<Certificate>(File.ReadAllText(path));
            return record is { Flights.Length: > 0 } && record.Signature == signature ? record : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write($"Certification · profile could not be loaded · {ex.Message}");
            return null;
        }
    }

    private static string Describe(string name, Inventory inventory, ResourceReading resources)
    {
        var lines = new List<string>
        {
            name,
            _continuous ? $"Continuous recording · {TimeSpan.FromSeconds(_certificate?.TotalSeconds ?? 0):h\\:mm\\:ss} saved" :
            _trial is { } trial ? $"Test flight · {TimeSpan.FromSeconds(Math.Max(0, RequiredSeconds - trial.Seconds)):m\\:ss} remaining" :
                _certificate?.Certified == true ? $"Certified · {_certificate.Flights.Length} saved samples" : "Not certified",
            $"Batteries {inventory.Batteries} · O₂ tanks {inventory.Oxygen} · H₂ tanks {inventory.Hydrogen} · Cargo containers {inventory.Cargo}",
            $"Solar panels {inventory.Solar} · Reactors {inventory.Reactors}",
            $"Installed reserves · {Format(resources.BatteryCapacityMWh, "MWh")} battery · {Format(resources.OxygenCapacityLitres, "L")} O₂ · {Format(resources.HydrogenCapacityLitres, "L")} H₂",
            inventory.Engines.Length == 0 ? "Thrusters · none detected" : "Thrusters" + Environment.NewLine + string.Join(Environment.NewLine, inventory.Engines)
        };
        if (_notice is not null) lines.Insert(2, _notice);
        if (_certificate is { } certificate)
        {
            var latest = certificate.Flights[^1];
            var similar = certificate.Flights.Where(run => run.Conditions == latest.Conditions && run.Sustained == latest.Sustained &&
                Math.Abs(run.Mass - latest.Mass) <= latest.Mass * .1 && Math.Abs(run.Gravity - latest.Gravity) <= .25).ToArray();
            lines.Add($"Latest sample · average ship mass {Format(latest.Mass, "kg")} · final cargo {Format(latest.Cargo, "kg")} · gravity {Format(latest.Gravity, "m/s²")}");
            if (latest.Conditions is not null)
                lines.Add($"Recorded conditions · {latest.Conditions} · {similar.Length} comparable checkpoints");
            foreach (var band in certificate.Flights.Where(run => run.Conditions is not null).GroupBy(run => run.Conditions))
                lines.Add($"{band.Key} · {band.Sum(run => run.Seconds):N0} s · lowest lift TWR {Format(band.Min(run => run.MinimumLiftRatio), "×")}");
            lines.Add($"Lowest lift TWR in sample {Format(latest.MinimumLiftRatio, "×")}");
            lines.Add($"Mean lift TWR {Format(Average(run => run.LiftRatio), "×")} · available lift acceleration {Format(Average(run => run.MaxLiftAcceleration), "m/s²")}");
            string accelerationLabel = latest.Sustained ? "Sustained acceleration" : "Observed acceleration";
            lines.Add($"{accelerationLabel} · forward {Format(Average(run => run.Forward), "m/s²")} · reverse {Format(Average(run => run.Reverse), "m/s²")} · climb {Format(Average(run => run.Climb), "m/s²")}");
            lines.Add($"Endurance at observed draw · battery {Endurance(resources.BatteryStoredMWh, run => run.BatteryMWhPerHour)} · H₂ {Endurance(resources.HydrogenLitres, run => run.HydrogenLitresPerHour)} · O₂ {Endurance(resources.OxygenLitres, run => run.OxygenLitresPerHour)}");

            double? Average(Func<Flight, double?> select) => similar.Select(select).Average();
            string Endurance(double? reserve, Func<Flight, double?> select) =>
                Average(select) is > 0 and var rate && reserve is >= 0 ? Format(reserve / rate, "h") : "unmeasured";
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string Format(double? value, string unit) => value is double number && double.IsFinite(number)
        ? $"{number:N2} {unit}" : "—";

    private static void Warn(string notice)
    {
        _notice = notice;
        Log.Write($"Certification · {notice}");
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
