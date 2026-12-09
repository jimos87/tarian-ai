using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.UI.HUD.Character;
using Keen.Game2.Client.UI.HUD.Cockpit;
using Keen.VRage.Core;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Platform;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;
using Keen.VRage.UI.Screens;
using SE2Core;

namespace SE2TARIAN.Game;

[FeatureDeclarations]
internal static class Hooks
{
    private sealed record World(Session Session, string? Container, string? Key);
    private static readonly MemoryTracker Memory = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "TARIAN", "Memory"),
        message => Log.Write(message));
    private static readonly HudSettings Settings = new();
    private static readonly string SettingsPath = Path.Combine(Path.GetDirectoryName(typeof(Hooks).Assembly.Location)!, "hud.json");
    private static readonly IReadOnlyDictionary<string, Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent?> NoStations =
        new Dictionary<string, Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent?>();
    private static Feature _researchUi = null!;
    private static Feature _memory = null!;
    private static Feature _iff = null!;
    private static Feature _qraLights = null!;
    private static World? _world;
    private static double _nextSample;
    private static volatile bool _stopped;
    private static int _uiStarted;
    private static int _toggleResearch;
    private static DigitalInput? _shipSafetyKey;
    private static bool _shipSafetyWasDown;
    private static DigitalInput? _speedLimitKey, _cruiseKey, _shipStartupKey, _cockpitPageKey, _gridScanKey, _flightModeKey;
    private static bool _speedLimitWasDown, _cruiseWasDown, _shipStartupWasDown, _cockpitPageWasDown, _gridScanWasDown, _flightModeWasDown;
    private static DigitalInput? _alertsKey, _cockpitResetKey;
    private static bool _cockpitResetWasDown;
    private static DigitalInput? _drillRadiusKey;
    private static bool _drillRadiusWasDown;
    private static bool _alertsWasDown;
    private static DigitalInput? _researchKey;
    private static bool _wasDown;
    private static DispatcherTimer? _timer;
    private static ResearchScreen? _screen;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScreenView, ConstructionMiningHud> MiningPanels = new();
    private static WeakReference<ScreenView>? _characterHud, _cockpitHud;
    private static string? _key;

    public static void Declare()
    {
        EngineeringTelemetry.Declare();
        ShipSafetySystem.Declare();
        InstrumentPanel.Declare();
        BaseDisplays.Declare();
        DoorAutoClose.Declare();
        FactoryProduction.Declare();
        ShipyardHighlight.Declare();
        CargoCatalogue.Declare();
        IndustrialRecipeTiming.Declare();
        ProductionBatchLog.Declare();
        ProductionResearch.Declare();
        GroundTrialMonitor.Declare();
        StorageTrialMonitor.Declare();
        HandToolResearch.Declare();
        DrillResearch.Declare();
        DrillResearch.DeclareBackpackLog();
        BackpackResearch.Declare();
        RenewableResearch.Declare();
        GasGeneratorResearch.Declare();
        SkillTrainingMonitor.Declare();
        VanillaJourney.Declare();
        StarterSettlement.Declare();
        ColonyManagement.Declare();
        _memory = Feature.Define("TARIAN Research Records", _ => { });
        _iff = Feature.Define("TARIAN IFF Registry and Traffic", _ => { });
        _qraLights = Feature.Define("TARIAN QRA Emergency Lights", _ => { });
        _researchUi = Feature.Define("TARIAN Research Console", feature =>
            feature.Postfix(typeof(InputDeviceManager), nameof(InputDeviceManager.ProcessInput),
                typeof(Hooks), nameof(InputPostfix), args: [typeof(IInputProcessor)]));
        Feature.Define("TARIAN Construction HUD", feature =>
        {
            feature.Postfix(typeof(CharacterHUDScreen), ".ctor", typeof(Hooks), nameof(RememberHud), args: Type.EmptyTypes);
            feature.Postfix(typeof(CockpitHUDScreen), ".ctor", typeof(Hooks), nameof(RememberHud), args: Type.EmptyTypes);
        });
    }

    private static void RememberHud(ScreenView __instance)
    {
        var reference = new WeakReference<ScreenView>(__instance);
        if (__instance is CharacterHUDScreen)
            _characterHud = reference;
        else
            _cockpitHud = reference;
    }

    public static void Tick()
    {
        var client = _stopped ? null : Sessions.Client;
        var server = _stopped ? null : Sessions.Server;
        var container = _memory?.Run(() => client is null ? null : MemoryIdentity.Read(server), null);
        if (server is null && Volatile.Read(ref _world) is not null)
        {
            QraControl.Tick(null);
            _iff.Run(IffService.Flush);
            Volatile.Write(ref _world, null);
        }
        EngineeringTelemetry.SetSessions(client, server, container);
        if (!_stopped && Application.Current is not null && Interlocked.Exchange(ref _uiStarted, 1) == 0)
            Dispatcher.UIThread.Post(() => _researchUi.Run(StartUi));
    }

    internal static void SampleResearch(Session session, string? container, double time) => _memory.Run(() =>
    {
        var world = Volatile.Read(ref _world);
        bool changed = world?.Session != session || world.Container != container;
        if (!changed && time < _nextSample)
            return;
        _nextSample = time + 1;
        if (changed || world?.Key is null)
        {
            world = new World(session, container, MemoryIdentity.Compose(container));
            Volatile.Write(ref _world, world);
            if (changed || world.Key is not null)
                Log.Write(world.Key is null ? "Diagnostics: waiting for a saved local world." : "Diagnostics: saved local world detected.");
        }
        if (world.Key is not { } key)
            return;
        VanillaJourney.Tick(session, key);
        StarterSettlement.Tick(session, key, time);
        ColonyManagement.Tick(session, key, time);
        SkillTrainingMonitor.Tick(session, key);
        ProductionResearch.Tick(session, key);
        FactoryProduction.Tick(session, key, time);
        ShipValuation.Tick(session, key);
        CargoLoading.Tick(session, key, time);
        CargoCatalogue.Tick(session);
        QraControl.Tick(key);
        _iff.Run(() => IffService.Tick(session, key, EngineeringTelemetry.ReadControlledGrid(Sessions.Client)));
        _qraLights.Run(() => QraLights.Tick(session, key, time));
        BaseDisplays.Tick(session, key, time);
        DoorAutoClose.Tick(session, key, time);
        GroundTrialMonitor.RefreshSkillRewards(session, key);
        HandToolResearch.Tick(session, key);
        DrillResearch.Tick(session, key);
        BackpackResearch.Tick(session, key);
        RenewableResearch.Tick(session, key);
        GasGeneratorResearch.Tick(session, key);
        StorageTrialMonitor.Tick(session, key, NoStations, false, []);
    });

    private static void InputPostfix(InputDeviceManager __instance)
    {
        if (_stopped)
            return;
        bool editingCharacter = Volatile.Read(ref _screen) is { } screen &&
            (screen.IdentityOpen || screen.TerminalTextEntry);
        var input = _researchKey ??= PluginKeys.Get("journal", "Keyboard::Numpad9");
        bool down = __instance.GetDefaultDevice(input.Id.GenericClass)?.GetDigitalState(input.Id) == true;
        if (!editingCharacter && down && !_wasDown && Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.IsActive)
            Interlocked.Exchange(ref _toggleResearch, 1);
        _wasDown = down;
        var safetyKey = _shipSafetyKey ??= PluginKeys.Get("ship-safety", "Keyboard::Numpad7");
        bool safetyDown = __instance.GetDefaultDevice(safetyKey.Id.GenericClass)?.GetDigitalState(safetyKey.Id) == true;
        if (!editingCharacter && safetyDown && !_shipSafetyWasDown && Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.IsActive)
            ShipSafetySystem.Toggle();
        _shipSafetyWasDown = safetyDown;

        ToggleFlightControl(_speedLimitKey ??= PluginKeys.Get("speed-limiter", "Keyboard::Numpad4"),
            ref _speedLimitWasDown, ShipSafetySystem.ToggleSpeedLimit);
        ToggleFlightControl(_cruiseKey ??= PluginKeys.Get("cruise", "Keyboard::Numpad6"),
            ref _cruiseWasDown, ShipSafetySystem.ToggleCruise);
        ToggleFlightControl(_shipStartupKey ??= PluginKeys.Get("ship-startup", "Keyboard::Numpad5"),
            ref _shipStartupWasDown, EngineeringTelemetry.RequestStartup);
        ToggleFlightControl(_cockpitPageKey ??= PluginKeys.Get("cockpit-page", "Keyboard::Numpad3"),
            ref _cockpitPageWasDown, EngineeringTelemetry.CycleCockpitPage);
        ToggleFlightControl(_cockpitResetKey ??= PluginKeys.Get("cockpit-reset", "Keyboard::F8"),
            ref _cockpitResetWasDown, () => EngineeringTelemetry.ResetCockpitDisplays());
        ToggleFlightControl(_gridScanKey ??= PluginKeys.Get("grid-scan", "Keyboard::Numpad2"),
            ref _gridScanWasDown, EngineeringTelemetry.RequestGridScan);
        ToggleFlightControl(_drillRadiusKey ??= PluginKeys.Get("drill-radius", "Keyboard::Numpad8"),
            ref _drillRadiusWasDown, DrillRadiusOverlay.Toggle);
        ToggleFlightControl(_flightModeKey ??= PluginKeys.Get("flight-mode", "Keyboard::Numpad1"),
            ref _flightModeWasDown, ShipSafetySystem.CycleFlightMode);
        ToggleFlightControl(_alertsKey ??= PluginKeys.Get("cockpit-alerts", "Keyboard::Numpad0"),
            ref _alertsWasDown, CockpitAlerts.ToggleBoth);

        void ToggleFlightControl(DigitalInput key, ref bool wasDown, Action toggle)
        {
            bool pressed = __instance.GetDefaultDevice(key.Id.GenericClass)?.GetDigitalState(key.Id) == true;
            if (!editingCharacter && pressed && !wasDown && Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.IsActive)
                toggle();
            wasDown = pressed;
        }
    }

    private static CompanionBridge? _companion;

    private static void StartUi()
    {
        if (_stopped)
            return;
        _companion = new CompanionBridge(() => Volatile.Read(ref _world) is { } world && EngineeringTelemetry.IsCurrentServer(world.Session) ? world.Key : null);
        _companion.Start();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => _researchUi.Run(UpdateUi);
        _timer.Start();
    }

    private static bool _offeredOrientation;

    private static void UpdateUi()
    {
        var client = Sessions.Client;
        var world = Volatile.Read(ref _world);
        string? key = world is not null && EngineeringTelemetry.IsCurrentServer(world.Session) ? world.Key : null;
        CockpitVoice.Update(EngineeringTelemetry.ReadControlledGrid(client), EngineeringTelemetry.Read(client), key);
        if (key != _key)
        {
            _key = key;
            _offeredOrientation = false;
            _screen?.Terminate();
        }
        _memory.Run(() =>
        {
            Memory.Update(key, null, [], training: SkillTrainingMonitor.Pending(key), industry: FactoryProduction.Pending(key));
            if (key is null || Memory.Findings is not { } findings)
                return;
            FactoryProduction.SetSaved(key, Memory.Industry);
            ResearchMonitor.SetRegistry(key, Memory.Assets);
            GroundTrialMonitor.SetFindings(key, findings);
            SkillTrainingMonitor.SetSaved(key, Memory.Training, findings);
        });
        CompletionNotifications.Show(client, world?.Session, key);
        bool toggleResearch = Interlocked.Exchange(ref _toggleResearch, 0) != 0;
        if (key is not null && _screen is null && !_offeredOrientation &&
            Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.IsActive)
        {
            _offeredOrientation = true;
            if (!TurnaroundProfile.Read().OrientationAccepted)
            {
                toggleResearch = false;
                OpenResearch(key);
            }
        }
        if (toggleResearch)
        {
            if (_screen is { } open)
                open.Terminate();
            else if (key is not null)
                OpenResearch(key);
        }
        if (_screen is { } screen)
        {
            Settings.Reload(SettingsPath, message => Log.Write(message));
            screen.Update(Memory.Training, Memory.StorageStatus, Settings.ReducedMotion);
            var engineering = EngineeringTelemetry.Read(client);
            screen.UpdateTurnaround(EngineeringTelemetry.ReadDeparture(client));
            screen.UpdateJourney(VanillaJourney.Read(key));
            screen.UpdateColony(ColonyManagement.Read(key));
            screen.UpdateDisplays(engineering);
            screen.UpdateCertification();
            if (key is not null)
            {
                screen.UpdateIndustry(FactoryProduction.Read(key));
                screen.UpdateBases(BaseDisplays.ReadMenu(key));
            }
        }
        BaseDisplays.ShowOnMenu(_screen is not null || CompanionBridge.IsActive);
        UpdateMiningHud(_screen is null && key is not null ? FactoryProduction.Read(key)?.MiningTargets : null);
    }

    private static ScreenManager? GetScreenManager()
    {
        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        return window is null ? null : AccessTools.Field(window.GetType(), "_screenManager")?.GetValue(window) as ScreenManager;
    }

    private static void UpdateMiningHud(string[]? targets)
    {
        if (!ConstructionMiningHud.IncludesDelivery(targets))
            targets = null;
        UpdatePanel(_characterHud);
        UpdatePanel(_cockpitHud);

        void UpdatePanel(WeakReference<ScreenView>? reference)
        {
            if (reference is null || !reference.TryGetTarget(out var screen))
                return;
            if (MiningPanels.TryGetValue(screen, out var panel))
            {
                panel.UpdateTargets(targets);
                return;
            }
            if (targets is not { Length: > 0 } || screen.Content is not Control content)
                return;

            var root = content as Grid;
            if (root is null)
            {
                root = new Grid();
                screen.Content = root;
                root.Children.Add(content);
            }
            panel = new ConstructionMiningHud { ZIndex = 100 };
            Grid.SetColumnSpan(panel, Math.Max(1, root.ColumnDefinitions.Count));
            Grid.SetRowSpan(panel, Math.Max(1, root.RowDefinitions.Count));
            panel.UpdateTargets(targets);
            root.Children.Add(panel);
            MiningPanels.Add(screen, panel);
            Log.Write($"Construction ore panel attached to {screen.GetType().Name}.");
        }
    }

    private static void OpenResearch(string key)
    {
        if (GetScreenManager() is not { } manager)
        {
            Log.Write("Research console could not find the game's screen manager.");
            return;
        }
        var model = new ResearchScreen.Model(key, action =>
        {
            if (_key == key)
                SkillTrainingMonitor.Act(key, action);
        }, command =>
        {
            if (_key == key)
                FactoryProduction.Submit(key, command);
        });
        var screen = (ResearchScreen)manager.CreateAdvancedScreen(typeof(ResearchScreen), model, ScreenLayer.Top);
        screen.OnDisposed += _ => { if (ReferenceEquals(_screen, screen)) _screen = null; };
        _screen = screen;
        Log.Write("Diagnostics: research screen opened.");
        screen.Open(waitForResources: false);
    }

    public static void Stop()
    {
        _stopped = true;
        EngineeringTelemetry.SetSessions(null, null);
        Dispatcher.UIThread.Post(() =>
        {
            _timer?.Stop();
            _companion?.Dispose();
            CockpitVoice.Stop();
            _screen?.Terminate();
            UpdateMiningHud(null);
        });
    }
}




