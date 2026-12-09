using SE2TARIAN;

namespace Tarian.Companion;

internal sealed record TurnaroundStatus(string Heading, string Timing, string[] Tasks, string? Blocker);

internal static class TurnaroundBoard
{
    internal static TurnaroundStatus Read(DepartureView? report, TurnaroundProfile profile)
    {
        var mission = Mission(report, profile).ToList();
        if (report?.Classification is { } ship)
        {
            mission.Insert(0, $"Detected class · {ship.WeightBand} {ship.Role} · {ship.DryTonnes:N2} t dry");
            mission.Insert(1, $"Equipment · {ship.Drills} drills · {ship.Welders} welders · {ship.Grinders} grinders · {ship.Weapons} weapons");
        }
        if (report?.Turnaround is not { } dock)
            return new(report?.Ship ?? "No ship selected", report?.Flight is not null ? "Flight tracking" : "Waiting for cockpit telemetry",
                [.. mission, "Berth · Lock a connector to start turnaround."], null);

        var tasks = new List<string>(mission);
        var holds = new List<string>();
        string timing = dock.Phase == "Cleared" ? "Turnaround cleared" : dock.Phase == "Ended" ? $"Turnaround complete · {Duration(dock.ElapsedSeconds)}"
            : $"At berth {Duration(dock.ElapsedSeconds)}";
        if (dock.Stage is { } stage)
        {
            timing = stage.Name == "EXTENDED DOCKING"
                ? $"EXTENDED DOCKING · Start final checks to depart · {timing}"
                : $"{stage.Name} · {Duration(stage.Seconds)} · {timing}";
            if (dock.ExtendedDockingScheduled && stage.Name != "EXTENDED DOCKING")
                timing += $"\nNext after service: Extended Docking · {dock.Preset ?? "Ship profile"}";
            holds.Add(stage.Hold ?? (stage.Name == "STARTUP CHECK" ? "Startup checks in progress" : "Turnaround in progress"));
        }
        string cargo = "No timed load started";
        if (dock.Loading is { Lines.Length: > 0 } load)
        {
            int finished = load.Lines.Count(line => line.Loaded >= line.Wanted);
            double? remaining = load.RemainingKg;
            cargo = $"{finished} / {load.Lines.Length} lines complete";
            if (remaining is > 0) cargo += $" · {remaining:N0} kg remaining";
            if (finished < load.Lines.Length)
            {
                cargo += $" · {load.State}";
                string action = load.Unload ? "unloading" : "loading";
                holds.Add(load.Active ? $"Cargo {action} in progress" : $"Cargo {action} unfinished");
                if (remaining is > 0 && load.RateKgPerSecond is > 0)
                    timing += $" · Cargo ETA {Duration(remaining.Value / load.RateKgPerSecond.Value)}";
            }
        }
        if (dock.Loading is { Unload: true, Lines.Length: 0 } empty) cargo = empty.State;
        tasks.Add($"Cargo · {cargo}");

        if (dock.Seats > 0 || profile.Passengers > 0)
            tasks.Add(profile.Passengers > 0 ? $"Boarding · {dock.Seated} / {profile.Passengers} seated · {dock.Seats} passenger seats" :
            $"Boarding · {dock.Seated} seated · {dock.Seats} passenger seats");
        if (profile.Passengers > dock.Seats)
            holds.Add("Passenger target exceeds available seats");
        else if (dock.Seated < profile.Passengers)
            holds.Add("Waiting for passengers to board");

        tasks.Add($"Battery · {Reserve(report.Battery, profile.BatteryTarget)}");
        if (dock.Phase != "Cleared" && profile.BatteryTarget > 0 && report.Battery is double battery && battery < profile.BatteryTarget / 100d)
            holds.Add("Waiting for battery reserve");

        tasks.Add($"Hydrogen · {Reserve(report.Hydrogen, report.NeedsHydrogen ? profile.HydrogenTarget : 0)}");
        if (dock.Phase != "Cleared" && report.NeedsHydrogen && profile.HydrogenTarget > 0 && report.Hydrogen is double hydrogen &&
            hydrogen < profile.HydrogenTarget / 100d)
            holds.Add("Waiting for hydrogen reserve");

        var checks = report.Holds.Where(hold => hold != "Unlock the connector" && hold != "Release the ship from its berth").ToArray();
        tasks.Add(checks.Length == 0 ? "Flight checks · Passed" : $"Flight checks · {string.Join(", ", checks)}");
        holds.AddRange(checks);
        string? blocker = dock.HoldsOverridden ? null : dock.Phase == "Cleared" ? checks.FirstOrDefault() : holds.FirstOrDefault();
        var settings = profile.Turnaround ?? TurnaroundSettings.Default;
        string control = ControlName(settings, dock.Berth, dock.Controller);
        if (settings.AtcEnabled && dock.Phase != "Cleared")
            tasks.Insert(0, dock.HoldsOverridden ?
                $"Clearance ATC · {control}, pilot override recorded. Disconnect manually when ready." :
                dock.Stage is { Name: "RECOVERY HOLD" } ?
                $"Clearance ATC · {control}, emergency recovery. Hold at berth for repairs." :
                dock.Stage is { Name: "QRA SCRAMBLE" } ?
                $"Clearance ATC · {control}, priority scramble. Stand by for startup." :
                dock.Stage is { Name: "PREFLIGHT", Seconds: <= 30 } ?
                $"Clearance ATC · {control}, stand by for takeoff clearance. Final checks in progress." :
                dock.Stage is { Name: "STARTUP CHECK" } ?
                $"Clearance ATC · {control}, hold at berth while the ship starts." :
                dock.Preset is ("Military · Fighter QRA" or "QRA exercise") && blocker is null ? $"Clearance ATC · {control}, cleared for priority takeoff. Disconnect when ready." :
                blocker is null ? $"Clearance ATC · {control}, cleared for takeoff. Disconnect when ready."
            : $"Clearance ATC · {control}, hold at berth. {blocker}.");
        if (dock.Preset is { } preset) tasks.Add($"Turnaround preset · {preset}");
        if (report.IffSquawk is { } squawk)
            tasks.Add($"Transponder · {squawk} · {IffCatalog.Decode(squawk)}");
        if (dock.Notice is { } notice) tasks.Insert(0, $"Flight Ops · {notice}");
        if (!dock.CargoService) tasks.Add("Port services · Cargo transfer unavailable");
        foreach (var check in dock.Checklist ?? [])
            tasks.Add($"Preflight · {check.Name} · {check.Reading}");
        return new($"{report.Ship} · {dock.Berth}", timing, [.. tasks], blocker);
    }

