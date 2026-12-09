using System.Globalization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

using Keen.VRage.UI.Screens;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal sealed partial class ResearchScreen : ScreenView
{
	internal sealed class Model(string worldKey, Action<string> dispatch, Action<FactoryProduction.Command> factory) : ScreenViewModel
	{
		public string WorldKey { get; } = worldKey;

		public Action<string> Dispatch { get; } = dispatch;

		public Action<FactoryProduction.Command> Factory { get; } = factory;

	}

	private static readonly IBrush Midnight = Paint("#071116");

	private static readonly IBrush Panel = Paint("#14252D");

	private static readonly IBrush Active = Paint("#213837");

	private static readonly IBrush Line = Paint("#485753");

	private static readonly IBrush White = Paint("#E0E7EB");

	private static readonly IBrush Ice = Paint("#A8B8B6");

	private static readonly IBrush Cyan = Paint("#8ACBA0");

    private static readonly IBrush Chassis = Paint("#0B1922");
    private static readonly IBrush Brass = Paint("#D8B74C");
    private static readonly FontFamily InstrumentFont = new("Consolas");

	private readonly TextBlock _qualifications = Text("", 14, Ice);

	private readonly StackPanel _groups = new StackPanel
	{
		Spacing = 5.0
	};

	private readonly StackPanel _list = new StackPanel
	{
		Spacing = 5.0
	};

	private readonly StackPanel _detail = new StackPanel
	{
		Spacing = 9.0
	};

	private readonly StackPanel _queue = new StackPanel
	{
		Spacing = 8.0
	};

	private readonly TextBlock _groupTitle = Text("", 25, White, bold: true);

	private readonly TextBox _search = new TextBox
	{
		Watermark = "Find a skill",
		Foreground = White,
		Background = Midnight
	};

	private readonly TextBlock _status = Text("", 13, Ice);

	private readonly TextBlock _activeTitle = Text("", 19, White, bold: true);

	private readonly TextBlock _activeTime = Text("", 14, Ice);
    private readonly TextBlock _queueTime = Text("", 13, Ice);
    private static readonly IBrush QueueAmber = Paint("#FFB547");

	private readonly ProgressBar _bar = new ProgressBar
	{
		Minimum = 0.0,
		Maximum = 1.0,
		Height = 9.0,
		Foreground = Cyan,
		Background = Active
	};

	private readonly Button _pause;

	private readonly Action<string> _dispatch;

	private readonly string _worldKey;

	private readonly DispatcherTimer _animation;

	private readonly TranslateTransform _slide = new TranslateTransform();

	private readonly FactoryPanel _industry;

	private long _started;

	private double _from;

	private double _to;

	private double _shown;

	private TrainingState? _state;

	private string _group = "Propulsion";

	private string _selected = "thrust";

	private bool _reduced;

	private readonly TurnaroundGamePanel _turnaround = new TurnaroundGamePanel();

	private volatile bool _identityOpen;

	private DepartureView? _departure;

	internal bool TurnaroundOpen { get; private set; }

	internal bool IdentityOpen => _identityOpen;

	internal void UpdateTurnaround(DepartureView? report)
	{
		_departure = report;
        _vesselCallsign.Text = report?.Ship ?? "No monitored vessel";
        _vesselTelemetry.Text = report is null ? "AWAITING COCKPIT TELEMETRY" :
            $"MASS {report.MassKg:N0} KG\nBATTERY {Percent(report.Battery)}\nHYDROGEN {Percent(report.Hydrogen)}";
        _vesselBerth.Text = report?.Turnaround?.Berth ?? (report?.Secured == true ? "VESSEL SECURED" : "NO ACTIVE BERTH");
        _flightTelemetry.Text = report is null ? "Sit in an active cockpit for flight data." :
            $"{report.Ship}\nLift TWR {report.Lift:0.00}  ·  Target {report.LiftTarget:0.00}\n{_vesselTelemetry.Text}";
        static string Percent(double? value) => value is double number ? $"{number:P0}" : "—";
        if (_operationsOpen && _operationsProfile is { } profile)
        {
            var board = TurnaroundBoard.Read(report, profile);
            var dossier = profile.Identity;
            string character = string.IsNullOrWhiteSpace(dossier?.Character) ? "No character recorded" : dossier.Character;
            var text = string.Join(Environment.NewLine + Environment.NewLine,
                new[] { $"{character} · {profile.Faction}", board.Heading, board.Timing, profile.MissionNotes }
                    .Concat(board.Tasks).Where(line => !string.IsNullOrWhiteSpace(line)).Distinct());
            if (_operationsReadout.Text != text) _operationsReadout.Text = text;
        }
		if (TurnaroundOpen)
		{
			_turnaround.Refresh(report);
		}
	}

    private readonly TextBlock _journeyPhase = Text("", 21, Cyan, true);
    private readonly TextBlock _journeyGuidance = Text("", 16, White);
    private readonly TextBlock _journeyObjectives = Text("", 14, Ice);
    private readonly TextBlock _journeySettlement = Text("", 15, Ice);

    internal void UpdateJourney(JourneyView? journey)
    {
        _journeySettlement.Text = StarterSettlement.Read(_worldKey);
        _journeySettlement.IsVisible = _journeySettlement.Text is not null;
        _journeyPhase.Text = journey?.Phase ?? "No vanilla mission data";
        _journeyGuidance.Text = journey?.Guidance ?? "Load a local world with Keen objectives.";
        _journeyObjectives.Text = journey is { ActiveObjectives.Length: > 0 }
            ? "Active objective IDs" + Environment.NewLine + string.Join(Environment.NewLine, journey.ActiveObjectives)
            : "No visible active objectives reported.";
    }

    private readonly TextBlock _operationsReadout = Text("", 15, Ice);
    private readonly TextBlock _vesselCallsign = Text("", 28, White, true);
    private readonly TextBlock _vesselTelemetry = InstrumentLabel("", 15, Cyan);
    private readonly TextBlock _vesselBerth = InstrumentLabel("", 15, Brass);
    private readonly TextBlock _flightTelemetry = InstrumentLabel("", 17, Cyan);
    private volatile bool _terminalTextEntry;
    internal bool TerminalTextEntry => _terminalTextEntry;
    private TurnaroundProfile? _operationsProfile;
    private bool _operationsOpen;

    private readonly TextBlock _displayReadout = Text("", 17, White);
    private string _displayView = "Flight";
    private bool _monitorOpen;
    private bool _flightMonitorOpen;
    private readonly TextBlock _monitorVessel = Text("Awaiting cockpit telemetry", 23, White, true);
    private readonly TextBlock _monitorMotion = InstrumentLabel("", 18, Cyan);
    private readonly TextBlock _monitorAttitude = InstrumentLabel("", 16, White);
    private readonly TextBlock _monitorSystems = InstrumentLabel("", 16, White);
    private readonly TextBlock _monitorAlerts = Text("", 16, Ice);
    private const int SkillsPerPage = 8;
    private int _skillPage;
    private readonly TextBlock _skillPageStatus = Text("", 13, Ice);
    private Button? _previousSkills, _nextSkills;

    public ResearchScreen()
    {
        var model = (Model)DataContext!;
        _dispatch = model.Dispatch;
        _worldKey = model.WorldKey;
        SkipResourcePinning = true;

        var close = Button("Close ×", Terminate);
        DockPanel.SetDock(close, Dock.Right);
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { new Border { Width = 147, Height = 44, Child = TerminalArtwork("Tarian.Shield.rgba", 512, 172, Stretch.Uniform, transparent: true) }, new StackPanel { Children =
            {
                InstrumentLabel("REPUBLIC SYSTEMS", 12, Brass),
                InstrumentLabel("LIVING COLONIES", 13, White),
                InstrumentLabel($"BUILD {typeof(ResearchScreen).Module.ModuleVersionId:N}"[..14], 11, Ice)
            } } } };
        var header = new Border
        {
            Background = Midnight, BorderBrush = Line, BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 2), Margin = new Thickness(0, 0, 0, 8),
            Child = new DockPanel { Children = { close, brand } }
        };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);

        foreach (string group in SkillTree.Catalog.Select(skill => skill.Group).Distinct())
        {
            var groupButton = TerminalKey(group, () => SelectGroup(group), true);
            groupButton.Tag = group;
            groupButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            groupButton.HorizontalContentAlignment = HorizontalAlignment.Left;
            _groups.Children.Add(groupButton);
        }
        _search.FontSize = 15;
        _search.TextChanged += (_, _) => { _skillPage = 0; RefreshCatalogue(); };
        _search.GotFocus += (_, _) => _terminalTextEntry = true;
        _search.LostFocus += (_, _) => _terminalTextEntry = false;
        var catalogueHeader = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 10), Children =
        {
            _groupTitle, _search,
            Text("Green ranks are trained · Amber ranks are queued · + queues the next rank", 13, Ice)
        } };
        DockPanel.SetDock(catalogueHeader, Dock.Top);
        _previousSkills = TerminalKey("Previous", () => { _skillPage--; RefreshCatalogue(); }, true);
        _nextSkills = TerminalKey("Next", () => { _skillPage++; RefreshCatalogue(); }, true);
        var skillPages = new WrapPanel { Margin = new Thickness(0, 8, 0, 0),
            Children = { _previousSkills, _nextSkills, _skillPageStatus } };
        DockPanel.SetDock(skillPages, Dock.Bottom);
        var catalogue = Card(new DockPanel { Children = { catalogueHeader, skillPages, _list } });
        var info = Card(new ScrollViewer { Content = _detail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        catalogue.RenderTransform = _slide;

        _pause = Button("Pause", () => _dispatch("pause"));
        var activeRow = new DockPanel { Children = { _pause, _activeTitle } };
        DockPanel.SetDock(_pause, Dock.Right);
        var queueHeader = new StackPanel { Spacing = 7, Margin = new Thickness(0, 0, 0, 12), Children =
        {
            Text("Training queue", 23, White, true), activeRow, _bar, _activeTime, _queueTime
        } };
        DockPanel.SetDock(queueHeader, Dock.Top);
        var plan = new ComboBox { PlaceholderText = "Queue a skill plan", ItemsSource = SkillTree.Plans.Keys.ToArray() };
        plan.SelectionChanged += (_, _) =>
        {
            if (plan.SelectedItem is not string name) return;
            _dispatch(name);
            plan.SelectedIndex = -1;
        };
        var queueFooter = new StackPanel { Spacing = 5, Children = { plan, TerminalKey("Clear queue", () => _dispatch("clear"), true) } };
        DockPanel.SetDock(queueFooter, Dock.Bottom);
        var queue = Card(new DockPanel { Children =
        {
            queueHeader, queueFooter, new ScrollViewer { Content = _queue, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        } });

        var training = new Grid { ColumnDefinitions = new ColumnDefinitions("145,8,1.15*,8,1*,8,300") };
        Grid.SetColumn(catalogue, 2);
        Grid.SetColumn(info, 4);
        Grid.SetColumn(queue, 6);
        training.Children.Add(Card(_groups));
        training.Children.Add(catalogue);
        training.Children.Add(info);
        training.Children.Add(queue);

        var idCard = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var credentials = new ScrollViewer { Content = Card(new StackPanel { Spacing = 14, Children =
        {
            Text("Pilot licences", 25, White, true), _careerName, _licenceReadout,
            Text("Qualifications", 17, Cyan, true), _qualifications
        } }) };
        var profilePage = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*") };
        profilePage.Children.Add(idCard);
        credentials.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(credentials, 1);
        profilePage.Children.Add(credentials);

        var profileButton = TerminalKey("ID & licences", () => { }, true);
        var trainingButton = TerminalKey("Skills & training", () => { }, true);
        profileButton.Click += (_, _) => ShowCharacterWorkspace(false);
        trainingButton.Click += (_, _) => ShowCharacterWorkspace(true);
        var characterTabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12), Children = { profileButton, trainingButton } };
        DockPanel.SetDock(characterTabs, Dock.Top);
        var identity = new DockPanel { Children = { characterTabs, new Grid { Children = { profilePage, training } } } };

        void ShowCharacterWorkspace(bool showTraining)
        {
            profilePage.IsVisible = !showTraining;
            training.IsVisible = showTraining;
            profileButton.BorderBrush = showTraining ? Line : Cyan;
            trainingButton.BorderBrush = showTraining ? Cyan : Line;
            _identityOpen = !showTraining && _characterEditing;
        }

        _industry = new FactoryPanel(model.Factory);
        var flightSettings = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2.5*,12,*"),
            Children =
            {
                CreateFlightControls(),
                CardAt(new StackPanel { Spacing = 12, Children =
                { InstrumentLabel("LIVE FLIGHT INSTRUMENTS", 18, Brass), _flightTelemetry } }, 2)
            }
        };
        var certificate = new StackPanel { Spacing = 12, Children =
        {
            Text("Certification", 24, White, true),
            Text("Record during normal flying or run a dedicated seven-minute test. Continuous recording saves one minute at a time for comparable loads and conditions. Both modes pause at berth.", 15, Ice),
            new WrapPanel { Children =
            {
                Button("Start continuous recording", () => FlightCertification.Request(_worldKey, FlightCertification.Command.StartContinuous)),
                Button("Start seven-minute test", () => FlightCertification.Request(_worldKey, FlightCertification.Command.StartTest)),
                Button("Stop recording", () => FlightCertification.Request(_worldKey, FlightCertification.Command.Stop)),
                Button("Export text report", () => FlightCertification.Request(_worldKey, FlightCertification.Command.Export))
            } },
            _certificationReadout
        } };
        var certificateView = new ScrollViewer { IsVisible = false, Content = certificate,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var flightTabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), Children =
        {
            TerminalKey("Flight controls", () => { flightSettings.IsVisible = true; certificateView.IsVisible = false; }, true),
            TerminalKey("Certification", () => { flightSettings.IsVisible = false; certificateView.IsVisible = true; UpdateCertification(); }, true)
        } };
        DockPanel.SetDock(flightTabs, Dock.Top);
        var flight = Workspace("Flight systems", "Speed caps, cockpit alerts and flight certification",
            new DockPanel { Children = { flightTabs, new Grid { Children = { flightSettings, certificateView } } } }, scroll: false);
        Action? openIff = null;
        var turnaround = Workspace("Tarian Flight Ops", "Berth operations and departure profiles", new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*"),
            Children = { CardAt(new StackPanel { Spacing = 8, Children = { TerminalKey("IFF & Traffic", () => openIff?.Invoke()), CreateTurnaroundControls() } }, 0), CardAt(_turnaround, 2) }
        });
        idCard.Content = CreateCharacterIdCard();
        ShowCharacterWorkspace(!string.IsNullOrWhiteSpace(TurnaroundProfile.Read().Identity?.Character));
        var monitor = Workspace("Displays", "Readout routing and LCD preview", CreateDisplayControls());
        var flightMonitor = Workspace("Flight Monitor", "Live cockpit telemetry", CreateFlightMonitor(), scroll: false);
        var operations = new ContentControl();
        var guide = new ContentControl();
        var characterPage = Workspace("Character & skills", "Personnel record and training queue", identity, scroll: false);
        var industryPage = Workspace("Industry", "Production orders and base logistics", _industry, scroll: false);
        var shipValue = Workspace("Ship valuation", "Docked grid appraisal at Keen trade prices", CreateShipValuation());
        var tags = Workspace("Tag reference", "Search block and grid tags", CreateTagReference(), scroll: false);
        var squawk = Workspace("IFF & Traffic", "Ship transponder and nearby contacts", CreateIffWorkspace());
        var iffReference = Workspace("Squawk reference", "Vessel type, size, faction and emergency codes", CreateIffReference(), scroll: false);
        var (colony, wallet, map) = CreateColonyTerminal();
        var journey = Workspace("Vanilla Journey", "Current objective and Tarian guidance", new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*"),
            Children =
            {
                CardAt(new StackPanel { Spacing = 12, Children =
                { InstrumentLabel("CURRENT OBJECTIVE", 19, Brass), _journeyPhase, _journeyGuidance } }, 0),
                CardAt(new StackPanel { Spacing = 12, Children =
                { InstrumentLabel("MISSION RECORD", 19, Brass), _journeyObjectives, _journeySettlement } }, 2)
            }
        });
        (string Section, string Name, Control View)[] pages =
        [
            ("STAT", "Operations desk", operations), ("STAT", "Character & skills", characterPage),
            ("STAT", "Tarian Flight Ops", turnaround), ("STAT", "Flight Monitor", flightMonitor), ("STAT", "Flight systems", flight),
            ("DATA", "Vanilla Journey", journey), ("DATA", "Industry", industryPage), ("DATA", "Ship valuation", shipValue),
            ("DATA", "Tag reference", tags), ("DATA", "Tarian guide", guide),
            ("MAP", "IFF & Traffic", squawk), ("MAP", "Squawk reference", iffReference), ("MAP", "Facility locations", map), ("MAP", "Displays", monitor),
            ("COLONY", "Settlement overview", colony), ("WALLET", "Accounts & market", wallet)
        ];
        var sectionKeys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var nav = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var views = new Grid();
        var buttons = new List<Button>();
        var sections = new Dictionary<string, Button>();
        var lastPage = new Dictionary<string, Control>();
        foreach (var section in new[] { "STAT", "DATA", "MAP", "COLONY", "WALLET" })
        {
            lastPage[section] = pages.First(page => page.Section == section).View;
            var key = TerminalKey(section, () => Open(lastPage[section]));
            sections.Add(section, key);
            sectionKeys.Children.Add(key);
        }
        ((DockPanel)header.Child!).Children.Insert(1, sectionKeys);
        DockPanel.SetDock(brand, Dock.Left);
        foreach (var (_, name, view) in pages)
        {
            views.Children.Add(view);
            var tab = TerminalKey(name, () => Open(view), secondary: true);
            buttons.Add(tab);
            nav.Children.Add(tab);
        }
        var vesselPlate = TerminalArtwork("Tarian.Workspace.VesselPlotter.rgba", 768, 432, Stretch.Uniform);
        vesselPlate.Height = 270;
        operations.Content = Workspace("Operations desk", "Crew, ship and berth status", new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.3*,12,*"),
            Children =
            {
                CardAt(new StackPanel { Spacing = 9, Children =
                {
                    InstrumentLabel("VESSEL MONITOR", 15, Brass), _vesselCallsign, vesselPlate,
                    _vesselTelemetry, _vesselBerth
                } }, 0),
                CardAt(new StackPanel { Spacing = 8, Children =
                {
                    InstrumentLabel("CURRENT OPERATIONS", 19, Brass), _operationsReadout,
                    WorkspaceAction("Open flight operations", () => Open(turnaround)),
                    WorkspaceAction("Open Flight Monitor", () => Open(flightMonitor)),
                    WorkspaceAction("Check colony requests", () => Open(colony)),
                    WorkspaceAction("View vanilla objectives", () => Open(journey)),
                    WorkspaceAction("Review engineer record", () => { ShowCharacterWorkspace(false); Open(characterPage); })
                } }, 2)
            }
        });
        guide.Content = Workspace("Tarian guide", "Engineer orientation", CreateOrientation(() => { ShowCharacterWorkspace(false); Open(characterPage); }));
        DockPanel.SetDock(nav, Dock.Top);
        var content = new DockPanel { Children = { nav, views } };
        var frame = Card(new DockPanel { Children = { header, _status, content } });
        frame.Background = Chassis;
        frame.Width = 1460;
        frame.Height = 820;
        frame.Padding = new Thickness(22);
        var pointer = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 1,1 L 1,20 L 6,15 L 10,23 L 14,21 L 10,13 L 18,13 Z"),
            Width = 21, Height = 26, Fill = White, Stroke = Midnight,
            StrokeThickness = 2, IsVisible = false
        };
        var pointerLayer = new Canvas { IsHitTestVisible = false, ZIndex = 100, Children = { pointer } };
        var surface = new Grid
        {
            Background = Paint("#C0071116"),
            Cursor = new Cursor(StandardCursorType.None),
            Children = { new Viewbox { Child = frame, Stretch = Stretch.Uniform, Margin = new Thickness(16) }, pointerLayer }
        };
        void FollowPointer(object? sender, PointerEventArgs args)
        {
            var position = args.GetPosition(pointerLayer);
            Canvas.SetLeft(pointer, position.X);
            Canvas.SetTop(pointer, position.Y);
            pointer.IsVisible = true;
        }
        surface.AddHandler(PointerMovedEvent, FollowPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        surface.AddHandler(PointerPressedEvent, FollowPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        surface.PointerEntered += FollowPointer;
        surface.PointerExited += (_, _) => pointer.IsVisible = false;
        Content = surface;
        _animation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animation.Tick += (_, _) => Animate();
        OnDisposed += _ =>
        {
            _animation.Stop();
            _turnaround.ClearLogo();
            TurnaroundOpen = _identityOpen = _monitorOpen = _flightMonitorOpen = false;
            DisplayRouting.SetMenu(null);
        };
        openIff = () => Open(squawk);
        SelectGroup(_group);
        Open(TurnaroundProfile.Read().OrientationAccepted ? operations : guide);



        void Open(Control view)
        {
            bool openingIndustry = view == industryPage && !industryPage.IsVisible;
            if (view == characterPage) _refreshIdCard?.Invoke();

            string selectedSection = pages.First(page => page.View == view).Section;
            lastPage[selectedSection] = view;
            foreach (var (section, key) in sections)
                SetTerminalKey(key, section == selectedSection);
            for (int i = 0; i < pages.Length; i++)
            {
                bool selected = view == pages[i].View;
                pages[i].View.IsVisible = selected;
                buttons[i].IsVisible = pages[i].Section == selectedSection;
                SetTerminalKey(buttons[i], selected);
            }
            _operationsOpen = view == operations;
            if (_operationsOpen)
            {
                _operationsProfile = TurnaroundProfile.Read();
                UpdateTurnaround(_departure);
            }
            TurnaroundOpen = view == turnaround;
            _identityOpen = view == characterPage && profilePage.IsVisible && _characterEditing;
            _monitorOpen = view == monitor;
            _flightMonitorOpen = view == flightMonitor;
            DisplayRouting.SetMenu(_monitorOpen ? _displayView : null);
            if (openingIndustry) FactoryProduction.RequestDiscovery();
        }
    }

    private Control Workspace(string title, string subtitle, Control body, bool scroll = true)
    {
        string? artworkName = title switch
        {
            "Operations desk" => "Operations",
            "Vanilla Journey" => "Journey",
            "Character & skills" => "Character",
            "Tarian Flight Ops" => "Port",
            "Industry" or "Ship valuation" => "Industry",
            "Flight systems" or "Flight Monitor" => "Flight",
            "Displays" => "Displays",
            "Tag reference" or "IFF & Traffic" or "Squawk reference" => "Tags",
            "Tarian guide" => "Guide",
            "Wallet" or "Settlement map" => null,
            _ => throw new ArgumentException("Unknown Tarian workspace", nameof(title))
        };
        var heading = new Grid { Height = 54, ClipToBounds = true, Background = Midnight,
            Margin = new Thickness(0, 0, 0, 8) };
        if (artworkName is not null && ReadWorkspaceBanner($"Tarian.Workspace.{artworkName}.rgba", 480, 160) is { } artwork)
        {
            heading.Children.Add(new Image { Source = artwork, Stretch = Stretch.UniformToFill, Width = 560,
                HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false });
            OnDisposed += _ => artwork.Dispose();
        }
        heading.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Background = Midnight,
            Padding = new Thickness(13, 4), Child = new StackPanel
            {
                MinWidth = 475, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children =
                {
                    InstrumentLabel(title.ToUpperInvariant(), 19, QueueAmber),
                    Text(subtitle, 13, Ice)
                }
            }
        });
        DockPanel.SetDock(heading, Dock.Top);
        if (scroll) body.VerticalAlignment = VerticalAlignment.Top;
        return new DockPanel { Children = { heading, scroll ? new ScrollViewer
            { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } : body } };
    }

    private static Button WorkspaceAction(string title, Action activate)
    {
        var button = Button(Text(title, 16, White, true), activate);
        button.Padding = new Thickness(10, 6);
        button.MinHeight = 40;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    internal static Avalonia.Media.Imaging.WriteableBitmap? ReadWorkspaceBanner(string resource, int width, int height, bool transparent = false)
    {
        using var stream = typeof(ResearchScreen).Assembly.GetManifestResourceStream(resource);
        var pixels = new byte[width * height * 4];
        if (stream?.Length != pixels.Length) return null;
        stream.ReadExactly(pixels);
        var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
            Avalonia.Platform.PixelFormat.Rgba8888, transparent ? Avalonia.Platform.AlphaFormat.Unpremul : Avalonia.Platform.AlphaFormat.Opaque);
        using var framebuffer = bitmap.Lock();
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, framebuffer.Address, pixels.Length);
        return bitmap;
    }

    private Control CreateShipValuation()
    {
        var report = Text("", 17, White);
        Guid? quote = null;
        Button? confirm = null;
        void ShowSale(ShipValuation.SaleResult result) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            report.Text = result.Message;
            quote = result.Quote;
            confirm!.IsEnabled = quote.HasValue;
        });
        confirm = TerminalKey("Confirm sale and remove hull", () =>
        {
            if (quote is not Guid token) return;
            quote = null;
            confirm!.IsEnabled = false;
            report.Text = "Confirming removal before paying out…";
            ShipValuation.Sell(_worldKey, token, ShowSale);
        });
        confirm.IsEnabled = false;
        return Card(new StackPanel { Spacing = 10, Children =
        {
            Text($"Tag a station connector {ShipValuation.ConnectorTag} and lock the ship to it.", 15, Ice),
            TerminalKey("Scan docked ships", () =>
            {
                quote = null;
                confirm.IsEnabled = false;
                report.Text = "Scanning docked grids…";
                ShipValuation.Scan(_worldKey, result => Avalonia.Threading.Dispatcher.UIThread.Post(() => report.Text = result));
            }),
            TerminalKey("Request colony sale quote", () =>
            {
                quote = null;
                confirm.IsEnabled = false;
                report.Text = "Checking the hull and colony reserve…";
                ShipValuation.QuoteSale(_worldKey, ShowSale);
            }),
            confirm,
            report
        } });
    }

    private Control CreateIffWorkspace()
    {
        var description = new TextBox { Watermark = "Type, size, faction · example: Miner Small Halwyn", MaxLength = 120 };
        var name = new TextBox { Watermark = "Ship name (optional)", MaxLength = 100 };
        var output = new TextBox { IsReadOnly = true, Watermark = "Generated grid name" };
        var summary = Text("", 15, Ice);
        foreach (var field in new[] { description, name, output })
        {
            field.GotFocus += (_, _) => _terminalTextEntry = true;
            field.LostFocus += (_, _) => _terminalTextEntry = false;
        }
        string? code = null;
        var apply = TerminalKey("Apply to current ship", () =>
        {
            if (code is not null) summary.Text = IffService.SetShipSquawk(_worldKey, name.Text, code);
        });
        apply.IsEnabled = false;
        description.TextChanged += (_, _) => Preview();
        name.TextChanged += (_, _) => Preview();
        var build = TerminalKey("Preview squawk", Preview);
        void Preview()
        {
            var factions = IffService.Read(_worldKey)?.Factions ?? [];
            var matches = IffLookup.Search(description.Text ?? "", factions);
            code = matches.Length == 1 ? matches[0].Code : null;
            string currentName = _departure?.Ship ?? "";
            string label = string.IsNullOrWhiteSpace(name.Text)
                ? currentName : IffLookup.PreserveGridTags(name.Text.Trim(), currentName);
            output.Text = code is null ? "" : IffLookup.GridName(label, code);
            apply.IsEnabled = code is not null;
            summary.Text = matches.Length switch
            {
                1 => matches[0].Meaning,
                > 1 => "More than one match. Use the full ship type, size and faction name.",
                _ => "Enter one ship type, one size and one faction. Try Miner Small Halwyn."
            };
        }
        IffContact[] tracks = [];
        var picker = new ComboBox { PlaceholderText = "Select a contact" };
        var status = Text("", 15, Ice);
        void Refresh()
        {
            var id = Selected()?.Id;
            tracks = IffService.Read(_worldKey)?.Contacts
                .Where(track => !track.Simulated && (track.Distance is > .01 || track.ManualHostile))
                .OrderBy(track => track.Distance ?? double.MaxValue).ToArray() ?? [];
            picker.ItemsSource = tracks.Select(track =>
                $"{track.Name} · {track.Iff} · {track.Squawk ?? "—"} · {track.Distance:N0} m").ToArray();
            picker.SelectedIndex = Array.FindIndex(tracks, track => track.Id == id);
        }
        IffContact? Selected() => picker.SelectedIndex >= 0 && picker.SelectedIndex < tracks.Length
            ? tracks[picker.SelectedIndex] : null;
        void Designate(string action)
        {
            status.Text = Selected() is { } track
                ? IffService.Submit(_worldKey, new Request(action, _worldKey, Value: track.Id))
                : "Select a contact first.";
        }
        Refresh();
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Children =
        {
            CardAt(new StackPanel { Spacing = 10, Children =
            { Text("Ship transponder", 21, Brass, true), description, name, build, output, apply, summary } }, 0),
            CardAt(new StackPanel { Spacing = 10, Children =
            {
                Text("Nearby traffic", 21, Brass, true), TerminalKey("Refresh contacts", Refresh), picker,
                new WrapPanel { Children =
                {
                    TerminalKey("Mark hostile", () => Designate("IffMarkHostile"), true),
                    TerminalKey("Clear designation", () => Designate("IffClearHostile"), true)
                } }, status
            } }, 2)
        } };
    }

    private Control CreateIffReference()
    {
        var search = new TextBox { Watermark = "Search by code or description, e.g. 03101 or Shuttle Small Hawlyn", MaxLength = 120 };
        search.GotFocus += (_, _) => _terminalTextEntry = true;
        search.LostFocus += (_, _) => _terminalTextEntry = false;
        var rows = new StackPanel { Spacing = 6 };
        var header = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children =
        {
            search, Text("Five digits · two for vessel type, one for size, two for faction", 15, Ice)
        } };
        DockPanel.SetDock(header, Dock.Top);
        search.TextChanged += (_, _) => Refresh();
        var panel = Card(new DockPanel { Children =
        {
            header, new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        } });
        panel.AttachedToVisualTree += (_, _) => Refresh();
        Refresh();
        return panel;

        void Refresh()
        {
            rows.Children.Clear();
            var factions = IffService.Read(_worldKey)?.Factions ?? [];
            foreach (var (kind, code, meaning) in IffLookup.Reference(search.Text ?? "", factions))
                rows.Children.Add(Text($"{code}  ·  {meaning}  ·  {kind}", 16, White));
            if (rows.Children.Count == 0)
                rows.Children.Add(Text("No matching squawk codes.", 15, Ice));
        }
    }

    private static Control CreateTagReference()
    {
        var search = new TextBox { Watermark = "Search tags, blocks, or features", MaxLength = 100 };
        var rows = new StackPanel { Spacing = 4 };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12), Spacing = 8, Children =
        {
            
            Text("Include the brackets in the block or grid name. For LCDs, enable LCD output under Displays.", 14, Ice),
            search
        } };
        DockPanel.SetDock(header, Dock.Top);
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        return Card(new DockPanel { Children =
        {
            header, new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        } });

        void Refresh()
        {
            rows.Children.Clear();
            foreach (var group in TagReference.Search(search.Text).GroupBy(entry => entry.Group))
            {
                rows.Children.Add(new Border { Padding = new Thickness(5, 12, 0, 4), Child = Text(group.Key, 16, Cyan, true) });
                foreach (var entry in group)
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("255,190,*"), Margin = new Thickness(6, 4) };
                    var place = Text(entry.Place, 14, Ice);
                    var purpose = Text(entry.Purpose, 14, White);
                    Grid.SetColumn(place, 1);
                    Grid.SetColumn(purpose, 2);
                    row.Children.Add(Text(entry.Tag, 14, Cyan));
                    row.Children.Add(place);
                    row.Children.Add(purpose);
                    rows.Children.Add(row);
                }
            }
            if (rows.Children.Count == 0) rows.Children.Add(Text("No matching tags.", 15, Ice));
        }
    }

    private static Control CreateOrientation(Action openCharacter)
    {
        (string Heading, string Copy)[] lessons =
        [
            ("Welcome, Engineer", "I am Tarian, an experimental AI from Republic Systems. I can help you keep a service record, organize a crew's work, and operate the facilities you build."),
            ("Create your character", "Choose a faction, give your engineer a name, and pick a background. It grants three starter skills. Save your sheet, then play as normal and explore the universe. You can return to Tarian with Numpad 9."),
            ("Run a mission", "Use Tarian Flight Ops to set a mining target, enter a destination, or write your own briefing. The cockpit Mining page shows recent drilling and ore aboard. Use Numpad 3 to cycle the centre display."),
            ("Build a control room · optional", "Build a room on a static station grid with a clear view of your berths. Add [Tower:Your Callsign] to the station grid name. Name your connectors [Berth] North, [Berth] South, and so on. Put a powered LCD named [Port ATC LCD] in the room for berth status. Set display routing to Menu and LCDs or LCDs only. Approach your port in Approach mode to test the call."),
        ];
        int index = 0;
        var heading = Text("", 27, White, true);
        var copy = Text("", 18, White);
        copy.TextWrapping = TextWrapping.Wrap;
        var step = Text("", 14, Ice);
        var progress = new ProgressBar { Maximum = 1, Height = 7, Foreground = Cyan, Background = Active };
        var status = Text("", 14, Ice);
        Action showStep = () => { };
        var previous = Button("Back", () => { index = Math.Max(0, index - 1); showStep(); });
        var next = Button("Next", () => { index = Math.Min(lessons.Length - 1, index + 1); showStep(); });
        var accept = Button("Accept and create character", () =>
        {
            try
            {
                var profile = TurnaroundProfile.Read();
                (profile with { OrientationAccepted = true }).Save();
                openCharacter();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                status.Text = $"Could not save orientation. {error.Message}";
            }
        });
        var chapterKeys = new Button[lessons.Length];
        var chapterList = new StackPanel { Spacing = 8, Children = { InstrumentLabel("ORIENTATION RECORD", 17, Brass), progress } };
        for (int i = 0; i < lessons.Length; i++)
        {
            int chapter = i;
            var key = TerminalKey($"{chapter + 1:00}  {lessons[chapter].Heading}", () => { index = chapter; Refresh(); }, true);
            key.HorizontalAlignment = HorizontalAlignment.Stretch;
            key.HorizontalContentAlignment = HorizontalAlignment.Left;
            chapterKeys[i] = key;
            chapterList.Children.Add(key);
        }
        showStep = Refresh;
        Refresh();
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,2*"), Children =
        {
            CardAt(chapterList, 0),
            CardAt(new StackPanel { Spacing = 16, Children =
            {
                step, heading, copy, new WrapPanel { Children = { previous, next, accept } }, status
            } }, 2)
        } };

        void Refresh()
        {
            step.Text = $"Tarian orientation · {index + 1} / {lessons.Length}";
            progress.Value = (index + 1d) / lessons.Length;
            for (int i = 0; i < chapterKeys.Length; i++) SetTerminalKey(chapterKeys[i], i == index);
            heading.Text = lessons[index].Heading;
            copy.Text = lessons[index].Copy;
            previous.IsEnabled = index > 0;
            next.IsEnabled = index < lessons.Length - 1;
        }
    }

    private readonly TextBlock _careerName = Text("Career · Unassigned", 18, White, true);
    private readonly TextBlock _licenceReadout = Text("", 15, Ice);
    private Action? _refreshIdCard;
    private bool _characterEditing;

    private Control CreateCharacterIdCard()
    {
        var faction = Text("", 18, Cyan, true);
        var name = Text("", 25, White, true);
        var callsign = Text("", 15, Ice);
        var background = Text("", 15, Ice);
        var portrait = new Image { Height = 210, Stretch = Stretch.Uniform };
        var placeholder = Text("No portrait uploaded", 15, Ice);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        var photo = new Border
        {
            Height = 218, Background = Midnight, BorderBrush = Line, BorderThickness = new Thickness(1),
            Child = new Grid { Children = { portrait, placeholder } }
        };
        var editor = new ContentControl();
        var body = new StackPanel { Spacing = 10, Children =
        {
            faction, Text("Personnel identification", 14, Ice), photo,
            Text("Upload a portrait in the companion app", 13, Ice), name, callsign, background,
            
        } };
        body.Children.Add(Button("Edit character and faction", () => ShowEditor(true)));
        var content = new Grid { Children = { body, editor } };
        _refreshIdCard = Refresh;
        OnDisposed += _ => (portrait.Source as IDisposable)?.Dispose();
        Refresh();
        if (string.IsNullOrWhiteSpace(TurnaroundProfile.Read().Identity?.Character))
            ShowEditor(true);
        return Card(content);

        void Refresh()
        {
            var profile = TurnaroundProfile.Read();
            var dossier = profile.Identity;
            faction.Text = profile.Faction;
            name.Text = string.IsNullOrWhiteSpace(dossier?.Character) ? "No character issued" : dossier.Character;
            callsign.Text = string.IsNullOrWhiteSpace(dossier?.Callsign) ? "No callsign" : $"Callsign · {dossier.Callsign}";
            background.Text = dossier?.Background is { } origin ? $"{origin} · Background locked" : "Background pending";
            var previous = portrait.Source as IDisposable;
            portrait.Source = ReadPortrait();
            previous?.Dispose();
            placeholder.IsVisible = portrait.Source is null;
        }

        void ShowEditor(bool show)
        {
            _characterEditing = _identityOpen = show;
            body.IsVisible = !show;
            editor.Content = show ? new StackPanel { Spacing = 10, Children =
            {
                Button("Return to ID card", () => ShowEditor(false)), CreateIdentitySheet()
            } } : null;
            if (!show) Refresh();
        }
    }

    private void RefreshCredentials()
    {
        (string Name, string[] Skills)[] paths =
        [
            ("Pilot", ["thrust", "flight-controls", "precision-flight", "heavy-lift"]),
            ("Industrialist", ["production", "bulk", "shipyard", "fabrication"]),
            ("Prospector", ["detector", "hand-drill", "grid-drill", "prospecting"]),
            ("Systems Engineer", ["battery", "grid-power", "charge-systems", "gas-generator"]),
            ("Yard Technician", ["hand-welder", "hand-grinder", "field-repair", "salvage"])
        ];
        int Rank(string skill) => _state?.Levels.GetValueOrDefault(skill) ?? 0;
        var best = paths.Select(path => (path.Name, Score: path.Skills.Sum(Rank))).OrderByDescending(path => path.Score).First();
        _careerName.Text = best.Score == 0 ? "Career · Unassigned" : $"Career · {best.Name}";
        int flight = Rank("flight-controls");
        string hull = flight >= 10 ? "Capital" : flight >= 7 ? "Heavy" : flight >= 4 ? "Medium" : "Light";
        var vessel = _departure?.Classification;
        _licenceReadout.Text = $"RP hull rating · {hull}\nMining endorsement · {(Rank("grid-drill") >= 2 ? "Earned" : "Grid Drilling II")}\n" +
            (vessel is null ? "Current vessel · Sit in a cockpit to scan"
                : $"Current vessel · {vessel.WeightBand} {vessel.Role}\nDry mass · {vessel.DryTonnes:N2} t");
    }

    private static Avalonia.Media.Imaging.WriteableBitmap? ReadPortrait()
    {
        try
        {
            using var stream = File.OpenRead(TurnaroundProfile.PortraitPath);
            const int width = TurnaroundProfile.PortraitWidth, height = TurnaroundProfile.PortraitHeight;
            var pixels = new byte[width * height * 4];
            if (stream.Length != pixels.Length) return null;
            stream.ReadExactly(pixels);
            for (int offset = 0; offset < pixels.Length; offset += 4)
                (pixels[offset], pixels[offset + 2]) = (pixels[offset + 2], pixels[offset]);
            var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
                Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Opaque);
            using var framebuffer = bitmap.Lock();
            // Keen's runtime decoder reads a tightly packed pixel buffer despite its reported RowBytes.
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, framebuffer.Address, pixels.Length);
            return bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static Control CreateIdentitySheet()
    {
        TextBox name = Field(), callsign = Field(), role = Field(), history = Field(true);
        TextBox faction = Field(), motto = Field(), home = Field(), lore = Field(true);
        var status = Text("", 14, Ice);
        var background = new ComboBox
        {
            ItemsSource = CharacterBackground.Options.Select(option => option.Name).ToArray(),
            PlaceholderText = "Choose a character background"
        };
        var grants = Text("", 14, Ice);
        var origin = Text("", 15, White);
        origin.TextWrapping = TextWrapping.Wrap;
        background.SelectionChanged += (_, _) =>
        {
            var selected = CharacterBackground.Find(background.SelectedItem as string);
            grants.Text = selected is null ? "" : $"Starting skills · {selected.Description}";
            origin.Text = selected?.Lore ?? "";
        };
        Load();
        var row = new StackPanel { Spacing = 9 };
        var character = Card(Section("Character", ("In-game name", name), ("Callsign", callsign), ("Rank or role", role), ("History", history)));
        var group = Card(Section("Faction", ("Name", faction), ("Motto", motto), ("Home port", home), ("Lore", lore)));
        group.Margin = new Thickness(0, 2, 0, 0);
        row.Children.Add(character);
        row.Children.Add(group);
        return new StackPanel { Spacing = 12, Children =
        {
            Text("Faction & Character", 26, White, true), row, background, origin, grants,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
            {
                Button("Save character sheet", Save)
            } }, status
        } };

        void Load()
        {
            var saved = TurnaroundProfile.Read();
            var card = saved.Identity ?? new IdentityDossier();
            name.Text = card.Character; callsign.Text = card.Callsign; role.Text = card.Role;
            history.Text = card.CharacterHistory; faction.Text = saved.Faction; motto.Text = card.Motto;
            home.Text = card.HomePort; lore.Text = card.FactionLore;
            background.SelectedItem = card.Background;
            background.IsEnabled = card.Background is null;
            status.Text = "Saved sheet loaded.";
        }

        void Save()
        {
            var profile = TurnaroundProfile.Read();
            if (background.SelectedItem is string && string.IsNullOrWhiteSpace(name.Text))
            {
                status.Text = "Enter a character name before choosing a background.";
                return;
            }
            var card = new IdentityDossier(Value(name), Value(callsign), Value(role), Value(history), Value(lore), Value(motto), Value(home), profile.Identity?.Background ?? background.SelectedItem as string);
            var factionName = Value(faction);
            status.Text = SaveProfile(profile with { Faction = factionName.Length == 0 ? "Tarian" : factionName, Identity = card }, "Character sheet saved. Play as normal and explore the universe. Press Numpad 9 whenever you need Tarian.");
            background.IsEnabled = TurnaroundProfile.Read().Identity?.Background is null;
        }

        static TextBox Field(bool paragraph = false) => new()
        {
            AcceptsReturn = paragraph, TextWrapping = paragraph ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxLength = paragraph ? 16000 : 100, MinHeight = paragraph ? 110 : 32, Foreground = White, Background = Midnight
        };
        static Control Section(string title, params (string Label, TextBox Input)[] fields)
        {
            var stack = new StackPanel { Spacing = 6, Children = { Text(title, 20, White, true) } };
            foreach (var (label, input) in fields)
            {
                AutomationProperties.SetName(input, label);
                stack.Children.Add(Text(label, 14, Ice));
                stack.Children.Add(input);
            }
            return stack;
        }
    }

    private readonly TextBlock _certificationReadout = Text("", 16, Ice);

    internal void UpdateCertification()
    {
        if (!_certificationReadout.IsEffectivelyVisible) return;
        string report = FlightCertification.Read(_worldKey);
        if (_certificationReadout.Text != report) _certificationReadout.Text = report;
    }

    internal void UpdateDisplays(EngineeringSnapshot? sample)
    {
        if (_flightMonitorOpen) UpdateFlightMonitor(sample);
        if (!_monitorOpen) return;
        string text;
        if (DisplayRouting.Settings().Output == DisplayOutput.LcdOnly) text = "Live readouts are routed to LCDs.";
        else
        {
            var page = DisplayRouting.ShipTags.Any(route => route.View == _displayView)
                ? DisplayRouting.ShipPage(_displayView, sample) : BaseDisplays.MenuPage(_displayView, _worldKey);
            text = string.Join(Environment.NewLine, new[] { page.Title, page.Reading, page.Status }
                .Concat(page.Rows.Select(row => string.IsNullOrWhiteSpace(row.Value) ? row.Label : $"{row.Label}   {row.Value}"))
                .Where(line => !string.IsNullOrWhiteSpace(line)));
        }
        if (_displayReadout.Text != text) _displayReadout.Text = text;
    }

    private Control CreateFlightMonitor()
    {
        var status = new StackPanel { Spacing = 10, Children =
        {
            InstrumentLabel("VESSEL", 14, Brass), _monitorVessel,
            InstrumentLabel("MOTION", 14, Brass), _monitorMotion,
            InstrumentLabel("ATTITUDE", 14, Brass), _monitorAttitude
        } };
        var systems = new StackPanel { Spacing = 10, Children =
        {
            InstrumentLabel("PROPULSION AND RESERVES", 15, Brass), _monitorSystems,
            InstrumentLabel("FLIGHT ADVISORIES", 15, Brass), _monitorAlerts
        } };
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"),
            Children = { CardAt(status, 0), CardAt(systems, 2) } };
    }

    private void UpdateFlightMonitor(EngineeringSnapshot? sample)
    {
        _monitorVessel.Text = sample?.GridName ?? "Awaiting cockpit telemetry";
        var attitude = sample?.Attitude;
        var flight = sample?.Departure?.Flight;
        _monitorMotion.Text = $"SPEED   {Reading(attitude?.SpeedKph ?? flight?.SpeedKph, "0.0", " km/h")}\n" +
            $"VERTICAL   {Reading(attitude?.VerticalSpeed ?? flight?.ClimbMetresPerSecond, "+0.0;-0.0;0.0", " m/s")}\n" +
            $"PHASE   {flight?.Mode ?? "—"}";
        _monitorAttitude.Text = $"PITCH   {Reading(attitude?.Pitch, "0.0", "°")}\n" +
            $"ROLL   {Reading(attitude?.Roll, "0.0", "°")}\n" +
            $"HEADING   {Reading(attitude?.Yaw, "0.0", "°")}";
        var stopping = sample?.Flight.CannotBrake == true ? "UNAVAILABLE AT THIS ATTITUDE" :
            Reading(sample?.Flight.StoppingDistanceMetres, "N0", " m");
        double? battery = sample?.BatteryCapacityMWh is > 0 ? sample.BatteryStoredMWh / sample.BatteryCapacityMWh : null;
        _monitorSystems.Text = $"LIFT T/W   {Reading(sample?.Flight.LiftRatio, "0.00")}\n" +
            $"EST. STOP   {stopping}\n" +
            $"BATTERY   {Reading(battery, "P0")}\n" +
            $"HYDROGEN   {Reading(sample?.HydrogenFraction, "P0")}\n" +
            $"OXYGEN   {Reading(sample?.OxygenFraction, "P0")}";
        _monitorAlerts.Text = sample is null ? "Sit in a cockpit to begin monitoring." :
            string.Join("\n", new[]
            {
                sample.Traffic is { } traffic ? $"Traffic: {traffic.Resolution} · {traffic.Vessel}" : null,
                sample.HasInsufficientLift ? "Insufficient lift for current gravity." : null,
                sample.Advisory()
            }.Where(message => !string.IsNullOrEmpty(message)));

        static string Reading(double? value, string format, string unit = "") =>
            value is double reading && double.IsFinite(reading) ? reading.ToString(format) + unit : "—";
    }

    private Control CreateDisplayControls()
    {
        var routes = DisplayRouting.ShipTags.Concat(DisplayRouting.StationTags).ToArray();
        var output = new ComboBox { ItemsSource = new[] { "Menu and LCDs", "Menu only", "LCDs only" },
            SelectedIndex = Math.Clamp((int)DisplayRouting.Settings().Output, 0, 2), Width = 220 };
        var view = new ComboBox { ItemsSource = routes.Select(route => route.View).ToArray(), SelectedIndex = 0, Width = 220 };
        var tag = Text($"LCD tag   {routes[0].Tag}", 15, Ice);
        var status = Text("", 14, Ice);
        view.SelectionChanged += (_, _) =>
        {
            _displayView = view.SelectedItem as string ?? "Flight";
            DisplayRouting.SetMenu(_displayView);
            tag.Text = $"LCD tag   {routes.First(route => route.View == _displayView).Tag}";
        };
        _displayReadout.TextWrapping = TextWrapping.Wrap;
        var save = Button("Save display output", () =>
        {
            var profile = TurnaroundProfile.Read();
            var settings = profile.Turnaround ?? TurnaroundSettings.Default;
            status.Text = SaveProfile(profile with { Turnaround = settings with { Output = (DisplayOutput)Math.Clamp(output.SelectedIndex, 0, 2) } },
                "Display output saved.");
            DisplayRouting.RefreshSettings();
        });
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.65*,12,*"),
            Children =
            {
                CardAt(new StackPanel { Spacing = 12, Children =
                {
                    InstrumentLabel("LIVE LCD PREVIEW", 19, Brass), Card(_displayReadout)
                } }, 0),
                CardAt(new StackPanel { Spacing = 10, Children =
                {
                    InstrumentLabel("DISPLAY ROUTING", 19, Brass), view, tag,
                    Text("Readout destination", 15, Ice), output, save, status
                } }, 2)
            }
        };
    }

    private static string Value(TextBox field) => field.Text?.Trim() ?? "";
    private static string SaveProfile(TurnaroundProfile profile, string success)
    {
        try
        {
            profile.Save();
            return success;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"Could not save settings. {error.Message}";
        }
    }

    private Control CreateTurnaroundControls()
    {
        var current = TurnaroundProfile.Read().Turnaround ?? TurnaroundSettings.Default;
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        var status = Text("", 14, Ice);
        panel.Children.Add(Text("Tarian Flight Ops", 25, White, true));
        var selector = new ComboBox { Width = 245, ItemsSource = new[] { "All ships (defaults)" }.Concat(DockProcedure.Classes).ToArray(), SelectedIndex = 0 };
        panel.Children.Add(Text("Edit timings for all ships or a specific profile. A saved ship profile overrides the defaults.", 14, Ice));
        panel.Children.Add(selector);
        var atc = new CheckBox { Content = "Show ATC calls", IsChecked = current.AtcEnabled };
        panel.Children.Add(atc);
        var tower = Field("Controller name", current.ControlName);
        var range = Field("Approach range (km)", current.ApproachKm.ToString());
        var arrival = Field("Arrival stage (seconds)", current.UnloadSeconds.ToString());
        var service = Field("Service stage (seconds)", current.ServiceSeconds.ToString());
        var preflight = Field("Preflight (seconds)", current.CheckSeconds.ToString());
        var reserve = TurnaroundProfile.Read();
        var batteryTarget = Field("Turnaround until battery (%)", reserve.BatteryTarget.ToString());
        var fuelTarget = Field("Turnaround until hydrogen (%)", reserve.HydrogenTarget.ToString());
        panel.Children.Add(Text("Minimum departure reserves are 20% battery and 15% hydrogen on hydrogen-powered vessels.", 13, Ice));
        var extended = new CheckBox { Content = "Hold after service until final checks are requested", IsChecked = current.ExtendedDocking };
        panel.Children.Add(extended);
        selector.SelectionChanged += (_, _) => ShowTiming(TurnaroundProfile.Read().Turnaround ?? TurnaroundSettings.Default);
        panel.Children.Add(Button("Reset selected profile to defaults", () =>
        {
            var profile = TurnaroundProfile.Read();
            var settings = profile.Turnaround ?? TurnaroundSettings.Default;
            string scope;
            if (selector.SelectedIndex > 0 && selector.SelectedItem is string selected)
            {
                var classes = settings.Classes is { } existing ? new Dictionary<string, ClassDockSettings>(existing) : new();
                classes.Remove(selected);
                settings = settings with { Classes = classes };
                scope = $"{selected} now uses the standard ship timing rules.";
            }
            else
            {
                var defaults = TurnaroundSettings.Default;
                settings = settings with { UnloadSeconds = defaults.UnloadSeconds, ServiceSeconds = defaults.ServiceSeconds,
                    CheckSeconds = defaults.CheckSeconds, ExtendedDocking = defaults.ExtendedDocking };
                scope = "All Ships timings reset. Saved class overrides still apply.";
            }
            const string saved = "Turnaround defaults saved.";
            status.Text = SaveProfile(profile with { Turnaround = settings }, saved);
            if (status.Text == saved)
                status.Text = _departure?.Turnaround is { Id: { } berth, Phase: not null } && _departure.Secured
                    ? $"{scope} {FlightDeparture.Submit(berth, "ResetTurnaround")}"
                    : $"{scope} Applies to the next turnaround.";
            ShowTiming(TurnaroundProfile.Read().Turnaround ?? TurnaroundSettings.Default);
        }));
        void ShowTiming(TurnaroundSettings latest)
        {
            var custom = selector.SelectedIndex > 0 && selector.SelectedItem is string name &&
                latest.Classes?.TryGetValue(name, out var match) == true ? match : null;
            arrival.Text = (custom?.UnloadSeconds ?? latest.UnloadSeconds).ToString();
            service.Text = (custom?.ServiceSeconds ?? latest.ServiceSeconds).ToString();
            preflight.Text = (custom?.CheckSeconds ?? latest.CheckSeconds).ToString();
            extended.IsChecked = custom?.ExtendedDocking ?? latest.ExtendedDocking;
        }
        panel.Children.Add(Button("Save turnaround profile", () =>
        {
            if (!Number(range, 1, 20, out int km) || !Number(arrival, 5, 900, out int arrive) ||
                !Number(service, 5, 900, out int serve) || !Number(preflight, 30, 900, out int check) ||
                !Number(batteryTarget, 0, 100, out int battery) || !Number(fuelTarget, 0, 100, out int fuel))
            {
                status.Text = "Use 1–20 km, 5–900 seconds for service, 30–900 seconds for preflight, and 0–100% for reserves.";
                return;
            }
            var profile = TurnaroundProfile.Read();
            var settings = (profile.Turnaround ?? TurnaroundSettings.Default) with
            { AtcEnabled = atc.IsChecked == true, ControlName = Value(tower), ApproachKm = km };
            if (selector.SelectedIndex > 0 && selector.SelectedItem is string selected)
            {
                var classes = settings.Classes is { } saved ? new Dictionary<string, ClassDockSettings>(saved) : new();
                classes[selected] = new(arrive, serve, check, extended.IsChecked == true);
                settings = settings with { Classes = classes };
            }
            else settings = settings with
            { UnloadSeconds = arrive, ServiceSeconds = serve, CheckSeconds = check, ExtendedDocking = extended.IsChecked == true };
            status.Text = SaveProfile(profile with { Turnaround = settings, BatteryTarget = battery, HydrogenTarget = fuel }, "Saved. Reserve targets apply now. Stage timings apply to the next turnaround.");
        }));
        panel.Children.Add(Button("Start turnaround", () => Request("StartTurnaround")));
        panel.Children.Add(Button("Extended docking now", () => Request("StartExtendedDocking")));
        panel.Children.Add(Button("Request takeoff clearance", () => Request("RequestTakeoff")));
        var overrideHolds = Button("Override departure holds", () => { });
        string? confirmBerth = null;
        long confirmUntil = 0;
        overrideHolds.Click += (_, _) =>
        {
            string? berth = _departure?.Turnaround?.Id;
            if (berth is null)
            {
                status.Text = "Lock the ship to a fixed berth first.";
                return;
            }
            if (confirmBerth == berth && Environment.TickCount64 <= confirmUntil)
            {
                confirmBerth = null;
                Request("OverrideTakeoffHolds");
                return;
            }
            confirmBerth = berth;
            confirmUntil = Environment.TickCount64 + 8000;
            status.Text = "Press Override departure holds again within eight seconds. The connector stays locked.";
        };
        panel.Children.Add(overrideHolds);
        panel.Children.Add(Button("Clear turnaround", () => Request("ResetTurnaround")));
        panel.Children.Add(Button("QRA scramble", () => Request("StartQra")));
        panel.Children.Add(Button("QRA stand-down", () => status.Text = QraControl.StandDown(_worldKey)));
        panel.Children.Add(Button("Emergency recovery", () => Request("StartRecovery")));
        panel.Children.Add(status);
        return panel;

        void Request(string action)
        {
            if (action == "StartQra")
            {
                status.Text = FlightDeparture.SubmitQra(_departure);
                return;
            }
            if (_departure?.Turnaround?.Id is not { } berth)
            {
                status.Text = "Lock the ship to a berth first.";
                return;
            }
            status.Text = FlightDeparture.Submit(berth, action);
        }
        TextBox Field(string name, string value)
        {
            var box = new TextBox { Text = value, Width = 200, MaxLength = 48, Foreground = White, Background = Midnight };
            var label = Text(name, 14, Ice);
            label.Width = 190;
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { label, box } });
            return box;
        }
        static bool Number(TextBox field, int minimum, int maximum, out int value) =>
            int.TryParse(field.Text, out value) && value >= minimum && value <= maximum;
    }

	private Control CreateFlightControls()
	{
		StackPanel stackPanel = new StackPanel
		{
			Spacing = 9,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		stackPanel.Children.Add(Text("Speed limits", 21, White, bold: true));
        var resetStatus = Text("", 14, Ice);
        var alerts = new StackPanel { Spacing = 10, Children =
        {
            Text("Cockpit alerts", 21, White, true),
            Button($"Reset cockpit LCDs · {PluginKeys.Label("cockpit-reset", "Keyboard::F8")}", () =>
                resetStatus.Text = EngineeringTelemetry.ResetCockpitDisplays() ? "Flight page selected." : "Sit in an active cockpit first."),
            resetStatus
        } };
		stackPanel.Children.Add(Text($"Speed caps in km/h · Change phase with {PluginKeys.Label("flight-mode", "Keyboard::Numpad1")}", 14, Ice));
		FlightPhase[] phases = Enum.GetValues<FlightPhase>();
		TextBox[] fields = new TextBox[phases.Length];
		FlightSpeedSettings speeds = ShipSafetySystem.Speeds;
		Grid grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("*,*")
		};
		for (int i = 0; i < 2; i++)
		{
			StackPanel stackPanel2 = new StackPanel
			{
				Spacing = 8.0,
				Margin = new Thickness(0.0, 0.0, 14.0, 0.0)
			};
			Grid.SetColumn(stackPanel2, i);
			grid.Children.Add(stackPanel2);
			for (int j = i * 4; j < (i + 1) * 4; j++)
			{
				FlightPhase flightPhase = phases[j];
				var field = fields[(int)flightPhase] = new TextBox
                {
                    Text = speeds.For(flightPhase).ToString("0.#"),
                    FontSize = 16, MinWidth = 0, MaxLength = 8
                };
                field.GotFocus += (_, _) => _terminalTextEntry = true;
                field.LostFocus += (_, _) => _terminalTextEntry = false;
                AutomationProperties.SetName(field, $"{flightPhase} speed cap in km/h");
                Grid.SetColumn(field, 2);
                stackPanel2.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,8,76"),
                    Children = { Text(flightPhase.ToString(), 14, White, bold: true), field }
                });
			}
		}
		stackPanel.Children.Add(grid);
		TextBlock feedback = Text("", 14, Ice);
		stackPanel.Children.Add(Button("Save speed caps", () =>
		{
			float[] array = new float[fields.Length];
			FlightPhase[] array2 = phases;
			foreach (FlightPhase flightPhase2 in array2)
			{
				if (!(double.TryParse(fields[(int)flightPhase2].Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var amount) ||
                    double.TryParse(fields[(int)flightPhase2].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out amount)) || !FlightSpeedSettings.IsValidSpeed(amount))
				{
					feedback.Text = $"{flightPhase2} needs a speed from 1 to 3,000 km/h.";
					return;
				}
				array[(int)flightPhase2] = (float)amount;
			}
			FlightSpeedSettings speeds2 = new FlightSpeedSettings
			{
				Transit = array[0],
				Takeoff = array[1],
				Climb = array[2],
				Approach = array[3],
				Cruise = array[4],
				Work = array[5],
				Mining = array[6],
				Battle = array[7]
			};
			feedback.Text = (ShipSafetySystem.SaveSpeeds(speeds2) ? "Speed caps saved." : "Could not save speed caps. Check the Tarian log.");
		}));
		stackPanel.Children.Add(feedback);
		Button gpws = Button("", () =>
		{
		});
		Button tcas = Button("", () =>
		{
		});
		Button warningLights = Button("", () =>
		{
		});
		gpws.Click += (object? _, RoutedEventArgs _) =>
		{
			CockpitAlerts.ToggleGpws();
			RefreshAlerts();
		};
		tcas.Click += (object? _, RoutedEventArgs _) =>
		{
			CockpitAlerts.ToggleTcas();
			RefreshAlerts();
		};
		warningLights.Click += (object? _, RoutedEventArgs _) =>
		{
			ShipWarningLights.Toggle();
			RefreshAlerts();
		};
        RefreshAlerts();
        alerts.Children.Add(new WrapPanel { Children = { gpws, tcas, warningLights } });
        alerts.Children.Add(Text("Light tags: [Strobe], [Hostile Light], [GPWS Light], [TCAS Light], [Warning Light].", 14, Ice));
        alerts.Children.Add(Text("Grid name presets: [Civilian], [Freight], [Military].", 14, Ice));
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.45*,10,*"),
            Children = { CardAt(stackPanel, 0), CardAt(alerts, 2) }
        };
		void RefreshAlerts()
		{
			gpws.Content = (CockpitAlerts.GpwsEnabled ? "GPWS on" : "GPWS off");
			tcas.Content = (CockpitAlerts.TcasEnabled ? "TCAS on" : "TCAS off");
			warningLights.Content = (ShipWarningLights.Enabled ? "Warning lights on" : "Warning lights off");
		}
	}

	public void UpdateIndustry(FactoryProduction.ScreenData? data)
	{
		_industry.Update(data);
	}

	public void UpdateBases(string text)
	{
		_industry.UpdateBases(text);
	}

	public void Update(TrainingState? state, string? storage, bool reduced)
	{
		_status.Text = storage ?? ((state is null) ? "Preparing research records…" : ((_selected == "production") ? (ProductionResearch.ReadVerification() ?? "") : ""));
		_reduced = reduced;
		if (_state?.Revision != state?.Revision)
		{
			_state = state;
			_qualifications.Text = string.Join(Environment.NewLine, from qualification in CareerQualifications.Read(state)
				select qualification.Name + " · " + ((qualification.Level >= qualification.Required) ? "Qualified" : $"{qualification.Training} {qualification.Level}/{qualification.Required}"));
			RefreshCatalogue();
			RefreshQueue();
		}
	}

	private void SelectGroup(string group)
	{
		_group = group;
        _skillPage = 0;
		_selected = SkillTree.Catalog.First((Skill skill) => skill.Group == group).Id;
		_search.Text = "";
		_groupTitle.Text = group;
		foreach (Button item in _groups.Children.OfType<Button>())
		{
			bool active = Equals(item.Tag, group);
            item.Background = active ? Active : Midnight;
            item.BorderBrush = active ? Cyan : Line;
		}
		_slide.Y = ((!_reduced) ? 12 : 0);
		RefreshCatalogue();
		StartMotion();
	}

	private void RefreshCatalogue()
	{
		string query = _search.Text?.Trim() ?? "";
		Skill[] array = SkillTree.Catalog.Where((Skill skill2) => (query.Length != 0) ? skill2.Name.Contains(query, StringComparison.OrdinalIgnoreCase) : (skill2.Group == _group)).ToArray();
		if (array.Length != 0 && !array.Any((Skill skill2) => skill2.Id == _selected))
		{
			_selected = array[0].Id;
		}
		_list.Children.Clear();
        int lastPage = Math.Max(0, (array.Length - 1) / SkillsPerPage);
        _skillPage = Math.Clamp(_skillPage, 0, lastPage);
        if (_previousSkills is not null) _previousSkills.IsEnabled = _skillPage > 0;
        if (_nextSkills is not null) _nextSkills.IsEnabled = _skillPage < lastPage;
        _skillPageStatus.Text = lastPage > 0 ? $"{_skillPage + 1} / {lastPage + 1}" : "";
		Skill[] array2 = array.Skip(_skillPage * SkillsPerPage).Take(SkillsPerPage).ToArray();
		foreach (Skill skill in array2)
		{
			int num2 = _state is null ? 0 : SkillTree.Level(_state, skill.Id);
            int queued = _state?.Queue.Where(entry => entry.Skill == skill.Id).Select(entry => entry.Level).DefaultIfEmpty().Max() ?? 0;
			StackPanel stackPanel = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Spacing = 4.0,
				VerticalAlignment = VerticalAlignment.Center
			};
			for (int num3 = 0; num3 < SkillTree.MaxLevel; num3++)
			{
				stackPanel.Children.Add(new Border
				{
					Width = 6.0,
					Height = 6.0,
					CornerRadius = new CornerRadius(2.0),
					Background = num3 < num2 ? Cyan : num3 < queued ? QueueAmber : Line
				});
			}
			bool flag = _state is not null && !SkillTree.CanTrain(_state, skill);
			DockPanel dockPanel = new DockPanel
			{
				LastChildFill = true
			};
            stackPanel.Margin = new Thickness(8, 0, 0, 0);
			DockPanel.SetDock(stackPanel, Dock.Right);
			dockPanel.Children.Add(stackPanel);
			dockPanel.Children.Add(Text(flag ? (skill.Name + "  ·  Locked") : skill.Name, 15, White, skill.Id == _selected));
			Button button = Button(dockPanel, () =>
			{
				_selected = skill.Id;
				RefreshCatalogue();
			});
			button.Background = ((skill.Id == _selected) ? Active : Midnight);
			button.BorderBrush = ((skill.Id == _selected) ? Cyan : Line);
			button.HorizontalAlignment = HorizontalAlignment.Stretch;
			button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(6, 4);
			var row = new DockPanel();
            int nextRank = Math.Max(num2, queued) + 1;
            if (nextRank <= SkillTree.MaxLevel)
            {
                var enqueue = TerminalKey("+", () => _dispatch(skill.Id), true);
                enqueue.IsEnabled = _state is { Queue.Count: < 30 };
                enqueue.MinWidth = 36;
                AutomationProperties.SetName(enqueue, $"Queue {skill.Name} rank {nextRank}");
                ToolTip.SetTip(enqueue, $"Queue rank {Roman(nextRank)} · {Duration(SkillTree.Seconds(skill, nextRank))}");
                enqueue.Margin = new Thickness(5, 0, 0, 0);
                DockPanel.SetDock(enqueue, Dock.Right);
                row.Children.Add(enqueue);
            }
            row.Children.Add(button);
            _list.Children.Add(row);
		}
		_detail.Children.Clear();
		if (array.Length != 0)
		{
			Skill? selected = SkillTree.Find(_selected);
			if (selected is not null)
			{
				TrainingState? state = _state;
				int num4 = ((state is not null) ? SkillTree.Level(state, selected.Id) : 0);
				int val = state?.Queue.Where((TrainingEntry entry) => entry.Skill == selected.Id).Select((TrainingEntry entry) => entry.Level).DefaultIfEmpty()
					.Max() ?? 0;
				int num5 = Math.Max(num4, val) + 1;
				_detail.Children.Add(Text(selected.Name, 18, White, bold: true));
				_detail.Children.Add(Text($"Level {num4}/{SkillTree.MaxLevel}  ·  {(selected.Advanced ? "Advanced" : "Basic")}  ·  {(selected.Live ? "Gameplay reward" : "Training support")}", 14, Ice));
				_detail.Children.Add(Text((selected.Id == "thrust" && num5 <= SkillTree.MaxLevel) ? $"+{num4 * 5}%  →  +{num5 * 5}% thrust" : SkillTree.Benefit(selected), 15, White, bold: true));
				bool flag2;
				switch (selected.Id)
				{
				case "hand-drill":
				case "hand-welder":
				case "hand-grinder":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				if (flag2)
				{
					_detail.Children.Add(Card(new StackPanel
					{
						Spacing = 4.0,
						Children = 
						{
							(Control)Text("Tool verification", 15, White, bold: true),
							(Control)Text(HandToolResearch.Verify(_worldKey, selected.Id, num4), 14, Ice)
						}
					}));
				}
				if (selected.Id == "suit")
				{
					_detail.Children.Add(Text(BackpackResearch.Read(_worldKey, num4), 14, Ice));
				}
				foreach (TrainingEntry item in SkillTree.Requirements(selected))
				{
					_detail.Children.Add(Text("Requires " + SkillTree.Find(item.Skill)?.Name + " " + Roman(item.Level), 14, Ice));
				}
				if (num5 <= SkillTree.MaxLevel)
				{
					_detail.Children.Add(Text(string.Join("   ·   ", Enumerable.Range(1, SkillTree.MaxLevel).Select(rank =>
                        $"{Roman(rank)} {Duration(SkillTree.Seconds(selected, rank))}")), 14, Ice));
					Button button2 = Button("Queue Level " + Roman(num5), () =>
					{
						_dispatch(selected.Id);
					});
					button2.IsEnabled = state is not null && state.Queue.Count < 30;
					button2.Background = Active;
					button2.Foreground = White;
					_detail.Children.Add(button2);
				}
				return;
			}
		}
		_detail.Children.Add(Text("No matching skills", 16, Ice));
	}

	private void RefreshQueue()
	{
		_queue.Children.Clear();
		TrainingState? state = _state;
		_from = _shown;
		_to = 0.0;
		TrainingEntry? trainingEntry = state?.Queue.FirstOrDefault();
		if (state is not null && trainingEntry is not null)
		{
			Skill? skill = SkillTree.Find(trainingEntry.Skill);
			if (skill is not null)
			{
				double num = SkillTree.Seconds(skill, trainingEntry.Level);
				double valueOrDefault = state.Progress.GetValueOrDefault($"{trainingEntry.Skill}:{trainingEntry.Level}");
				_to = Math.Clamp(valueOrDefault / num, 0.0, 1.0);
				_activeTitle.Text = skill.Name + " " + Roman(trainingEntry.Level);
				string value;
				if (state.Paused)
				{
					value = "Paused";
				}
				else
				{
					value = (SkillTree.CanTrain(state, skill) ? "Training" : "Waiting for prerequisites");
				}
				_activeTime.Text = $"{value} · {Duration(num - valueOrDefault)} left";
				_pause.Content = (state.Paused ? "Resume" : "Pause");
				_pause.IsEnabled = true;
				double num2 = 0.0;
				for (int i = 0; i < state.Queue.Count; i++)
				{
					int position = i;
					TrainingEntry trainingEntry2 = state.Queue[i];
					Skill? skill2 = SkillTree.Find(trainingEntry2.Skill);
					if (skill2 is not null)
					{
						double num3 = Math.Max(0.0, (double)SkillTree.Seconds(skill2, trainingEntry2.Level) - state.Progress.GetValueOrDefault($"{trainingEntry2.Skill}:{trainingEntry2.Level}"));
						num2 += num3;
						StackPanel stackPanel = new StackPanel
						{
							Orientation = Orientation.Horizontal,
							Spacing = 3.0
						};
						stackPanel.Children.Add(Button("↑", () =>
						{
							_dispatch($"up:{position}");
						}));
						stackPanel.Children.Add(Button("↓", () =>
						{
							_dispatch($"down:{position}");
						}));
						stackPanel.Children.Add(Button("×", () =>
						{
							_dispatch($"remove:{position}");
						}));
						DockPanel dockPanel = new DockPanel();
			            stackPanel.Margin = new Thickness(8, 0, 0, 0);
			DockPanel.SetDock(stackPanel, Dock.Right);
						dockPanel.Children.Add(stackPanel);
						dockPanel.Children.Add(Text($"{skill2.Name} {Roman(trainingEntry2.Level)} · {Duration(num3)}", 13, White));
						_queue.Children.Add(Card(dockPanel));
					}
				}
				_queueTime.Text = $"Queue remaining · {Duration(num2)} · {state.Queue.Count}/30 ranks";
				goto IL_041f;
			}
		}
		_queueTime.Text = "0/30 ranks queued";
		_activeTime.Text = "Select a skill to begin.";
		_pause.IsEnabled = false;
		goto IL_041f;
		IL_041f:
		StartMotion();
	}

	private static string Duration(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, seconds)));
        return span.Days > 0 ? $"{span.Days}d {span.Hours}h {span.Minutes}m" : $"{span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }

    private void StartMotion()
	{
		_started = Stopwatch.GetTimestamp();
		_animation.Start();
		Animate();
	}

	private void Animate()
	{
		double num = (_reduced ? 1.0 : Math.Clamp(Stopwatch.GetElapsedTime(_started).TotalSeconds / 0.26, 0.0, 1.0));
		double num2 = 1.0 - Math.Pow(1.0 - num, 3.0);
		if (_slide.Y > 0.0)
		{
			_slide.Y = 12.0 * (1.0 - num2);
		}
		_shown = _from + (_to - _from) * num2;
		_bar.Value = _shown;
		if (num >= 1.0)
		{
			_animation.Stop();
		}
	}

	private static string Roman(int level)
	{
		return level switch
		{
			1 => "I", 
			2 => "II", 
			3 => "III", 
			4 => "IV", 
			5 => "V", 6 => "VI", 7 => "VII", 8 => "VIII", 9 => "IX", 10 => "X", 
			_ => level.ToString(), 
		};
	}

	private static Border Card(Control content)
	{
		return new Border
		{
			Child = content,
			Background = Panel,
			BorderBrush = Line,
			BorderThickness = new Thickness(1.0),
			CornerRadius = new CornerRadius(1.0),
			Padding = new Thickness(16.0)
		};
	}

	private static Border CardAt(Control content, int column)
	{
		Border border = Card(content);
		Grid.SetColumn(border, column);
		return border;
	}

	private static Button Button(object label, Action action)
	{
		Button button = new Button();
		button.Content = label;
		button.Padding = new Thickness(9.0, 6.0);
		button.Foreground = White;
		button.Background = Active;
		button.BorderBrush = Line;
		button.BorderThickness = new Thickness(1.0);
		button.CornerRadius = new CornerRadius(1.0);
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			action();
		};
		return button;
	}

	private static TextBlock Text(string text, int size, IBrush color, bool bold = false)
	{
		return new TextBlock
		{
			Text = text,
			FontSize = size,
			Foreground = color,
			TextWrapping = TextWrapping.Wrap,
			FontWeight = (bold ? FontWeight.DemiBold : FontWeight.Normal),
			VerticalAlignment = VerticalAlignment.Center
		};
	}

    private static TextBlock InstrumentLabel(string text, int size, IBrush color)
    {
        var label = Text(text, size, color, true);
        label.FontFamily = InstrumentFont;
        return label;
    }

	private static IBrush Paint(string value)
	{
		return new SolidColorBrush(Color.Parse(value));
	}
}


