using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class DisplayRouting
{
    private static TurnaroundSettings _settings = TurnaroundSettings.Default;
    private static long _nextRead;
    private static string? _menuView;
    private static HashSet<string> _shipViews = new(StringComparer.Ordinal);
    internal static readonly (string View, string Tag)[] ShipTags = TagReference.ShipTags;
    internal static readonly (string View, string Tag)[] StationTags = TagReference.StationTags;

    internal static TurnaroundSettings Settings()
    {
        long now = Environment.TickCount64;
        if (now >= Interlocked.Read(ref _nextRead))
        {
            Volatile.Write(ref _settings, TurnaroundProfile.Read().Turnaround ?? TurnaroundSettings.Default);
            Interlocked.Exchange(ref _nextRead, now + 1500);
        }
        return Volatile.Read(ref _settings);
    }

    internal static void RefreshSettings() => Interlocked.Exchange(ref _nextRead, 0);
    internal static void SetMenu(string? name) => Volatile.Write(ref _menuView, name);
    internal static void SetShipViews(HashSet<string> names) => Volatile.Write(ref _shipViews, names);
    internal static bool Wants(string name) => Volatile.Read(ref _menuView) == name || Volatile.Read(ref _shipViews).Contains(name);

    internal static InstrumentPanel ShipPage(string name, EngineeringSnapshot? sample) =>
        sample is null ? new(name.ToUpperInvariant(), "STANDBY", "Sit in the monitored ship's cockpit", [])
            : CockpitDisplays.RoutedPage(name, sample);

    internal static InstrumentPanel CharacterPage()
    {
        var profile = TurnaroundProfile.Read();
        var card = profile.Identity ?? new IdentityDossier();
        return new("CHARACTER", card.Character, profile.Faction,
            [new("Callsign", card.Callsign), new("Role", card.Role), new("Home port", card.HomePort), new("Motto", card.Motto)]);
    }

}
