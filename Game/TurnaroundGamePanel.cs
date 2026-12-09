using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal sealed class TurnaroundGamePanel : StackPanel
{
    private readonly Image _logo = new() { Width = 110, Height = 72, Stretch = Stretch.Uniform, IsVisible = false };
    private readonly TextBlock _faction = Label(30);
    private readonly TextBlock _service = Label(17);
    private readonly TextBlock _ship = Label(22);
    private readonly TextBlock _timing = Label(20);
    private readonly TextBlock _state = Label(24);
    private readonly TextBlock[] _tasks = [Label(17), Label(17), Label(17), Label(17), Label(17)];
    private TurnaroundProfile _profile = new();
    private Bitmap? _bitmap;
    private DateTime _logoStamp;
    private DateTime _nextProfile;

    internal TurnaroundGamePanel()
    {
        Spacing = 16;
        Margin = new Thickness(18);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children =
        {
            _logo, new StackPanel { Children = { _faction, _service } }
        } };
        Children.Add(head);
        Children.Add(_ship);
        Children.Add(_state);
        Children.Add(_timing);
        foreach (var task in _tasks)
            Children.Add(new Border { Background = Brush.Parse("#14263A"), Padding = new Thickness(12, 8), Child = task });
    }

    public void Refresh(DepartureView? report)
    {
        if (DateTime.UtcNow >= _nextProfile)
        {
            _nextProfile = DateTime.UtcNow.AddSeconds(2);
            _profile = TurnaroundProfile.Read();
            DateTime stamp = _profile.ShowLogo ? File.GetLastWriteTimeUtc(TurnaroundProfile.LogoPath) : default;
            if (stamp != _logoStamp)
            {
                _logoStamp = stamp;
                ClearLogo();
                if (_profile.ShowLogo)
                {
                    try
                    {
                        using var stream = File.OpenRead(TurnaroundProfile.LogoPath);
                        _bitmap = new Bitmap(stream);
                        _logo.Source = _bitmap;
                        _logo.IsVisible = true;
                    }
                    catch (Exception error)
                    {
                        ClearLogo();
                        SE2Core.Log.Write($"Turnaround logo skipped · {error.Message}");
                    }
                }
            }
        }

        var board = TurnaroundBoard.Read(report, _profile);
        _faction.Text = _profile.Faction;
        _service.Text = string.Join(" · ", new[] { _profile.Operation, _profile.Service, _profile.Destination }.Where(text => !string.IsNullOrWhiteSpace(text)));
        _ship.Text = board.Heading;
        _timing.Text = board.Timing;
        _state.Text = report?.Turnaround is null ? report?.Flight is not null ? "FLIGHT OPERATIONS" : "AWAITING BERTH" : board.Blocker is null ? "READY TO UNDOCK" : $"HOLD · {board.Blocker}";
        _state.Foreground = Brush.Parse(report?.Turnaround is not null && board.Blocker is null ? "#54DCED" : "#FFBD54");
        for (int i = 0; i < _tasks.Length; i++)
        {
            _tasks[i].IsVisible = i < board.Tasks.Length;
            if (_tasks[i].IsVisible) _tasks[i].Text = board.Tasks[i];
        }
    }

    internal void ClearLogo()
    {
        _logo.Source = null;
        _logo.IsVisible = false;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private static TextBlock Label(int size) => new() { FontSize = size, Foreground = Brush.Parse("#F4F8FF"),
        TextWrapping = TextWrapping.Wrap };
}
