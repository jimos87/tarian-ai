using System.Text.Json;

namespace SE2TARIAN;

internal sealed record TurnaroundProfile(string Faction = "Tarian", string Service = "", string Destination = "",
    int Passengers = 0, int BatteryTarget = 20, int HydrogenTarget = 15, bool ShowLogo = false, string Operation = "General", BoardGps? Waypoint = null, MiningGoal[]? Mining = null, TurnaroundSettings? Turnaround = null, IdentityDossier? Identity = null, string MissionNotes = "", bool OrientationAccepted = false)
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tarian AI", "Turnaround");
    private static readonly string ProfilePath = Path.Combine(Folder, "profile.json");
    public static string LogoPath { get; } = Path.Combine(Folder, "faction.png");

    internal const int PortraitWidth = 128, PortraitHeight = 160;
    internal static string PortraitPath { get; } = Path.Combine(Folder, "portrait.bgra");
    internal static void SavePortrait(byte[] pixels) => Write(PortraitPath, pixels);

    internal static TurnaroundProfile Read()
    {
        try
        {
            return File.Exists(ProfilePath) ? JsonSerializer.Deserialize<TurnaroundProfile>(File.ReadAllText(ProfilePath)) ?? new() : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal void Save() => Write(ProfilePath, JsonSerializer.SerializeToUtf8Bytes(this));
    internal static void SaveLogo(byte[] png) => Write(LogoPath, png);

    private static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Folder);
        string temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

internal sealed record BoardGps(string Name, double X, double Y, double Z);
internal sealed record MiningGoal(string Ore, double Tonnes);
internal sealed record TurnaroundSettings(bool AtcEnabled = true, string ControlName = "", int ApproachKm = 5,
    int UnloadSeconds = 25, int ServiceSeconds = 45, int CheckSeconds = 60, bool ExtendedDocking = false, Dictionary<string, ClassDockSettings>? Classes = null,
    DisplayOutput Output = DisplayOutput.Both)
{
    internal static TurnaroundSettings Default { get; } = new();
}
internal sealed record IdentityDossier(string Character = "", string Callsign = "", string Role = "",
    string CharacterHistory = "", string FactionLore = "", string Motto = "", string HomePort = "", string? Background = null);
internal sealed record ClassDockSettings(int UnloadSeconds, int ServiceSeconds, int CheckSeconds, bool ExtendedDocking = false);
internal enum DisplayOutput { Both, MenuOnly, LcdOnly }
internal sealed record CharacterBackground(string Name, string Description, string Lore, (string Skill, int Rank)[] Grants)
{
    internal static readonly CharacterBackground[] Options =
    [
        new("Freight Deckhand", "Thruster Output I · Battery Capacity I · Suit Logistics I",
            "You worked the short-haul freighters that kept settlements supplied through their first winters. You learned to count every tonne, watch the reserve, and listen to the ground crew before letting go of a berth.",
            [("thrust", 1), ("battery", 1), ("suit", 1)]),
        new("Frontier Prospector", "Hand Drill I · Grid Drilling I · Ore Detection I",
            "You followed survey stakes beyond the last relay, cutting sample cores for settlements that had yet to put a name on the map. Your first claim taught you to read a seam, keep the drill clear, and leave enough lift to get home.",
            [("hand-drill", 1), ("grid-drill", 1), ("detector", 1)]),
        new("Yard Apprentice", "Hand Welder I · Hand Grinder I · Production Efficiency I",
            "Your first shift was scrapping a wreck for parts so a rescue ship could make its next call. The yard foreman taught you to weld from the frame out and record every repair the next crew would rely on.",
            [("hand-welder", 1), ("hand-grinder", 1), ("production", 1)]),
        new("Outpost Technician", "Solar Output I · Wind Output I · Battery Capacity I",
            "At a remote outpost, your roster followed the weather. You cleaned the arrays after dust storms, climbed the turbines when the wind dropped, and kept enough charge in reserve for the last ship home.",
            [("solar", 1), ("wind", 1), ("battery", 1)]),
        new("Relay Operator", "Communications I · Surface Observation I · Suit Logistics I",
            "You stood the night watch at a relay on the edge of traffic coverage. You logged weather, passed course corrections, and kept calling overdue crews long after their signals faded.",
            [("comms", 1), ("survey", 1), ("suit", 1)])
    ];

    internal static CharacterBackground? Find(string? name) => Options.FirstOrDefault(option => option.Name == name);
}