    internal static TurnaroundStage StageAt(double elapsed, TurnaroundSettings settings, DockProcedure? preset = null)
    {
        var applied = preset is not null && settings.Classes?.TryGetValue(preset.Name, out var custom) == true ? custom : null;
        (string Name, int Duration)[] phases =
        [
            (preset?.FirstStage ?? "UNLOADING", Math.Clamp(applied?.UnloadSeconds ?? settings.UnloadSeconds + (preset?.ArrivalOffset ?? 0), 5, 900)),
            (preset?.SecondStage ?? "LOADING AND BOARDING", Math.Clamp(applied?.ServiceSeconds ?? settings.ServiceSeconds + (preset?.ServiceOffset ?? 0), 5, 900)),
            ("PREFLIGHT", Math.Clamp(applied?.CheckSeconds ?? settings.CheckSeconds, 30, 900))
        ];
        foreach (var phase in phases)
        {
            if (elapsed < phase.Duration)
                return new(phase.Name, (int)Math.Ceiling(phase.Duration - elapsed), phase.Duration);
            elapsed -= phase.Duration;
        }
        return new("PREFLIGHT", 0, phases[^1].Duration);
    }

    internal static bool UsesExtendedDocking(TurnaroundSettings settings, DockProcedure procedure) =>
        settings.Classes?.TryGetValue(procedure.Name, out var custom) == true ? custom.ExtendedDocking : settings.ExtendedDocking;

    internal static string? StartupHold(bool secured, CargoLoadingView? load, int seated, TurnaroundProfile plan,
        int? unfinished, double? battery, double? hydrogen, bool needsHydrogen, bool engines) =>
        Preflight(secured, load, seated, plan, unfinished, battery, hydrogen, needsHydrogen, engines)
            .FirstOrDefault(check => check.Blocker is not null)?.Blocker;

