using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2TARIAN.Game;

internal sealed class FirstLightHud : Grid
{
    private readonly TextBlock _unit;
    private readonly TextBlock _title;
    private readonly TextBlock _message;
    private readonly TextBlock _detail;
    private readonly StackPanel _dashboard = new();
    private readonly Border _liftWarning;
    private readonly TextBlock _liftWarningTitle;
    private readonly TextBlock _liftWarningDetail;
    private IReadOnlyList<DashboardRow> _lastRows = [];
    private readonly StackPanel _content;
    private readonly Border _accent;
    private readonly Border _track;
    private readonly Border _fill;
    private double _scale = -1;
    private int _stage = -1;
    private HudMode _mode;
    private string? _page;
    private double _transitionStart = double.NegativeInfinity;
    private double _pageStart = double.NegativeInfinity;
    private readonly TranslateTransform _pageSlide = new();
    private readonly List<(Border Fill, double From, double To)> _animatedMeters = new();
    private readonly Dictionary<string, double> _lastWidths = new();
    public bool HasHudAnimation { get; private set; }

    public FirstLightHud()
    {
        var navy = new SolidColorBrush(Color.FromRgb(0x0B, 0x19, 0x22));
        var yellow = new SolidColorBrush(Color.FromRgb(0xD8, 0xB7, 0x4C));
        var text = new SolidColorBrush(Color.FromRgb(0xF1, 0xF3, 0xF0));
        var muted = new SolidColorBrush(Color.FromRgb(0xB4, 0xC2, 0xC9));
        Background = navy;
        _accent = new Border { Background = yellow, HorizontalAlignment = HorizontalAlignment.Left };
        IsHitTestVisible = false;
        IsVisible = false;
        _dashboard.RenderTransform = _pageSlide;

        _unit = new TextBlock { Text = "TARIAN", Foreground = yellow, FontWeight = FontWeight.SemiBold };
        _title = new TextBlock { Foreground = text, FontWeight = FontWeight.SemiBold };
        _message = new TextBlock { Foreground = text, TextWrapping = TextWrapping.Wrap };
        _detail = new TextBlock { Foreground = muted };
        var warningText = new SolidColorBrush(Color.FromRgb(0xFF, 0xF7, 0xF7));
        _liftWarningTitle = new TextBlock
        {
            Text = "INSUFFICIENT LIFT", Foreground = warningText, FontWeight = FontWeight.Bold
        };
        _liftWarningDetail = new TextBlock
        {
            Text = "Increase lift or reduce load.",
            Foreground = warningText, TextWrapping = TextWrapping.Wrap
        };
        _liftWarning = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x91, 0x21, 0x30)),
            Child = new StackPanel { Spacing = 3, Children = { _liftWarningTitle, _liftWarningDetail } },
            IsVisible = false
        };
        _fill = new Border { Background = yellow, HorizontalAlignment = HorizontalAlignment.Left };
        _track = new Border { Background = new SolidColorBrush(Color.FromRgb(0x36, 0x43, 0x43)), Child = _fill };
        _content = new StackPanel { Children = { _unit, _title, _message, _track, _detail, _liftWarning, _dashboard } };
        Children.Add(_accent);
        Children.Add(_content);
    }

    public void Resize(Size viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return;
        double scale = Math.Clamp(Math.Min(viewport.Width / 1920, viewport.Height / 1080), 0.65, 2);
        scale = Math.Min(scale, viewport.Width / 412);
        if (_scale == scale)
            return;

        _scale = scale;
        Width = 364 * scale;
        Canvas.SetRight(this, 24 * scale);
        Canvas.SetTop(this, 28 * scale);
        _accent.Width = 2 * scale;
        _content.Margin = new Thickness(18 * scale, 13 * scale, 17 * scale, 13 * scale);
        _content.Spacing = 8 * scale;
        _unit.FontSize = 11 * scale;
        _title.FontSize = 22 * scale;
        _message.FontSize = 15 * scale;
        _detail.FontSize = 12 * scale;
        _dashboard.Spacing = 5 * scale;
        RenderRows(_lastRows);
        _liftWarning.Padding = new Thickness(10 * scale, 8 * scale);
        _liftWarningTitle.FontSize = 15 * scale;
        _liftWarningDetail.FontSize = 13 * scale;
        _track.Height = 3 * scale;
    }

    public void ShowFrame(HudMode mode, double progress, EngineeringSnapshot? engineering,
        string page, string keys, IReadOnlyList<DashboardRow> rows, double now, bool reducedMotion)
    {
        int stage = progress < 0.25 ? 0 : progress < 0.65 ? 1 : progress < 1 ? 2 : 3;
        if (stage != _stage || mode != _mode)
        {
            _stage = stage;
            _mode = mode;
            _title.Text = stage switch
            {
                0 => "First Light",
                1 => "Engineer link acquired",
                2 => "Directive recovered",
                _ => ""
            };
            _message.Text = stage switch
            {
                0 => "Starting companion systems, Engineer.",
                1 => "Synchronising field telemetry.",
                _ => "Assist the Engineer in restoring the Republic of Halwyn."
            };
            _track.IsVisible = stage < 3;
        }

        if (stage == 3)
            _title.Text = page;
        _detail.Text = stage < 3 ? "FIRST LIGHT INITIALISATION" : keys;
        _dashboard.IsVisible = stage == 3;
        _liftWarning.IsVisible = stage == 3 && mode == HudMode.Cockpit && engineering is { HasInsufficientLift: true };
        _message.IsVisible = stage < 3;
        bool pageChanged = _page != page;
        if (pageChanged)
        {
            _page = page;
            _pageStart = now;
            _lastWidths.Clear();
        }
        if (stage == 3 && (pageChanged || !_lastRows.SequenceEqual(rows)))
        {
            _lastRows = rows;
            RenderRows(rows);
            _transitionStart = now;
        }
        double t = reducedMotion ? 1 : Math.Clamp((now - _transitionStart) / 0.24, 0, 1);
        double entrance = reducedMotion ? 1 : Math.Clamp((now - _pageStart) / 0.42, 0, 1);
        double eased = entrance * (2 - entrance);
        _dashboard.Opacity = 0.15 + 0.85 * eased;
        _pageSlide.X = 20 * _scale * (1 - eased);
        foreach (var meter in _animatedMeters)
            meter.Fill.Width = meter.From + (meter.To - meter.From) * t * (2 - t);
        HasHudAnimation = stage == 3 && (t < 1 || entrance < 1);

        if (stage < 3)
            _fill.Width = Math.Max(0, Width - _content.Margin.Left - _content.Margin.Right)
                * progress;
        Opacity = stage == 3 ? 1 : Math.Clamp(0.25 + 5 * progress, 0, 1);
        IsVisible = true;
    }

    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#EDF7FC"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#AEC3CE"));
    private static readonly IBrush MeterBrush = new SolidColorBrush(Color.Parse("#38D3EA"));
    private static readonly IBrush PositiveBrush = new SolidColorBrush(Color.Parse("#6AE9B0"));
    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.Parse("#274252"));
    private static readonly IBrush ContactBackground = new SolidColorBrush(Color.Parse("#102534"));
    private static readonly IBrush ContactBorder = new SolidColorBrush(Color.Parse("#4D7083"));
    private static readonly Geometry StationIcon = Geometry.Parse("M 12,1 L 23,7 L 23,17 L 12,23 L 1,17 L 1,7 Z M 1,7 L 12,13 L 23,7 M 12,13 L 12,23");
    private static readonly Geometry GridIcon = Geometry.Parse("M 2,15 L 14,3 L 22,3 L 22,11 L 10,22 L 2,22 Z M 10,12 L 15,7 L 19,7 L 19,10 L 14,15 Z");

    private void RenderRows(IReadOnlyList<DashboardRow> rows)
    {
        _dashboard.Children.Clear();
        _animatedMeters.Clear();
        var meterWidths = new Dictionary<string, double>();
        double width = Math.Max(0, Width - _content.Margin.Left - _content.Margin.Right);
        foreach (var row in rows)
        {
            var panel = new StackPanel { Spacing = 3 * _scale };
            var headings = new DockPanel { LastChildFill = true };
            bool contact = row.Contact != ContactIcon.None;
            if (row.Value is { } value)
            {
                var valueLabel = RowLabel(value, row.Positive ? PositiveBrush : TextBrush, true);
                valueLabel.Margin = new Thickness(8 * _scale, 0, 0, 0);
                DockPanel.SetDock(valueLabel, Dock.Right);
                headings.Children.Add(valueLabel);
            }
            if (contact)
            {
                var icon = new Avalonia.Controls.Shapes.Path
                {
                    Data = row.Contact == ContactIcon.Station ? StationIcon : GridIcon,
                    Width = 21 * _scale, Height = 21 * _scale, Stretch = Stretch.Uniform,
                    Stroke = MeterBrush, StrokeThickness = 1.3 * _scale,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10 * _scale, 0)
                };
                DockPanel.SetDock(icon, Dock.Left);
                headings.Children.Add(icon);
            }
            var label = RowLabel(row.Label, row.Heading || contact ? TextBrush : MutedBrush, row.Heading || contact);
            label.VerticalAlignment = VerticalAlignment.Center;
            headings.Children.Add(label);
            panel.Children.Add(headings);
            if (row.Meter is double meter && double.IsFinite(meter))
            {
                double trackWidth = width - (row.Heading ? 12 * _scale : 0);
                var track = new Grid { Background = TrackBrush, Height = 6 * _scale };
                double target = trackWidth * Math.Clamp(meter, 0, 1);
                var fill = new Border { Background = row.Positive ? PositiveBrush : MeterBrush,
                    HorizontalAlignment = HorizontalAlignment.Left, Width = target };
                _animatedMeters.Add((fill, Math.Min(trackWidth, _lastWidths.GetValueOrDefault(row.Label)), target));
                meterWidths[row.Label] = target;
                track.Children.Add(fill);
                if (row.Marker is double marker)
                    track.Children.Add(new Border { Background = TextBrush, HorizontalAlignment = HorizontalAlignment.Left,
                        Width = _scale, Margin = new Thickness(trackWidth * marker, 0, 0, 0) });
                panel.Children.Add(track);
            }
            if (contact)
                _dashboard.Children.Add(new Border
                {
                    Child = panel, Background = ContactBackground, BorderBrush = ContactBorder,
                    BorderThickness = new Thickness(_scale), CornerRadius = new CornerRadius(4 * _scale),
                    Padding = new Thickness(9 * _scale, 6 * _scale)
                });
            else if (row.Heading)
                _dashboard.Children.Add(new Border
                {
                    Child = panel, Background = TrackBrush, CornerRadius = new CornerRadius(3 * _scale),
                    Padding = new Thickness(6 * _scale, 4 * _scale)
                });
            else
                _dashboard.Children.Add(panel);
        }
        _lastWidths.Clear();
        foreach (var pair in meterWidths)
            _lastWidths.Add(pair.Key, pair.Value);
    }

    private TextBlock RowLabel(string label, IBrush foreground, bool bold) => new()
    {
        Text = label, Foreground = foreground, FontSize = (bold ? 13 : 12) * _scale,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap
    };
}
