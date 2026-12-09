using Keen.VRage.Core.Game.Data;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools;
using Keen.Game2.Simulation.WorldObjects.Weapons;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.VRage.Core.Game.Systems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Sound;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.VRage.DCS.Components;
using Tarian.Companion;
using Cue = SE2TARIAN.Game.CockpitVoice.Cue;

namespace SE2TARIAN.Game;

internal static class FlightDeparture
{
    private sealed record BerthClock(Entity Station, double Started, string? Phase = null, double Ended = 0, TurnaroundProfile? Plan = null, bool ReviewNow = false, CargoLoadLine[]? Manifest = null, string? Procedure = null, bool Extended = false, string? Notice = null, long? QraId = null, bool HoldsOverridden = false,
        bool IncidentChecked = false, TurnaroundIncident? Incident = null, double IncidentUntil = 0);
    private sealed record TurnaroundOrder(string Id, string Action, long Sent, CargoLoadLine[]? Manifest, string? Reason, bool DefconTriggered);
    private static (int Battery, int Hydrogen) _reserveTargets = (20, 15);
    private static long _nextReserveRead;

    private static TurnaroundOrder? _order; 
    internal static string SubmitQra(DepartureView? departure, string? reason = null, bool defconTriggered = false)
    {
        if (!QraControl.PilotInShip) return "Sit in a ship cockpit before requesting QRA.";
        if (QraControl.ActivationId is not null || Volatile.Read(ref _order) is { Action: "StartQra" } pending &&
            Environment.TickCount64 - pending.Sent < 30000)
            return "QRA is already active or queued.";
        if (departure is not { ConnectorLocked: true, Secured: true, Turnaround.Id: { } berth })
            return "Lock the connector and secure the ship at a fixed berth before requesting QRA.";
        var preset = DockProcedure.Read(departure.Ship);
        string request = Submit(berth, "StartQra", reason: reason, defconTriggered: defconTriggered);
        SE2Core.Log.Write($"QRA request queued · {departure.Ship} · {berth} · {preset.QraLabel}");
        return preset.Fighter ? request : "QRA exercise requested. The ship will run the scramble sequence.";
    }

    internal static void CancelPendingQra()
    {
        if (Volatile.Read(ref _order) is { Action: "StartQra" } queued)
            Interlocked.CompareExchange(ref _order, null, queued);
    }

    internal static string Submit(string id, string action, CargoLoadLine[]? manifest = null, string? reason = null, bool defconTriggered = false)
    {
        if (action == "StartTurnaround" && manifest is not null && (manifest.Length > 20 ||
            manifest.Any(line => line is null || line.Item == Guid.Empty || !double.IsFinite(line.Units) || line.Units <= 0) ||
            manifest.Select(line => line.Item).Distinct().Count() != manifest.Length))
            return "The preflight manifest needs valid quantities and up to 20 cargo lines.";
        Interlocked.Exchange(ref _order, new TurnaroundOrder(id, action, Environment.TickCount64, manifest, reason, defconTriggered));
        return action switch
        {
            "StartQra" => "QRA scramble requested.",
            "StartRecovery" => "Emergency recovery requested.",
            "StartExtendedDocking" => "Extended docking requested.",
            "ResetTurnaround" => "Flight reset requested. Keep the berth locked while systems are restored.",
            "RequestTakeoff" => "Takeoff clearance requested. Check the ATC response.",
            "OverrideTakeoffHolds" => "Manual hold override requested. Check the departure status.",
            "StartTurnaround" => "Turnaround requested. The ship must be locked and secure.",
            _ => "Final checks requested."
        };
    }
    private static readonly ConditionalWeakTable<Entity, BerthClock> Clock = new();
    private sealed class AudioState
    {
        public double Started;
        public string? LastCue;
        public Cue Foreground;
        public Cue Background;
    }
    private static readonly ConditionalWeakTable<Entity, AudioState> Audio = new();