    internal static PreflightCheck[] Preflight(bool secured, CargoLoadingView? load, int seated, TurnaroundProfile plan,
        int? unfinished, double? battery, double? hydrogen, bool needsHydrogen, bool engines, string? cargoHold = null)
    {
        double batteryMinimum = Math.Max(.20, plan.BatteryTarget / 100d);
        double hydrogenMinimum = Math.Max(.15, plan.HydrogenTarget / 100d);
        return
        [
            new("Berth restraint", secured ? "Locked and secure" : "Open", secured ? null : "Secure the ship at its berth"),
            new("Cargo transfer", load is { Active: true } ? load.State : cargoHold ?? "No active transfer",
                load is { Active: true } ? "Waiting for cargo transfer" : cargoHold),
            new("Boarding", plan.Passengers > 0 ? $"{seated} / {plan.Passengers} seated" : "No passenger target",
                seated < plan.Passengers ? "Waiting for passengers to board" : null),
            new("Airframe", unfinished switch { 0 => "Complete", int count => $"{count} unfinished", _ => "Scan unavailable" },
                unfinished is 0 ? null : "Block inspection incomplete"),
            new("Thruster checks", engines ? "Functional thrusters selected" : "No functional thrusters selected",
                engines ? null : "No operational thrusters selected for startup"),
            new("Battery reserve", Reserve(battery, (int)Math.Round(batteryMinimum * 100)),
                battery is null || battery < batteryMinimum ? "Waiting for battery reserve" : null),
            new("Hydrogen reserve", needsHydrogen ? Reserve(hydrogen, (int)Math.Round(hydrogenMinimum * 100)) : "Not required",
                needsHydrogen && (hydrogen is null || hydrogen < hydrogenMinimum) ? "Waiting for hydrogen reserve" : null)
        ];
    }

    private static string ControlName(TurnaroundSettings settings, string station, string? controller = null) =>
        !string.IsNullOrWhiteSpace(settings.ControlName) ? settings.ControlName
            : !string.IsNullOrWhiteSpace(controller) ? controller : $"{station} Control";
    internal static string? FlightCall(DepartureView? report, TurnaroundProfile profile)
    {
        if (report is not { Turnaround: null, Flight: { } track }) return null;
        var settings = profile.Turnaround ?? TurnaroundSettings.Default;
        if (!settings.AtcEnabled) return null;
        var waypoint = profile.Waypoint;
        bool onStation = track.Mode is "Mining" or "Work" or "Battle" ||
            waypoint is not null && DistanceKm(track, waypoint) <= .25 && track.SpeedKph is <= 30;
        if (onStation)
        {
            string operation = track.Mode == "Mining" ? "mining" : track.Mode == "Battle" ? "patrol"
                : profile.Operation.Equals("General", StringComparison.OrdinalIgnoreCase) ? "work" : profile.Operation.ToLowerInvariant();
            return waypoint is null ? $"On Station ATC · Begin {operation} operations."
                : $"On Station ATC · {waypoint.Name}. Begin {operation} operations.";
        }
        if (track.Approach is { } call &&
            (track.Mode == "Approach" || track.Mode != "Takeoff" && track.Mode != "Climb"))
        {
            string identity = report.IffIdentity is { Length: > 0 } named ? $"{named}, " : "";
            string transponder = report.IffSquawk is not { } code ? " Report identification and squawk." :
                IffCatalog.Emergencies.TryGetValue(code, out var emergency) ? $" {emergency}, squawking {IffCatalog.Digits(code)}." :
                IffCatalog.TryDecode(code, out _, out _, out _) ? $" Squawking {IffCatalog.Digits(code)}." : " Invalid squawk. Confirm identification.";
            string speed = track.SpeedKph is > 540 ? " Reduce to 150 m/s or below when safe." :
                " Standard approach 150 m/s, subject to safe conditions.";
            return call.Available
                ? $"Approach ATC · {ControlName(settings, call.Station, call.Controller)}, {identity}assigned {call.Berth}. Range {call.DistanceMetres / 1000:N2} km.{transponder}{speed}"
                : $"Approach ATC · {ControlName(settings, call.Station, call.Controller)}, {identity}hold outside the approach. All berths occupied.{transponder}";
        }
        if (track.Mode == "Climb" || track.ClimbMetresPerSecond is > 3)
            return track.ClimbMetresPerSecond is > 3 ? $"Climb ATC · Climbing at {track.ClimbMetresPerSecond:N1} m/s."
                : "Climb ATC · Climb mode selected.";
        if (track.Mode == "Cruise" || track.SpeedKph is > 5)
            return waypoint is null ? "Cruise ATC · En route." : $"Cruise ATC · En route to {waypoint.Name}.";
        return null;
    }

    private static double DistanceKm(FlightTrack track, BoardGps waypoint)
    {
        double dx = waypoint.X - track.X, dy = waypoint.Y - track.Y, dz = waypoint.Z - track.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 1000;
    }

