using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SE2TARIAN.Game;

internal static class ConstructionColors
{
    internal static readonly IBrush Background = new SolidColorBrush(Color.Parse("#081426"));
    internal static readonly IBrush Text = new SolidColorBrush(Color.Parse("#D8EDFF"));
}

internal sealed class ConstructionMiningHud : Border
{
    private readonly TextBlock _targets = new() { FontSize = 15, Foreground = ConstructionColors.Text, TextWrapping = TextWrapping.Wrap };

    public ConstructionMiningHud()
    {
        IsHitTestVisible = false;
        Focusable = false;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 22, 0);
        Padding = new Thickness(12, 8);
        MaxWidth = 275;
        Background = ConstructionColors.Background;
        Child = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "Factory delivery", FontWeight = FontWeight.SemiBold, FontSize = 16,
                    Foreground = ConstructionColors.Text },
                _targets
            }
        };
    }

    public void UpdateTargets(string[]? targets)
    {
        IsVisible = targets is { Length: > 0 };
        string text = targets is null ? "" : string.Join("\n", targets);
        if (_targets.Text != text)
            _targets.Text = text;
    }

    internal static bool IncludesDelivery(string[]? targets) => targets is { Length: > 0 } &&
        (targets[0].StartsWith("Construction delivery", StringComparison.Ordinal) ||
         targets[0].StartsWith("Delivery ", StringComparison.Ordinal));
}
