using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.VRage.UI.Screens;

namespace SE2TARIAN.Game;

internal sealed class ColonyWindow : ScreenView
{
    internal sealed class Model(Action<ResearchSection> select, Action<int> register, Action reset, Action<bool> order,
        Action<string> skill) : ScreenViewModel
    {
        public Action<ResearchSection> Select { get; } = select;
        public Action<int> Register { get; } = register;
        public Action Reset { get; } = reset;
        public Action<bool> Order { get; } = order;
        public Action<string> Skill { get; } = skill;
    }
    private static readonly IBrush CanvasBrush = Paint("#0B1520");
    private static readonly IBrush RailBrush = Paint("#101F2D");
    private static readonly IBrush CardBrush = Paint("#142737");
    private static readonly IBrush BorderBrushColor = Paint("#294457");
    private static readonly IBrush TextBrush = Paint("#F0F7FA");
    private static readonly IBrush Muted = Paint("#ACC1CE");
    private static readonly IBrush Cyan = Paint("#63DFF0");
    private static readonly IBrush Amber = Paint("#FFCD77");
    private static readonly IBrush Mint = Paint("#71E5AD");

    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly Dictionary<ResearchSection, Button> _sections = new();
    private readonly List<RowView> _views = new();
    private readonly Button _outpost;
    private readonly Button _vessel;
    private readonly Button _depot;
    private readonly Button _accept;
    private readonly Button _buyKit;
    private readonly Button _reset;
    private readonly TextBlock _heading = Label("Colony", 29, TextBrush, true);
    private readonly ScrollViewer _scroll;
    private readonly TranslateTransform _entrance = new();
    private readonly DispatcherTimer _motion;
    private ResearchSection? _selected;
    private long _sectionStart;
    private bool _reducedMotion;
    private readonly Action<string> _skillAction;

    public ColonyWindow()
    {
        var model = (Model)DataContext!;
        _skillAction = model.Skill;
        SkipResourcePinning = true;

        var nav = new StackPanel { Spacing = 5 };
        nav.Children.Add(new Border { Padding = new Thickness(12, 4, 0, 15), Child = Label("TARIAN", 20, Amber, true) });
        foreach (var section in new[] { ResearchSection.Colony, ResearchSection.Orders, ResearchSection.Skills, ResearchSection.Careers, ResearchSection.Propulsion, ResearchSection.Power,
            ResearchSection.Storage, ResearchSection.Mining, ResearchSection.HandTools, ResearchSection.Production, ResearchSection.Weapons })
        {
            var button = ActionButton(section == ResearchSection.HandTools ? "Hand tools" : section.ToString(), () => model.Select(section));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            _sections.Add(section, button);
            nav.Children.Add(button);
        }
        var rail = new Border { Background = RailBrush, Padding = new Thickness(13, 22),
            Child = nav, Width = 172 };
        DockPanel.SetDock(rail, Dock.Left);

        var header = new DockPanel();
        var close = ActionButton("Close", Terminate);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_heading);
        var headerFrame = new Border { Child = header, Padding = new Thickness(0, 0, 0, 15) };
        DockPanel.SetDock(headerFrame, Dock.Top);

        _outpost = ActionButton("Register outpost", () => model.Register(2));
        _vessel = ActionButton("Register vessel", () => model.Register(1));
        _depot = ActionButton("Register depot", () => model.Register(3));
        _accept = ActionButton("Accept delivery", () => model.Order(false));
        _buyKit = ActionButton("Buy commissioning kit", () => model.Order(true));
        _reset = ActionButton("Reset propulsion test", model.Reset);
        var actions = new WrapPanel { Children = { _outpost, _vessel, _depot, _accept, _buyKit, _reset } };
        var footer = new Border { Padding = new Thickness(0, 13, 0, 0), Child = actions,
            BorderBrush = BorderBrushColor, BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);

