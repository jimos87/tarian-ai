using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render.Lcd;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static partial class CockpitDisplays
{
    private sealed record Active(Entity Cockpit, LcdMultiPanelComponent? Panel, int[] Surfaces)
    {
        public long LastSample;
        public string? LastAtc;
    }
    private sealed record DisplayState(LcdPanelSurfaceState Original, LcdPanelSurfaceState Applied);
    private static TurnaroundProfile _atcProfile = new();
    private static long _nextAtcProfile;
    private static readonly ConcurrentDictionary<Scene, Active> Cockpits = new();
    private static readonly ConcurrentDictionary<(LcdMultiPanelComponent Panel, int Surface), DisplayState> Displays = new();
    private static readonly ConcurrentDictionary<LcdMultiPanelComponent, byte> QraOverrides = new();
    private static readonly ConditionalWeakTable<LcdPanelSurfaceRenderComponent, HashSet<int>> Rendered = new();
    internal enum Page { Flight, Cruise, Radar, TrafficTerrain, Squawk, Departure, Mining, Docking, Landing, Atc, Cargo, Tactical, Power, WorkOrder, Survey, Endurance, Response, Readiness }
    private sealed class Selection
    {
        public volatile Page Page;
        public volatile bool PreferFlight;
        public volatile Page[] Pages = UtilityPages;
        public volatile int SurfaceCount;
    }
    private static readonly ConditionalWeakTable<Entity, Selection> Selections = new();

    private static string? ReadAtc(DepartureView? report)
    {
        long now = Environment.TickCount64;
        if (now >= _nextAtcProfile)
        {
            _nextAtcProfile = now + 2000;
            _atcProfile = TurnaroundProfile.Read();
        }
        return report?.Turnaround is not null
            ? TurnaroundBoard.Read(report, _atcProfile).Tasks.FirstOrDefault(task => task.StartsWith("Clearance ATC", StringComparison.Ordinal))
            : TurnaroundBoard.FlightCall(report, _atcProfile);
    }

    private static InstrumentPanel AtcPage(string? phase, string? message, string? squawk) =>
        new("ATC RADIO", message is null ? "STANDBY" : (phase ?? "").Replace(" ATC", "", StringComparison.Ordinal).ToUpperInvariant(),
            message ?? "No active ATC call", squawk is { Length: > 0 } ? [new("Squawk", squawk)] : [],
            Tone: message?.Contains("hold", StringComparison.OrdinalIgnoreCase) == true ? "caution" : "normal");

    internal static Page Selected(Entity cockpit) => Selections.TryGetValue(cockpit, out var selected) ? selected.Page : Page.Flight;

    internal static void Cycle(Entity cockpit)
    {
        var selected = Selections.GetOrCreateValue(cockpit);
        selected.PreferFlight = false;
        var pages = selected.Pages;
        selected.Page = pages[(Array.IndexOf(pages, selected.Page) + 1) % pages.Length];
        Log.Write($"Cockpit page selected · seat {cockpit.DEntity} · {selected.Page}");
    }

    internal static void ResetToFlight(Entity cockpit)
    {
        var selection = Selections.GetOrCreateValue(cockpit);
        selection.Page = Page.Flight;
        selection.PreferFlight = true;
        Log.Write($"Cockpit LCD reset · seat {cockpit.DEntity} · Flight");
    }

    public static void Declare(Feature feature)
    {
        feature.Postfix(typeof(LcdMultiPanelComponent), "Serialize",
            typeof(CockpitDisplays), nameof(PreserveSavedContent), args: [typeof(LcdMultiPanelObjectBuilder)]);
        feature.Postfix(typeof(LcdPanelSurfaceRenderComponent), "RebuildSurfaceContent",
            typeof(CockpitDisplays), nameof(ReportRender), args: [typeof(LcdPanelSurfaceContext)]);
    }

    public static void Update(Scene scene, Entity? cockpit, EngineeringSnapshot snapshot, InstrumentPanel? startup = null)
    {
        if (cockpit is null || DisplayRouting.Settings().Output == DisplayOutput.MenuOnly)
        {
            Release(scene);
            return;
        }
        if (!Cockpits.TryGetValue(scene, out var active) || !ReferenceEquals(active.Cockpit, cockpit))
        {
            Release(scene);
            var panel = cockpit.TryGet<LcdMultiPanelComponent>();
            int[] surfaces = panel is null ? [] : Enumerable.Range(0, panel.SurfaceCount).Where(index =>
            {
                var state = panel.GetSurfaceState(index);
                return IsBlank(state);
            }).ToArray();
            Cockpits[scene] = active = new Active(cockpit, panel, surfaces);
            Log.Write($"Cockpit instrumentation · {snapshot.GridName} · seat {cockpit.DEntity} · " +
                $"{surfaces.Length} available / {panel?.SurfaceCount ?? 0} LCD surfaces");
        }

        if (active.Panel is not { } lcd || active.Surfaces.Length == 0)
            return;
        bool gpws = CockpitAlerts.GpwsEnabled, tcas = CockpitAlerts.TcasEnabled;
        if (!gpws || !tcas)
            snapshot = snapshot with
            {
                GroundWarning = gpws ? snapshot.GroundWarning : ShipGroundWarning.Warning.None,
                Traffic = tcas ? snapshot.Traffic : null
            };
        var profile = Profile(snapshot.GridName, snapshot.Departure?.IffSquawk);
        var selection = Selections.GetOrCreateValue(cockpit);
        selection.Pages = profile;
        selection.SurfaceCount = active.Surfaces.Length;
        var selected = profile.Contains(selection.Page) ? selection.Page : Page.Flight;
        bool preferFlight = selected == Page.Flight && selection.PreferFlight;
        if (preferFlight && startup?.Reading == "FLIGHT READY")
            startup = null;
        string? atc = ReadAtc(snapshot.Departure);
        string?[] atcParts = atc?.Split('·', 2, StringSplitOptions.TrimEntries) ?? [];
        string atcPhase = atcParts.FirstOrDefault() ?? "";
        string? atcMessage = atcParts.Length > 1 ? atcParts[1] : null;
        string? squawk = snapshot.Departure?.IffSquawk ?? IffCatalog.ShipSquawk(snapshot.GridName);
        var pages = new string[active.Surfaces.Length];
        int centre = pages.Length > 1 ? 1 : 0;
        if (pages.Length > 1) pages[0] = TrafficTerrainPage(snapshot, gpws, tcas).Encode();
        if (pages.Length > 2) pages[2] = SquawkPage(snapshot, squawk).Encode();
        for (int slot = 3; slot < pages.Length; slot++)
            pages[slot] = Render(slot - 3 < profile.Length - CommonPages.Length
                ? profile[CommonPages.Length + slot - 3] : Page.Power).Encode();
        var centrePage = Render(selected);

        InstrumentPanel Render(Page page) => page switch
        {
            Page.Flight when snapshot.Attitude is { } attitude => new InstrumentPanel("TARIAN AI / FLIGHT DISPLAY", "", null, [],
                PrimaryFlight: new(attitude, snapshot.Flight.LiftRatio, snapshot.GroundWarning == ShipGroundWarning.Warning.LowClearance,
                    ShipSafetySystem.SpeedModeLabel, ShipSafetySystem.SpeedLimitEnabled ? ShipSafetySystem.SpeedLimitKph : null, gpws, tcas)),
            Page.Flight => new InstrumentPanel("FLIGHT", Number(snapshot.Flight.LiftRatio, "0.00"),
                OperationsMath.LiftStatus(snapshot.Flight.LiftRatio),
                [new("Flight mode", ShipSafetySystem.SpeedModeLabel),
                 new("Net thrust", Number(snapshot.ActiveThrustN / 1000, "N1", " kN"))]),
            Page.Cruise => new InstrumentPanel("CRUISE CONTROL",
                ShipSafetySystem.CruiseEnabled ? "ENGAGED" : "OFF",
                $"Toggle · {PluginKeys.Label("cruise", "Keyboard::Numpad6")}",
                [new("Flight phase", ShipSafetySystem.SpeedModeLabel),
                 new("Target speed", $"{ShipSafetySystem.EffectiveCruiseKph:0.#} km/h"),
                 new("Manual input", "Cancels cruise")]),
            Page.Atc => AtcPage(atcPhase, atcMessage, squawk),
            Page.Departure => DeparturePage(snapshot),
            Page.Mining => MiningPage(snapshot.Operations.Mining, snapshot.Departure),
            Page.Docking => (DockingPage(snapshot.Operations.Docking) with
            {
                Title = ReferenceEquals(profile, MinerPages) ? "ORE OFFLOAD" :
                    ReferenceEquals(profile, SalvagePages) ? "SALVAGE / RECOVERY" : "DOCKING"
            }),
            Page.Landing => LandingPage(snapshot.Operations.Landing),
            Page.Radar => RadarPage(snapshot.Terrain),
            Page.TrafficTerrain => TrafficTerrainPage(snapshot, gpws, tcas),
            Page.Squawk => SquawkPage(snapshot, squawk),
            Page.Tactical => TacticalPage(snapshot),
            Page.Readiness => ReadinessPage(snapshot),
            Page.Cargo => RoutedPage("Cargo", snapshot),
            Page.WorkOrder => WorkOrderPage(snapshot),
            Page.Survey => SurveyPage(snapshot),
            Page.Endurance => EndurancePage(snapshot),
            Page.Response => ResponsePage(snapshot),
            _ => RoutedPage("Power", snapshot)
        };
        if (selected == Page.Departure && snapshot.Departure?.Turnaround?.Stage is { } stage)
        {
            var rows = new List<InstrumentRow>();
            if (atcMessage is not null) rows.Add(new("ATC", atcMessage));
            if (snapshot.Departure?.Turnaround?.Checklist is { Length: > 0 } checks)
            {
                var ordered = checks.OrderByDescending(check => check.Blocker is not null).ToArray();
                int first = stage.Name == "PREFLIGHT" ? (stage.Duration - stage.Seconds) / 5 % 3 * 3 : 0;
                foreach (var check in ordered.Skip(first).Take(3))
                    rows.Add(new(check.Name, check.Blocker is null ? $"PASS · {check.Reading}" : $"HOLD · {check.Reading}"));
            }
            else if (stage.Name is "PREFLIGHT" or "HOLD" or "STARTUP CHECK")
            {
                var departure = snapshot.Departure!;
                rows.Add(new("Battery reserve", departure.Battery is { } battery ? $"{battery:P0}" : "Unavailable"));
                rows.Add(new("Hydrogen reserve", departure.Hydrogen is { } fuel ? $"{fuel:P0}" : "—"));
                rows.Add(new("Airframe", departure.Unfinished is 0 ? "Check passed" : "Inspection required"));
                rows.Add(new("Engines", stage.Name == "STARTUP CHECK" ? "Starting" : "Inhibited"));
            }
            if (stage.Hold is { } hold) rows.Insert(0, new("Hold", hold));
            else if (stage is { Name: "PREFLIGHT", Seconds: <= 30 })
                rows.Insert(0, new("Departure radio", "Stand by for clearance"));
            else if (stage.Name == "PREFLIGHT")
            {
                string check = ((stage.Duration - stage.Seconds) / (double)stage.Duration) switch
                {
                    < .2 => "Battery bus",
                    < .35 => "Fuel and airframe",
                    _ => "Flight controls"
                };
                rows.Insert(0, new("Running check", check));
            }
            if (snapshot.Departure?.Turnaround?.Loading is { Active: true } loading)
                rows.Add(new("Cargo", loading.State));
            centrePage = new InstrumentPanel("TURNAROUND", TimeSpan.FromSeconds(stage.Seconds).ToString(@"mm\:ss"),
                stage.Name, [.. rows], stage.Duration > 0 ? 1d - stage.Seconds / (double)stage.Duration : null, Tone: "caution");
        }
        if (startup is not null)
            centrePage = startup;
        bool urgent = snapshot.GroundWarning is ShipGroundWarning.Warning.PullUp or ShipGroundWarning.Warning.SinkRate or ShipGroundWarning.Warning.TerrainAhead ||
            snapshot.Traffic is { Resolution: not "TRAFFIC" };
        if (urgent && pages.Length == 1)
            centrePage = TrafficTerrainPage(snapshot, gpws, tcas);
        else if (!urgent && profile.Contains(Page.Tactical) && !preferFlight && selected == Page.Flight && snapshot.Hostile is not null)
            centrePage = TacticalPage(snapshot);
        string timer = snapshot.Departure?.Turnaround switch
        {
            { Stage: { Duration: > 0 } timed } => $"{timed.Name} {TimeSpan.FromSeconds(Math.Max(0, timed.Seconds)).ToString(@"mm\:ss")}",
            { Stage: { } activeStage } => activeStage.Name,
            { HoldsOverridden: true } => "HOLDS OVERRIDDEN",
            { ClearedForTakeoff: true } => "CLEARED FOR TAKEOFF",
            { Phase: "Cleared" } => "CLEARED",
            { Phase: "Ended" } => "COMPLETE",
            { } => "AT BERTH",
            _ => "STANDBY"
        };
        pages[centre] = (centrePage with { TurnaroundTimer = timer }).Encode();
        LcdPanelSurfaceState[]? next = null;
        string? displayedAtc = null;
        for (int slot = 0; slot < active.Surfaces.Length; slot++)
        {
            int index = active.Surfaces[slot];
            if (index == 0 && QraOverrides.ContainsKey(lcd)) continue;
            var current = lcd.GetSurfaceState(index);
            var key = (lcd, index);
            if (Displays.TryGetValue(key, out var previous) && !current.Equals(previous.Applied))
            {
                // Transfer control back to the player if they edit the LCD during a flight.
                Displays.TryRemove(key, out _);
                continue;
            }
            if (previous is null && !IsBlank(current))
                continue;
            string text = pages[slot];
            if (atcMessage is not null && text.Contains(atcMessage, StringComparison.Ordinal)) displayedAtc = atc;
            if (previous is not null && current.Text == text)
                continue;
            var state = current;
            state.Content = LcdPanelContent.TextAndImage;
            state.Text = text;
            state.BackgroundColor = startup is not null && slot == (pages.Length > 1 ? 1 : 0)
                ? new ColorSRGB(0, 0, 0) : new ColorSRGB(8, 20, 38);
            state.TextColor = new ColorSRGB(216, 237, 255);
            if (!state.Font.IsValid())
                state.Font = lcd.Definition.DefaultFont;
            float aspect = lcd.Definition.Surfaces[index].AspectRatio;
            state.FontSize = pages.Length == 1 ? 32f : aspect < 1.5f ? 42f : 48f;
            Displays[key] = new DisplayState(previous?.Original ?? current, state);
            next ??= (LcdPanelSurfaceState[])lcd.SurfaceStates.Clone();
            next[index] = state;
        }
        if (next is not null)
        {
        string? logKey = displayedAtc;
        if (atcPhase == "Approach ATC" && logKey?.LastIndexOf(" Range ", StringComparison.Ordinal) is >= 0 and var range)
            logKey = logKey[..range];
        if (active.LastAtc != logKey)
        {
            active.LastAtc = logKey;
            if (displayedAtc is not null) Log.Write($"ATC LCD · {snapshot.GridName} · {displayedAtc}");
        }
            lcd.SurfaceStates = next;
            if (active.LastSample == 0 || Stopwatch.GetElapsedTime(active.LastSample).TotalSeconds >= 5)
            {
                active.LastSample = Stopwatch.GetTimestamp();
                Log.Write($"Cockpit LCD telemetry · {snapshot.GridName} · seat {cockpit.DEntity} · " +
                    $"lift T/W {Number(snapshot.Flight.LiftRatio, "0.00")} · " +
                    $"net thrust {Number(snapshot.ActiveThrustN / 1000, "N1", " kN")} · mass {Number(snapshot.MassKg, "N0", " kg")}");
            }
        }
    }

    internal static InstrumentPanel RoutedPage(string name, EngineeringSnapshot sample)
    {
        var departure = sample.Departure;
        var atc = name == "ATC" ? ReadAtc(departure) : null;
        var dock = departure?.Turnaround;
        return name switch
        {
            "Flight" => new("FLIGHT", Number(sample.Flight.LiftRatio, "0.00", " TWR"), sample.GridName,
                [new("Speed", Number(departure?.Flight?.SpeedKph, "0", " km/h")), new("Mass", Number(sample.MassKg / 1000, "N2", " t")),
                 new("Net thrust", Number(sample.ActiveThrustN / 1000, "N1", " kN"))]),
            "Power" => new("POWER", Number(departure?.Battery, "P0"), sample.GridName,
                [new("Charging", Number(sample.BatteryChargeMW, "N2", " MW")), new("Discharging", Number(sample.BatteryDischargeMW, "N2", " MW")),
                 new("Hydrogen", Number(sample.HydrogenFraction, "P0")), new("Oxygen", Number(sample.OxygenFraction, "P0"))]),
            "Safety" => new("SHIP SAFETY", sample.Safety.Available ? "ARMED" : "OFF", "Target 1.50 TWR",
                [new("Lift TWR", Number(sample.Flight.LiftRatio, "0.00")), new("Applied TWR", Number(sample.Safety.AppliedRatio, "0.00"))]),
            "Cargo" => CargoPage(sample, departure, dock?.Loading),
            "Mining" => MiningPage(sample.Operations.Mining, departure),
            "Docking" => DockingPage(sample.Operations.Docking),
            "Landing" => LandingPage(sample.Operations.Landing),
            "Radar" => RadarPage(sample.Terrain),
            "Traffic & terrain" => TrafficTerrainPage(sample, CockpitAlerts.GpwsEnabled, CockpitAlerts.TcasEnabled),
            "Squawk" => SquawkPage(sample, departure?.IffSquawk ?? IffCatalog.ShipSquawk(sample.GridName)),
            "TCAS" => new("TCAS", sample.Traffic?.Resolution ?? "MONITORING", sample.Traffic?.Vessel ?? "No immediate traffic conflict", []),
            "GPWS" => new("GPWS", sample.GroundWarning == ShipGroundWarning.Warning.None ? "MONITORING" : ShipGroundWarning.Label(sample.GroundWarning), null, []),
            "ATC" => AtcPage(atc?.Split('·', 2)[0].Trim(), atc?.Split('·', 2).LastOrDefault()?.Trim(), departure?.IffSquawk),
            "Turnaround" => TurnaroundReadout(),
            _ => dock?.Checklist is { Length: > 0 } checks
                ? new("PREFLIGHT", checks.Any(check => check.Blocker is not null) ? "HOLD" : "CHECKS PASS",
                    checks.FirstOrDefault(check => check.Blocker is not null)?.Blocker,
                    checks.Select(check => new InstrumentRow(check.Name, check.Reading)).ToArray())
                : DeparturePage(sample)
        };

        InstrumentPanel TurnaroundReadout()
        {
            var board = TurnaroundBoard.Read(departure, TurnaroundProfile.Read());
            return new("TURNAROUND", dock?.Stage?.Name ?? dock?.Phase ?? "STANDBY", board.Timing,
                board.Tasks.Select(line => new InstrumentRow(line, "")).ToArray(), Tone: board.Blocker is null ? "normal" : "caution");
        }
    }

    private static InstrumentPanel RadarPage(TerrainRadar.Profile? terrain)
    {
        if (terrain?.Minimum is not double minimum)
            return new("TERRAIN RADAR", "UNSCANNED", "No terrain return", []);
        return new("TERRAIN RADAR", $"{minimum:0} m", minimum < TerrainRadar.TargetClearance ? "CLIMB" : "Projected minimum clearance",
            [], Tone: minimum < TerrainRadar.TargetClearance ? "caution" : "normal", Terrain: terrain);
    }

    public static void Release(Scene scene)
    {
        if (!Cockpits.TryRemove(scene, out var active) || active.Panel is not { } lcd)
            return;
        bool alive = EntityInternalSignalsApi.Constructed(active.Cockpit);
        LcdPanelSurfaceState[]? restored = null;
        foreach (int index in active.Surfaces)
        {
            if (index == 0 && QraOverrides.ContainsKey(lcd)) continue;
            if (!Displays.TryRemove((lcd, index), out var state))
                continue;
            if (alive && lcd.GetSurfaceState(index).Equals(state.Applied))
            {
                restored ??= (LcdPanelSurfaceState[])lcd.SurfaceStates.Clone();
                restored[index] = state.Original;
            }
        }
        if (restored is not null)
            lcd.SurfaceStates = restored;
    }

    private static bool IsBlank(LcdPanelSurfaceState state) =>
        string.IsNullOrWhiteSpace(state.Text) && state.Images is not { Length: > 0 };

    internal static void WriteBase(LcdMultiPanelComponent lcd, InstrumentPanel page)
    {
        if (page.Tone == "qra") QraOverrides.TryAdd(lcd, 0);
        else QraOverrides.TryRemove(lcd, out _);
        var key = (lcd, 0);
        var current = lcd.GetSurfaceState(0);
        string text = page.Encode();
        if (Displays.TryGetValue(key, out var previous) && current.Equals(previous.Applied) && current.Text == text)
            return;
        var state = current;
        state.Content = LcdPanelContent.TextAndImage;
        state.Text = text;
        state.Images = [];
        if (!state.Font.IsValid())
            state.Font = lcd.Definition.DefaultFont;
        Displays[key] = new DisplayState(previous is not null && current.Equals(previous.Applied) ? previous.Original : current, state);
        lcd.SetSurfaceState(0, state);
    }

    internal static void ReleaseBase(LcdMultiPanelComponent lcd)
    {
        QraOverrides.TryRemove(lcd, out _);
        if (Displays.TryRemove((lcd, 0), out var state) && EntityInternalSignalsApi.Constructed(lcd.Entity) &&
            lcd.GetSurfaceState(0).Equals(state.Applied))
            lcd.SetSurfaceState(0, state.Original);
    }

    private static void ReportRender(LcdPanelSurfaceRenderComponent __instance, LcdPanelSurfaceContext surface)
    {
        if (!surface.RenderTarget.HasValue || surface.State.Text?.StartsWith("**Tarian · ", StringComparison.Ordinal) != true)
            return;
        if (Rendered.GetOrCreateValue(__instance).Add(surface.SurfaceIndex))
            Log.Write($"Tarian LCD client rendered · block {__instance.Entity.DEntity} · surface {surface.SurfaceIndex + 1} · " +
                $"mesh {surface.Definition.MeshPartName} · {surface.State.Text.Length} characters · font valid {surface.State.Font.IsValid()}");
    }

    private static void PreserveSavedContent(LcdMultiPanelComponent __instance, LcdMultiPanelObjectBuilder ob)
    {
        if (ob.SurfaceStates is not { } surfaces)
            return;
        for (int index = 0; index < surfaces.Length; index++)
            if (Displays.TryGetValue((__instance, index), out var display) && surfaces[index].Equals(display.Applied))
                surfaces[index] = display.Original;
    }

    private static InstrumentPanel CargoPage(EngineeringSnapshot sample, DepartureView? departure, CargoLoadingView? loading)
    {
        var cargo = departure?.Cargo ?? [];
        var totals = new InstrumentRow[]
        {
            new("Colony buyback est.", CargoValue(departure, cargo, line => line.BuybackValue)),
            new("Sell to Keen", CargoValue(departure, cargo, line => CommodityPricing.KeenStationPayout(line.KeenValue))),
            new("Buy from Keen", CargoValue(departure, cargo, line => line.KeenValue))
        };
        if (loading is { } job)
            return new("CARGO", job.Active ? "TRANSFER ACTIVE" : "", job.State,
                [.. totals,
                 .. job.Lines.Select(line => new InstrumentRow(line.Name, $"{line.Loaded:N2} / {line.Wanted:N2}"))], PinnedRows: 3);

        return new("CARGO", Number(sample.CargoKg / 1000, "N2", " t"), "Aboard",
            [.. totals, .. cargo.Select(line => new InstrumentRow(line.Name, line.Units.ToString("N2")))], PinnedRows: 3);
    }

    private static string CargoValue(DepartureView? departure, AboardCargo[] cargo, Func<AboardCargo, decimal?> price)
    {
        if (departure?.CargoScanComplete != true) return "SCAN INCOMPLETE";
        return PriceTotal(cargo.Select(price));
    }

    internal static string PriceTotal(IEnumerable<decimal?> prices)
    {
        var values = prices.ToArray();
        if (values.Length > 0 && values.All(value => value is null)) return "UNPRICED";
        return $"{values.Sum() ?? 0:N2} CR" + (values.Any(value => value is null) ? " partial" : "");
    }

    internal static bool IsMiningVessel(string name, string? squawk = null) =>
        ReferenceEquals(Profile(name, squawk), MinerPages);

    internal static InstrumentPanel MiningOrdersPage(MiningWorkOrder? order) =>
        new("MINING ORDER", order?.Ship ?? "NO ACTIVE ORDER", order?.Yard, MiningOrderRows(order));

    private static InstrumentRow[] MiningOrderRows(MiningWorkOrder? order) => order is null ? [] :
        [.. order.Ore.Select(ore => new InstrumentRow(ore, "")),
         .. (order.Partial ? new InstrumentRow[] { new("Some ore requirements unknown", "") } :
             order.Ore.Length == 0 ? [new("No ore shortage", "")] : [])];

    private static InstrumentPanel MiningPage(CockpitOperations.Mining? mining, DepartureView? departure)
    {
        if (mining is null) return departure?.MiningOrder is { } order ? MiningOrdersPage(order) :
            new("MINING", "SCAN UNAVAILABLE", null, []);
        string drills = mining.Drills == 0 ? "NO DRILLS" : mining.Cutting > 0 ? "CUTTING" :
            mining.Enabled > 0 ? "DRILLS READY" : "DRILLS OFF";
        var ores = (departure?.Cargo ?? []).Where(item => item.OreKg is > 0).ToArray();
        var oreRows = ores
            .OrderByDescending(item => item.OreKg).Take(3)
            .Select(item => new InstrumentRow(item.Name, $"{item.OreKg / 1000:N2} t aboard"));
        return new("MINING", drills, mining.RecentOre.Length == 0 ? null : string.Join(", ", mining.RecentOre.Take(3)),
            [new("Colony ore buyback est.", CargoValue(departure, ores, line => line.BuybackValue)),
             new("Sell to Keen", CargoValue(departure, ores, line => CommodityPricing.KeenStationPayout(line.KeenValue))),
             new("Buy from Keen", CargoValue(departure, ores, line => line.KeenValue)),
             .. (departure?.MiningOrder is { } work ? new InstrumentRow[] { new("Shipyard order", work.Ship) } : []),
             .. MiningOrderRows(departure?.MiningOrder),
             new("Session yield · colony est.", departure?.MinedBuybackValue is decimal mined ? $"{mined:N2} CR" : "—"),
             .. oreRows, new("Cutting / enabled / fitted", $"{mining.Cutting} / {mining.Enabled} / {mining.Drills}"),
             new("Total ore aboard", departure?.CargoScanComplete == true ? Number(ores.Sum(ore => ore.OreKg) / 1000, "N2", " t") : "—"),
             new("More cargo at 1.50 TWR", Number(mining.ExtraKg / 1000, "0.00", " t"))],
            Tone: mining.ExtraKg is <= 0 || mining.Fill is >= .95 ? "caution" : "normal", PinnedRows: 3);
    }

    private static InstrumentPanel DockingPage(CockpitOperations.Docking? docking)
    {
        if (docking is null) return new("DOCKING", "SCANNING", null, []);
        if (docking.Loading is { Lines.Length: > 0 } cargo)
        {
            var rows = cargo.Lines.Take(3).Select(line =>
                new InstrumentRow(line.Name, $"{line.Loaded:0.##} / {line.Wanted:0.##}")).ToList();
            if (cargo.Lines.Length > 3) rows.Add(new("More cargo lines", (cargo.Lines.Length - 3).ToString()));
            return new("DOCKING / CARGO", docking.State.ToUpperInvariant(), docking.Target,
                [new("Loading", cargo.State), .. rows]);
        }
        string closing = docking.Closing is double speed ? speed >= 0 ? $"{speed:0.0} m/s closing" :
            $"{-speed:0.0} m/s opening" : "—";
        return new("DOCKING", docking.State.ToUpperInvariant(), docking.Target,
            [new("Connector gap", Number(docking.Separation, "0.0", " m")),
             new("Relative speed", closing),
             new("Lock alignment", docking.Aligned is true ? "Within limits" : docking.Aligned is false ? "Align ports" : "—")],
            Tone: docking.Closing is > 2 && docking.Separation is < 10 ? "caution" : "normal");
    }

    private static InstrumentPanel LandingPage(CockpitOperations.Landing? landing)
    {
        if (landing is null) return new("LANDING", "NO GROUND READING", "Gravity and terrain are required", []);
        double? margin = landing.Clearance - landing.Stop;
        bool urgent = landing.CannotStop || margin is <= 0 && landing.Sink is > 0;
        string status = urgent ? "BRAKE NOW" : landing.Clearance.HasValue ? "APPROACH" : "NO TERRAIN HIT";
        string vertical = landing.Sink is double sink ? sink >= 0 ? $"{sink:0.0} m/s down" : $"{-sink:0.0} m/s up" : "—";
        return new("LANDING", status, null,
            [new("Clearance below hull", Number(landing.Clearance, "0.0", " m")),
             new("Vertical speed", vertical),
             new("Vertical stopping distance", landing.CannotStop ? "Insufficient lift" : Number(landing.Stop, "0.0", " m")),
             new("Braking margin", Number(margin, "0.0", " m"))],
            Tone: urgent ? "danger" : margin is < 10 && landing.Sink is > 0 ? "caution" : "normal");
    }

    private static InstrumentPanel DeparturePage(EngineeringSnapshot snapshot)
    {
        if (snapshot.Departure is not { } report)
            return new("FLIGHT READINESS", "HOLD", "Waiting for ship readings", [], Tone: "caution");
        return new InstrumentPanel("FLIGHT READINESS", report.Holds.Length == 0 ? "READY" : "HOLD",
            report.Holds.FirstOrDefault() ?? "Flight checks passed",
            [new("Loaded mass", Number(report.MassKg / 1000, "0.00", " t")),
             new("Available lift", report.InGravity == false ? "Zero gravity" : Number(report.Lift, "0.00", " TWR")),
             new("Battery / hydrogen", $"{Number(report.Battery * 100, "0", "%")} / {Number(report.Hydrogen * 100, "0", "%")}"),
             new("Connector", report.ConnectorLocked ? "LOCKED" : "Open"),
             new("Unfinished blocks", report.Unfinished?.ToString() ?? "—")],
            Tone: report.Holds.Length > 0 ? "caution" : "normal");
    }

    private static string Number(double? value, string format, string units = "") =>
        value is double number && double.IsFinite(number) ? number.ToString(format) + units : "—";
}