    private static IEnumerable<string> Mission(DepartureView? report, TurnaroundProfile profile)
    {
        if (FlightCall(report, profile) is { } call) yield return call;
        if (profile.Waypoint is { } waypoint)
        {
            if (report?.Flight is { } track)
            {
                yield return $"GPS · {waypoint.Name} · {DistanceKm(track, waypoint):N2} km remaining";
                yield return $"Flight · {track.SpeedKph?.ToString("N0") ?? "—"} km/h · X {track.X:N0} Y {track.Y:N0} Z {track.Z:N0}";
            }
            else yield return $"GPS · {waypoint.Name} · waiting for cockpit telemetry";
        }
        if (report?.RecentOre is { Length: > 0 } recent)
            yield return $"Ore at drills · {string.Join(", ", recent)}";
        if (report is not null)
        {
            var aboard = report?.Cargo.Where(item => item.OreKg is > 0)
                .OrderByDescending(item => item.OreKg).Take(4)
                .Select(item => $"{item.Name} {item.OreKg / 1000:N2} t").ToArray() ?? [];
            if (aboard.Length > 0) yield return $"Ore aboard · {string.Join(", ", aboard)}";
        }
        if (!string.IsNullOrWhiteSpace(profile.MissionNotes)) yield return $"Mission notes · {profile.MissionNotes}";
        foreach (var target in profile.Mining ?? [])
        {
            string reading = report?.CargoScanComplete == true
                ? $"{report.Cargo.Where(item => OreName(item.Name).Equals(OreName(target.Ore), StringComparison.OrdinalIgnoreCase)).Sum(item => item.OreKg ?? 0) / 1000:N2} / {target.Tonnes:N2} t aboard"
                : $"Target {target.Tonnes:N2} t · waiting for cargo telemetry";
            yield return $"Mining · {target.Ore} · {reading}";
        }
    }

    private static string OreName(string value) => value.EndsWith(" Ore", StringComparison.OrdinalIgnoreCase) ? value[..^4].Trim() : value.Trim();
    private static string Reserve(double? fraction, int target) => fraction is double amount
        ? target > 0 ? $"{amount:P0} / {target}% target" : amount.ToString("P0")
        : "Unavailable";

    private static string Duration(double seconds) =>
        TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.FromDays(7).TotalSeconds)).ToString(@"hh\:mm\:ss");
}

internal sealed record DockProcedure(string Name, string FirstStage, string SecondStage, bool Fighter = false, int ArrivalOffset = 0, int ServiceOffset = 0)
{
    internal string QraLabel => Fighter ? "Military · Fighter QRA" : "QRA exercise";

    internal static string[] Classes =>
    [
        "General", "Civilian · Utility", "Civilian · Passenger", "Civilian · Freight", "Civilian · Mining",
        "Civilian · Survey", "Military · Fighter", "Military · Patrol", "Military · Escort",
        "Military · Fleet Logistics", "Military · Recovery"
    ];

    internal static DockProcedure Read(string ship)
    {
        bool Has(string tag) => ship.Contains($"[{tag}]", StringComparison.OrdinalIgnoreCase);
        bool military = Has("Military") || Has("Millitary");
        if (military)
        {
            if (Has("Fighter")) return new("Military · Fighter", "SORTIE DEBRIEF", "FIGHTER SERVICING", Fighter: true, ArrivalOffset: -10, ServiceOffset: -20);
            if (Has("Fleet Logistics")) return new("Military · Fleet Logistics", "INBOUND SUPPLY HANDOVER", "OUTBOUND SUPPLY LOADING");
            if (Has("Recovery")) return new("Military · Recovery", "RECOVERY HANDOVER", "REPAIR SUPPLY LOADING");
            if (Has("Escort")) return new("Military · Escort", "ESCORT DEBRIEF", "RESERVE REPLENISHMENT", ServiceOffset: -10);
            return new("Military · Patrol", "PATROL DEBRIEF", "RESERVE REPLENISHMENT", ServiceOffset: -10);
        }
        if (Has("Passenger")) return new("Civilian · Passenger", "DISEMBARKATION", "BOARDING", ServiceOffset: 15);
        if (Has("Freight")) return new("Civilian · Freight", "FREIGHT UNLOADING", "OUTBOUND CARGO LOADING", ArrivalOffset: 20, ServiceOffset: 20);
        if (Has("Mining") || Has("Miner")) return new("Civilian · Mining", "ORE OFFLOAD", "DRILL AND SUPPLY SERVICE", ArrivalOffset: 15);
        if (Has("Survey")) return new("Civilian · Survey", "SURVEY HANDOVER", "COMMUNICATIONS AND SUPPLIES", ServiceOffset: -15);
        if (Has("Civilian")) return new("Civilian · Utility", "PORT ARRIVAL", "GENERAL SERVICING");
        return new("General", "UNLOADING", "LOADING AND BOARDING");
    }

    internal static string? RepairHold(int? unfinished) => unfinished switch
    {
        null => "Waiting for a complete repair inspection",
        > 0 => $"Waiting for repairs to {unfinished} block(s)",
        _ => null
    };
}