    private static void PlayStageCue(CubeGridComponent grid, double started, string cue)
    {
        var state = Audio.GetOrCreateValue(grid.Entity);
        if (state.Started == started && state.LastCue == cue) return;
        state.Started = started;
        state.LastCue = cue;
        foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is not FunctionalBlockComponent functional ||
                !((functional.DisplayName.RawText ?? functional.DisplayName.EvaluateText()) ?? "")
                    .Contains("[TA]", StringComparison.OrdinalIgnoreCase) ||
                block.Entity.TryGet<SoundBlockServerComponent>() is not { } sound ||
                block.Entity.TryGet<PowerableBlockComponent>() is { } power && (!power.Enabled || !power.Functional) ||
                sound.Sounds.Count == 0) continue;
            if (sound.IsPlaying) sound.ClearState();
            sound.RequestPlay();
            SE2Core.Log.Write($"Turnaround sound · {cue} · {block.Entity.DEntity} · {(sound.IsPlaying ? "play accepted" : "play did not start")}");
            return;
        }
        SE2Core.Log.Write($"Turnaround sound · {cue} · no powered [TA] sound block with a selected sound");
    }

    internal static DepartureView Capture(Session server, Entity cockpit, CubeGridComponent grid, string shipName, GridMassReading mass,
        ResourceReading resources, ThrustSample thrust, bool secured, double now)
    {
        var blocks = grid.CubeBlockStorage.GetAllCubeBlocks();
        bool locked = false, hydrogenPropulsion = false, enabledThruster = false;
        CubeGridComponent? dock = null;
        string? berthConnectorId = null;
        int seats = 0, seated = 0, drills = 0, welders = 0, grinders = 0, weapons = 0;
        double dryKg = 0;
        int? unfinished = blocks.Length <= 4096 ? 0 : null;
        var aboard = new Dictionary<ItemDefinition, double>();
        bool scanComplete = unfinished.HasValue;
        if (scanComplete)
            foreach (var block in blocks)
            {
                if (block is null) continue;
                if (block.EffectiveBuildProgress < BlueprintProduction.FinishedIntegrity)
                    unfinished++;
                if (block.Entity.TryGet<ConnectorComponent>() is { IsConnected: true } connector)
                {
                    locked = true;
                    if (dock is null && connector.ConnectedEntity?.TryGet<CubeBlockComponent>() is { Grid: { } station } berthBlock)
                    {
                        dock = station;
                        berthConnectorId = berthBlock.Entity.DEntity.ToString();
                    }
                }
                if (!ReferenceEquals(block.Entity, cockpit) && block.EffectiveBuildProgress >= BlueprintProduction.FinishedIntegrity &&
                    block.Entity.TryGet<SeatComponent>() is { } seat)
                {
                    seats++;
                    if (seat.Pilot is not null) seated++;
                }
                if (block.Entity.TryGet<ThrusterComponent>() is { } engine && block is PowerableBlockComponent power &&
                    power.Enabled && power.Functional)
                {
                    enabledThruster = true;
                    hydrogenPropulsion |= engine.Definition.ThrustClass.ToString() == "Hydrogen";
                }

                string definition = block.Definition.DebugNameShort;
                dryKg += block.Definition.Mass;
                bool drill = block.Entity.TryGet<DrillComponent>() is not null;
                if (drill) drills++;
                if (block.Entity.TryGet<IntegrityBlockToolComponent>() is not null)
                {
                    if (definition.Contains("Welder", StringComparison.OrdinalIgnoreCase)) welders++;
                    if (definition.Contains("Grinder", StringComparison.OrdinalIgnoreCase)) grinders++;
                }
                if (block.Entity.TryGet<WeaponBlockToolComponent>() is not null ||
                    block.Entity.TryGet<ProjectileWeaponBaseComponent>() is not null)
                    weapons++;
                bool storage = drill ||
                    definition.Contains("CargoContainer", StringComparison.OrdinalIgnoreCase) ||
                    definition.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
                    definition.Contains("Barrel", StringComparison.OrdinalIgnoreCase);
                foreach (var component in block.Entity.Components)
                    if (component is InventoryComponent inventory)
                        foreach (var stack in inventory.Items)
                            if (storage || (stack.Definition.Type & ItemTypes.Ore) != 0)
                                aboard[stack.Definition] = aboard.GetValueOrDefault(stack.Definition) + (double)stack.Amount;
            }

        double? loadedKg = thrust.MassKg ?? mass.TotalKg;
        bool? inGravity = thrust.Gravity is { } gravity ? gravity.Length >= .05 : null;
        double? lift = null;
        if (inGravity == true && loadedKg is > 0 && thrust.Gravity is { } direction &&
            (thrust.Capacity ?? thrust.ReportedCapacity) is { } capacity)
        {
            double force = EngineeringAssessment.ForceAlong(capacity, direction.Scale(-1 / direction.Length));
            if (double.IsFinite(force) && (force > 0 || !secured))
                lift = force / (loadedKg.Value * direction.Length);
        }
        double? battery = resources.BatteryCapacityMWh is > 0
            ? resources.BatteryStoredMWh / resources.BatteryCapacityMWh : null;
        string[] holds = FlightReadiness.GetHolds(ShipStartup.IsParked(grid.Entity), locked, secured,
            inGravity, lift, EngineeringAssessment.SafetyLiftRatio, battery, hydrogenPropulsion,
            resources.HydrogenFraction, unfinished, scanComplete ? enabledThruster : null);
        if (loadedKg is not > 0) holds = [.. holds, "Loaded mass unavailable"];
        TurnaroundDock? turnaround = null;
        if (dock is null)
        {
            Clock.Remove(grid.Entity);
            UpdateProcedureAudio(grid.Entity, Cue.None, Cue.None);
        }
        else
        {
            if (!Clock.TryGetValue(grid.Entity, out var clock) || !ReferenceEquals(clock.Station, dock.Entity))
            {
                Clock.Remove(grid.Entity);
                clock = new BerthClock(dock.Entity, now);
                Clock.Add(grid.Entity, clock);
            }
            if (clock.Procedure == "QRA" && (clock.QraId is null || clock.QraId != QraControl.ActivationId))
            {
                if (clock.Phase == "Starting" && ShipStartup.IsParked(grid.Entity))
                    ShipStartup.Toggle(grid.Entity, inGravity != false, parkOnly: true, tintLights: false);
                SetClock(new BerthClock(dock.Entity, now, Notice: "QRA stood down."));
            }
            var preset = DockProcedure.Read(shipName);
            string berth = $"{dock.Entity.DEntity}/{grid.Entity.DEntity}";
            if (Volatile.Read(ref _order) is { } order && order.Id == berth &&
                ReferenceEquals(Interlocked.CompareExchange(ref _order, null, order), order))
            {
                bool extend = order.Action == "StartExtendedDocking";
                bool starting = order.Action is "StartTurnaround" or "StartQra" or "StartRecovery" || extend;
                bool recovery = order.Action == "StartRecovery";
                bool qra = order.Action == "StartQra";
                bool overrideRoutine = (recovery || qra) && (clock.Phase == "Active" || qra && clock.Phase == "Starting") &&
                    clock.Procedure != "Recovery" && clock.Procedure != (recovery ? "Recovery" : "QRA");
                if (Environment.TickCount64 - order.Sent >= (qra ? 30000 : 5000))
                {
                    if (qra)
                    {
                        SetClock(clock with { Notice = "QRA request expired. Resume the game and try again." });
                        SE2Core.Log.Write($"QRA request expired · {shipName}");
                    }
                }
                else if (order.Action == "ResetTurnaround")
                {
                    if (secured && clock.Procedure != "QRA" && ShipStartup.ResetTurnaroundToFlight(grid.Entity, inGravity != false))
                    {
                        SetClock(clock with { Phase = "Cleared", Ended = now, Plan = null, Manifest = null,
                            Procedure = null, Extended = false, ReviewNow = false, HoldsOverridden = false, Notice = "Turnaround cleared. Disconnect manually when ready." });
                        SE2Core.Log.Write($"Turnaround reset · {shipName} · flight systems restored at {dock.DisplayName.EvaluateText()}");
                    }
                    else
                    {
                        string notice = clock.Procedure == "QRA" ? "Stand down QRA before clearing turnaround."
                            : "Reset blocked. Secure the ship at a fixed berth and check that its systems can be restored.";
                        SetClock(clock with { Notice = notice });
                        SE2Core.Log.Write($"Turnaround reset blocked · {shipName} · {notice}");
                    }
                }
                else if (order.Action == "OverrideTakeoffHolds")
                {
                    if (secured && clock.Procedure != "QRA" && ShipStartup.ResetTurnaroundToFlight(grid.Entity, inGravity != false))
                    {
                        SetClock(clock with { Phase = "Ended", Ended = now, Plan = clock.Plan ?? TurnaroundProfile.Read(),
                            Procedure = null, Extended = false, ReviewNow = false, HoldsOverridden = true,
                            Notice = "Pilot overrode turnaround holds. Disconnect manually when ready." });
                        SE2Core.Log.Write($"Turnaround holds overridden · {shipName} · {dock.DisplayName.EvaluateText()}");
                    }
                    else SetClock(clock with { Notice = "Override unavailable. Secure at a fixed berth and stand down QRA first." });
                }
                else if (order.Action == "RequestTakeoff")
                {
                    if (!secured)
                        SetClock(clock with { Notice = "Secure at a fixed berth before requesting clearance." });
                    else if (clock.Phase == "Active" && clock.Procedure is null)
                        SetClock(clock with { ReviewNow = true, Notice = "Takeoff clearance requested. Running final checks." });
                    else if (clock.Phase is null or "Ended" or "Cleared")
                        SetClock(clock with { Phase = "Ended", Ended = now, Plan = clock.Plan ?? TurnaroundProfile.Read(),
                            Notice = "Takeoff clearance requested." });
                }
                else if (starting && (clock.Phase is not ("Active" or "Starting") || overrideRoutine) &&
                    secured && (qra ? QraControl.Activate(order.Reason ?? $"{preset.QraLabel} requested at {dock.DisplayName.EvaluateText()}",
                        () => ShipStartup.BeginTurnaround(grid.Entity, inGravity != false, tintLights: false),
                        id => StandDownTurnaround(grid.Entity, id, inGravity != false), order.DefconTriggered)
                        : ShipStartup.BeginTurnaround(grid.Entity, inGravity != false)))
                {
                    var selectedPlan = TurnaroundProfile.Read();
                    if (qra || recovery) selectedPlan = selectedPlan with { Passengers = 0 };
                    SetClock(new BerthClock(dock.Entity, now, "Active", Plan: selectedPlan, Manifest: order.Manifest,
                        Procedure: qra ? "QRA" : recovery ? "Recovery" : null, Extended: extend,
                        QraId: qra ? QraControl.ActivationId : null));
                    SE2Core.Log.Write($"Turnaround Active · {shipName} · {dock.DisplayName.EvaluateText()} · {(qra ? preset.QraLabel : clock.Procedure ?? preset.Name)}");
                }
                else if (qra)
                {
                    string notice = !secured ? "QRA blocked. Secure the ship at a fixed berth." : clock.Procedure switch
                    {
                        "Recovery" => "QRA blocked during emergency recovery.",
                        _ when QraControl.ActivationId is not null => "QRA sequence is already running.",
                        _ => "QRA blocked. The ship could not enter its parked startup state."
                    };
                    SetClock(clock with { Notice = notice });
                    SE2Core.Log.Write($"QRA request refused · {shipName} · {notice}");
                }
                else if (extend && clock is { Phase: "Active", Procedure: null })
                    SetClock(clock with { Extended = true, ReviewNow = false });
                else if (!starting && clock.Phase == "Active")
                    SetClock(clock with { ReviewNow = true });
            }
            var loading = CargoLoading.ReadAtDock(server, dock.Entity, grid.Entity);
            double elapsed = Math.Max(0, (clock.Phase is "Ended" or "Cleared" ? clock.Ended : now) - clock.Started);
            TurnaroundStage? stage = null;
            PreflightCheck[]? checklist = null;
            bool extendedDockingScheduled = false;
            if (clock.Phase == "Active" && clock.Plan is { } plan)
            {
                long tick = Environment.TickCount64;
                if (tick >= _nextReserveRead)
                {
                    _nextReserveRead = tick + 1500;
                    var current = TurnaroundProfile.Read();
                    _reserveTargets = (current.BatteryTarget, current.HydrogenTarget);
                }
                plan = plan with { BatteryTarget = _reserveTargets.Battery, HydrogenTarget = _reserveTargets.Hydrogen };
                var settings = plan.Turnaround ?? TurnaroundSettings.Default;
                string? repairHold = clock.Procedure == "Recovery" ? DockProcedure.RepairHold(unfinished) : null;
                double qraSeconds = CockpitVoice.QraSeconds;
                stage = clock.Procedure switch
                {
                    "Recovery" when repairHold is not null => new("RECOVERY HOLD", 0, 0, repairHold),
                    "Recovery" => new("PREFLIGHT", 0, 0),
                    "QRA" => new("QRA SCRAMBLE", (int)Math.Ceiling(Math.Max(0, qraSeconds - elapsed)), (int)Math.Ceiling(qraSeconds)),
                    _ => TurnaroundBoard.StageAt(clock.ReviewNow ? double.MaxValue : elapsed, settings, preset)
                };
                extendedDockingScheduled = !clock.ReviewNow && clock.Procedure is null &&
                    (clock.Extended || TurnaroundBoard.UsesExtendedDocking(settings, preset));
                if (extendedDockingScheduled && stage.Name == "PREFLIGHT")
                    stage = new("EXTENDED DOCKING", 0, 0, "Run final checks when ready to depart");
                if (clock.Procedure is null && loading is { Active: true } && ColonyManagement.BerthPowerLost(server, dock.Entity))
                    stage = new("BERTH POWER LOST", 0, 0, "Waiting for powered cargo service");
                if (stage.Name is "PREFLIGHT" or "QRA SCRAMBLE" or "RECOVERY HOLD")
                {
                    bool engines = ShipStartup.CanRestoreThrusters(grid.Entity, out bool needsHydrogen);
                    string? cargoHold = null;
                    if (clock.Manifest is { Length: > 0 } manifest)
                    {
                        if (!scanComplete) cargoHold = "Cargo scan incomplete";
                        else
                        {
                            var quantities = aboard.ToDictionary(entry => entry.Key.Guid, entry => entry.Value);
                            int missing = manifest.Count(line => quantities.GetValueOrDefault(line.Item) + .00001 < line.Units);
                            if (missing > 0) cargoHold = $"Planned cargo missing on {missing} line(s)";
                        }
                    }
                    checklist = TurnaroundBoard.Preflight(secured, loading, seated, plan, unfinished, battery,
                        resources.HydrogenFraction, needsHydrogen, engines, cargoHold);
                }
                if (stage.Seconds == 0 && stage.Name != "EXTENDED DOCKING")
                {
                    string? hold = stage.Hold ?? checklist?.FirstOrDefault(check => check.Blocker is not null)?.Blocker;
                    if (hold is null && clock.Procedure is null && !clock.IncidentChecked)
                    {
                        var incident = OperationalIncidents.RollTurnaround(Random.Shared.Next(100),
                            clock.Manifest is { Length: > 0 } || loading is { Lines.Length: > 0 } || aboard.Count > 0);
                        SetClock(clock with { IncidentChecked = true, Incident = incident,
                            IncidentUntil = incident is null ? 0 : now + incident.Seconds });
                        if (incident is not null)
                            SE2Core.Log.Write($"Turnaround incident · {shipName} · {incident.Hold}");
                    }
                    if (clock.Incident is { } pending && now < clock.IncidentUntil)
                        stage = new("HOLD", (int)Math.Ceiling(clock.IncidentUntil - now), pending.Seconds, pending.Hold);
                    else if (hold is null)
                    {
                        ShipStartup.EndTurnaround(grid.Entity);
                        SetClock(clock with { Phase = "Starting", Notice = clock.Incident?.Resolution ?? clock.Notice, Incident = null });
                        SE2Core.Log.Write($"Turnaround checks passed · {shipName} · starting ship");
                    }
                    else stage = stage with { Name = stage.Name == "BERTH POWER LOST" ? stage.Name :
                        repairHold is not null ? "RECOVERY HOLD" : "HOLD", Hold = hold };
                }
            }
            if (clock.Phase == "Starting")
            {
                if (ShipStartup.IsParked(grid.Entity))
                    stage = new("STARTUP CHECK", ShipStartup.StartupRemaining(grid.Entity), 4);
                else
                {
                    SetClock(clock with { Phase = "Ended", Ended = now });
                    SE2Core.Log.Write($"Turnaround startup finished · {shipName} · checking takeoff clearance");
                }
            }
            var foreground = stage?.Name switch
            {
                "QRA SCRAMBLE" => Cue.None,
                "HOLD" or "RECOVERY HOLD" or "BERTH POWER LOST" => Cue.DepartureHold,
                "PREFLIGHT" => Cue.FinalChecks,
                "EXTENDED DOCKING" => Cue.ExtendedDock,
                "STARTUP CHECK" => Cue.ApuStart,
                { } name when name == preset.FirstStage => Cue.BerthArrival,
                { } name when name == preset.SecondStage => Cue.BerthService,
                _ => Cue.None
            };
            bool cleared = clock.HoldsOverridden || loading is not { Active: true } &&
                holds.All(hold => hold is "Unlock the connector" or "Release the ship from its berth");
            if (clock is { Phase: "Ended", Plan: { } completedPlan, HoldsOverridden: false } &&
                (completedPlan.Turnaround ?? TurnaroundSettings.Default).AtcEnabled)
                foreground = cleared ? Cue.TakeoffClear : Cue.DepartureHold;

            var background = Cue.None;
            if (stage?.Name != "QRA SCRAMBLE" && foreground is not (Cue.ApuStart or Cue.TakeoffClear) && clock.Phase != "Ended")
            {
                if (loading is { Active: true, Unload: false })
                    background = Cue.CargoLoading;
                else if (clock.Phase == "Active" && battery is double fraction &&
                    fraction < Math.Max(.20, _reserveTargets.Battery / 100d))
                    background = Cue.BatteryCharge;
            }
            // Startup itself queues the APU clip so manual startup and turnaround use the same trigger.
            UpdateProcedureAudio(grid.Entity, foreground == Cue.ApuStart ? Cue.None : foreground, background);
            if (stage is { Name: not "QRA SCRAMBLE" } && !CockpitVoice.HasClip(foreground))
                PlayStageCue(grid, clock.Started, stage.Name);
            else if (clock.Phase == "Ended" && foreground == Cue.None && !CockpitVoice.HasClip(Cue.TakeoffClear))
                PlayStageCue(grid, clock.Started, "TURNAROUND COMPLETE");
            var port = PortRules.Read(dock);
            turnaround = new TurnaroundDock(port.Name, elapsed, seats, seated, loading, berth,
                clock.Phase, stage, checklist, port.Controller, port.CargoService, clock.Procedure switch
                { "QRA" => preset.QraLabel, "Recovery" => "Emergency Recovery", _ => preset.Name }, clock.Notice, extendedDockingScheduled, clock.Phase == "Ended" && cleared &&
                (clock.Plan?.Turnaround ?? TurnaroundSettings.Default).AtcEnabled, berthConnectorId, clock.HoldsOverridden);

            void SetClock(BerthClock value)
            {
                clock = value;
                Clock.Remove(grid.Entity);
                Clock.Add(grid.Entity, value);
            }
        }
        var position = grid.Entity.Data.GetWorldTransform().Position;
        double? climb = thrust.Gravity is { Length: >= .05 } gravityVector && thrust.Velocity is { } velocity
            ? -(velocity.X * gravityVector.X + velocity.Y * gravityVector.Y + velocity.Z * gravityVector.Z) / gravityVector.Length
            : null;
        var track = new FlightTrack(position.X, position.Y, position.Z, thrust.Velocity?.Length * 3.6,
            !locked && !secured ? BerthApproach.Read(server, grid, now) : null, climb, ShipSafetySystem.SpeedModeLabel);
        return new DepartureView(shipName, loadedKg, lift, inGravity, EngineeringAssessment.SafetyLiftRatio,
            battery, resources.HydrogenFraction, hydrogenPropulsion, locked, secured, unfinished, scanComplete, holds,
            aboard.Select(line => new AboardCargo(line.Key.Guid, FactoryProduction.ItemLabel(line.Key), line.Value,
                (line.Key.Type & ItemTypes.Ore) != 0 ? line.Value * (double)line.Key.MassPerUnit : null,
                ColonyManagement.MarketPrice(line.Key)?.Buyback * (decimal)line.Value,
                CommodityPricing.KeenValue(line.Key.Guid, (decimal)line.Value)))
                .OrderBy(line => line.Name).ToArray(), turnaround, track, DrillResearch.ReadRecentOres(grid.Entity),
            scanComplete && dryKg > 0 ? DetectedShipClass.From(dryKg, drills, welders, grinders, weapons) : null,
            MinedBuybackValue: DrillResearch.ReadMinedValue(grid.Entity));
    }

    private static void StandDownTurnaround(Entity ship, long id, bool inGravity)
    {
        if (!Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(ship) ||
            !Clock.TryGetValue(ship, out var clock) || clock.QraId != id)
            return;
        if (clock.Phase == "Starting" && ShipStartup.IsParked(ship))
            ShipStartup.Toggle(ship, inGravity, parkOnly: true, tintLights: false);
        Clock.Remove(ship);
        Clock.Add(ship, new BerthClock(clock.Station, clock.Started, Notice: "QRA stood down."));
    }

    private static void UpdateProcedureAudio(Entity grid, Cue foreground, Cue background)
    {
        var audio = Audio.GetOrCreateValue(grid);
        if (audio.Foreground == foreground && audio.Background == background)
            return;
        audio.Foreground = foreground;
        audio.Background = background;
        CockpitVoice.SetProcedure(grid, foreground, background);
    }
}

