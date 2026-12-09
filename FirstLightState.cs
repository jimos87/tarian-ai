namespace SE2TARIAN;

internal enum HudMode { None, OnFoot, Cockpit }
internal enum HudVisibility { OutsideGameplay, Visible, Manual, Inactive }

internal sealed class FirstLightState
{
    public const double BootSeconds = 2.8;

    private double? _bootStartedAt;
    private double _lastActivityAt;

    public HudVisibility Visibility { get; private set; }
    public bool ManuallyHidden { get; private set; }
    public double BootProgress { get; private set; }

    public void Update(HudMode mode, double now, bool activity, int toggles, double idleSeconds)
    {
        if (mode == HudMode.None)
        {
            Visibility = HudVisibility.OutsideGameplay;
            return;
        }

        if (Visibility == HudVisibility.OutsideGameplay || activity || toggles != 0)
            _lastActivityAt = now;
        if (Visibility == HudVisibility.Inactive && toggles > 0)
            toggles--;
        if ((toggles & 1) != 0)
            ManuallyHidden = !ManuallyHidden;

        Visibility = ManuallyHidden ? HudVisibility.Manual
            : now - _lastActivityAt >= idleSeconds ? HudVisibility.Inactive
            : HudVisibility.Visible;

        if (Visibility == HudVisibility.Visible)
        {
            _bootStartedAt ??= now;
            BootProgress = Math.Clamp((now - _bootStartedAt.Value) / BootSeconds, 0, 1);
        }
    }

    public void ResetSession()
    {
        _bootStartedAt = null;
        BootProgress = 0;
        Visibility = HudVisibility.OutsideGameplay;
    }
}