        _rows.RenderTransform = _entrance;
        _scroll = new ScrollViewer { Content = _rows };
        var body = new DockPanel { Margin = new Thickness(22, 18), Children = { headerFrame, footer, _scroll } };
        var menu = new Border
        {
            Width = 835, Height = 660, Background = CanvasBrush,
            BorderBrush = BorderBrushColor, BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new DockPanel { Children = { rail, body } }
        };
        var pointer = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 1,1 L 1,20 L 6,15 L 10,23 L 14,21 L 10,13 L 18,13 Z"),
            Width = 21, Height = 26, Fill = TextBrush, Stroke = CanvasBrush,
            StrokeThickness = 2, IsVisible = false
        };
        var pointerLayer = new Canvas { IsHitTestVisible = false, ZIndex = 100, Children = { pointer } };
        var surface = new Grid
        {
            Background = Paint("#A0000000"),
            Cursor = new Cursor(StandardCursorType.None),
            Children = { menu, pointerLayer }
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

        _motion = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _motion.Tick += (_, _) => Animate();
        OnDisposed += _ => _motion.Stop();
    }

    public void Update(ResearchSection selected, IReadOnlyList<DashboardRow> rows, bool canRegister, bool reducedMotion,
        ColonyOrderStage? orderStage)
    {
        _reducedMotion = reducedMotion;
        _outpost.IsEnabled = _vessel.IsEnabled = _depot.IsEnabled = canRegister;
        _outpost.IsVisible = _vessel.IsVisible = _depot.IsVisible = selected == ResearchSection.Colony;
        _accept.IsVisible = selected == ResearchSection.Orders && orderStage is null;
        _buyKit.IsVisible = selected == ResearchSection.Orders && orderStage == ColonyOrderStage.Paid;
        _reset.IsVisible = selected == ResearchSection.Propulsion;
        bool changed = _selected != selected;
        if (changed)
        {
            _selected = selected;
            _heading.Text = selected switch
            {
                ResearchSection.HandTools => "Hand tool research",
                ResearchSection.Colony => "Colony registry",
                ResearchSection.Careers => "Career paths",
                ResearchSection.Orders => "Colony orders",
                ResearchSection.Skills => "Skill training",
                _ => selected + " research"
            };
            _sectionStart = Stopwatch.GetTimestamp();
            _scroll.Offset = default;
            foreach (var (section, button) in _sections)
            {
                button.Background = section == selected ? BorderBrushColor : RailBrush;
                button.Foreground = section == selected ? Cyan : TextBrush;
            }
        }

        var visible = rows.Where(row => !row.Label.StartsWith("Numpad", StringComparison.OrdinalIgnoreCase)
            && row.Label != "Register grid").ToArray();
        if (changed || _views.Count != visible.Length || _views.Where((view, i) => !view.Matches(visible[i])).Any())
        {
            _views.Clear();
            _rows.Children.Clear();
            foreach (var row in visible)
            {
                var view = new RowView(row, _skillAction);
                _views.Add(view);
                _rows.Children.Add(view.Root);
            }
        }
        for (int i = 0; i < visible.Length; i++)
            _views[i].Update(visible[i], _reducedMotion);
        Animate();
    }

    private void Animate()
    {
        double elapsed = Stopwatch.GetElapsedTime(_sectionStart).TotalSeconds;
        double t = _reducedMotion ? 1 : Math.Clamp(elapsed / 0.33, 0, 1);
        double ease = 1 - Math.Pow(1 - t, 3);
        _rows.Opacity = 0.12 + 0.88 * ease;
        _entrance.Y = 14 * (1 - ease);
        bool running = t < 1;
        foreach (var view in _views)
            running |= view.Animate(_reducedMotion);
        if (running)
        {
            if (!_motion.IsEnabled)
                _motion.Start();
        }
        else
            _motion.Stop();
    }

    private sealed class RowView
    {
        private readonly string _label;
        private readonly bool _heading;
        private readonly string? _action;
        private readonly TextBlock _value;
        private readonly Border? _track;
        private readonly Border? _fill;
        private double _from;
        private double _target;
        private double _shown;
        private long _started;
        public Border Root { get; }

        public RowView(DashboardRow row, Action<string> activate)
        {
            _label = row.Label;
            _heading = row.Heading;
            _action = row.Action;
            _value = Label("", 14, TextBrush, true);
            _value.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(_value, Dock.Right);
            var line = new DockPanel { Children = { _value, Label(row.Label, row.Heading ? 16 : 14,
                row.Heading ? TextBrush : Muted, row.Heading) } };
            var block = new StackPanel { Spacing = 8 };
            if (_action is { } action)
                block.Children.Add(ActionButton(row.Label, () => activate(action)));
            else
                block.Children.Add(line);
            if (row.Meter.HasValue)
            {
                _fill = new Border { Height = 7, Background = Cyan, CornerRadius = new CornerRadius(4),
                    HorizontalAlignment = HorizontalAlignment.Left };
                _track = new Border { Height = 7, Background = BorderBrushColor, CornerRadius = new CornerRadius(4),
                    ClipToBounds = true, Child = _fill };
                block.Children.Add(_track);
            }
            Root = new Border { Background = row.Heading || row.Meter.HasValue ? CardBrush : CanvasBrush,
                BorderBrush = BorderBrushColor, BorderThickness = row.Heading ? new Thickness(1) : default,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, row.Heading ? 10 : 6),
                Child = block };
        }

        public bool Matches(DashboardRow row) =>
            row.Label == _label && row.Heading == _heading && row.Action == _action && row.Meter.HasValue == (_fill is not null);

        public void Update(DashboardRow row, bool reduced)
        {
            _value.Text = row.Value;
            _value.IsVisible = !string.IsNullOrEmpty(row.Value);
            _value.Foreground = row.Positive ? Mint : TextBrush;
            if (_fill is null || row.Meter is not double meter || !double.IsFinite(meter))
                return;
            _fill.Background = row.Positive ? Mint : Cyan;
            double target = Math.Clamp(meter, 0, 1);
            if (target != _target)
            {
                _from = reduced ? target : _shown;
                _target = target;
                _started = Stopwatch.GetTimestamp();
            }
        }

        public bool Animate(bool reduced)
        {
            if (_fill is null || _track is null)
                return false;
            double t = reduced ? 1 : Math.Clamp(Stopwatch.GetElapsedTime(_started).TotalSeconds / 0.28, 0, 1);
            _shown = _from + (_target - _from) * t * (2 - t);
            _fill.Width = Math.Max(0, _track.Bounds.Width * _shown);
            return t < 1 && _shown != _target;
        }
    }

    private static TextBlock Label(string text, double size, IBrush brush, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center
    };

    private static Button ActionButton(string label, Action action)
    {
        var button = new Button { Content = label, Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 0, 6, 0), Background = CardBrush, Foreground = TextBrush,
            CornerRadius = new CornerRadius(7) };
        button.Click += (_, _) => action();
        return button;
    }

    private static IBrush Paint(string hex) => new SolidColorBrush(Color.Parse(hex));
}
