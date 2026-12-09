using System.Globalization;
using System.Text.RegularExpressions;

namespace Tarian.Companion;

internal sealed record IffVector(double X, double Y, double Z)
{
    internal double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public static IffVector operator -(IffVector left, IffVector right) =>
        new(left.X - right.X, left.Y - right.Y, left.Z - right.Z);
}

internal sealed record IffFaction(int Id, string Name, string Abbreviation, long? GameId,
    string Relationship, bool Registered, string Notes);
internal sealed record IffVessel(Guid Id, string Name, int Type, int Size, int Faction, int? GridId,
    string Flight, string Callsign, bool Military, string? Declared, string? Emergency, DateTimeOffset Registered,
    string Notes, IffVector? Position = null, IffVector? Velocity = null, DateTimeOffset? Seen = null, long? OwnerId = null,
    string? Verification = null, string? Iff = null, string? ObservedName = null)
{
    public string? AssignedSquawk => IffCatalog.Build(Type, Size, Faction);
    public string? TransmittedSquawk => Emergency ?? Declared ?? AssignedSquawk;
}

internal sealed record IffContact(string Id, string Name, int? GridId, string State, string Iff,
    string Verification, string? Squawk, bool Emergency, bool Military, bool Simulated, IffVector? Position,
    IffVector? Velocity, IffVector? Relative, IffVector? RelativeVelocity, double? Heading, double? Distance,
    string? Faction, string? Condition, DateTimeOffset Seen, string? Registration, string? Advisory,
    string? Callsign = null, string? Flight = null, long? GameFactionId = null, long? OwnerId = null, bool ManualHostile = false)
{
    internal bool IsStatic => string.Equals(Condition, "Static", StringComparison.OrdinalIgnoreCase);
}

internal sealed record IffSettings(bool AutoQra = false, double Range = 2000, string Filter = "All",
    string[]? LightGroups = null, bool ShowStaticGrids = false, bool? DefconAutoQra = null)
{
    internal bool DefconScrambleEnabled => DefconAutoQra ?? true;
}
internal sealed record IffEvent(DateTimeOffset Time, string Contact, string Message);
internal sealed record IffView(IffContact[] Contacts, IffVessel[] Vessels, IffFaction[] Factions,
    IffSettings Settings, IffEvent[] History, DefconStatus? Defcon = null);
internal sealed record QraView(bool Active, string? Reason, DateTimeOffset? Since, string Audio, int Lights, int Displays);

internal static partial class IffCatalog
{
    internal static readonly Dictionary<int, string> Types = new()
    {
        [0] = "Unclassified vessel", [1] = "Personal spacecraft", [2] = "Passenger transport",
        [3] = "Civilian shuttle", [4] = "Civilian utility vessel", [5] = "Exploration vessel", [6] = "Scientific research vessel",
        [10] = "General freighter", [11] = "Bulk cargo transport", [12] = "Container transport", [13] = "Fuel tanker",
        [14] = "Logistics support vessel", [15] = "Tugboat", [16] = "Courier vessel",
        [20] = "Industrial utility vessel", [21] = "Mining vessel", [22] = "Refinery vessel", [23] = "Construction vessel",
        [24] = "Salvage vessel", [25] = "Mobile manufacturing vessel", [26] = "Industrial support vessel",
        [30] = "Emergency response vessel", [31] = "Search and rescue vessel", [32] = "Medical vessel",
        [33] = "Fire and rescue vessel", [34] = "Police vessel", [35] = "Customs and border patrol", [36] = "Recovery vessel",
        [40] = "Fighter", [41] = "Interceptor", [42] = "Bomber", [43] = "Attack craft", [44] = "Reconnaissance craft",
        [45] = "Military transport", [46] = "Electronic warfare craft", [47] = "Gunship", [48] = "Military training craft",
        [50] = "Patrol vessel", [51] = "Corvette", [52] = "Frigate", [53] = "Destroyer", [54] = "Cruiser",
        [55] = "Battleship", [56] = "Carrier", [57] = "Dreadnought", [58] = "Naval command vessel", [59] = "Fleet support vessel",
        [60] = "Government transport", [61] = "Diplomatic vessel", [62] = "Presidential transport",
        [63] = "Intelligence vessel", [64] = "Strategic command vessel",
        [70] = "General-purpose drone", [71] = "Mining drone", [72] = "Cargo drone", [73] = "Reconnaissance drone",
        [74] = "Combat drone", [75] = "Construction drone",
        [80] = "Civilian station", [81] = "Commercial station", [82] = "Industrial station", [83] = "Military installation",
        [84] = "Orbital shipyard", [85] = "Defence platform", [86] = "Navigation beacon", [87] = "Communications relay",
        [90] = "Experimental vessel", [91] = "Prototype vessel", [92] = "Training vessel", [93] = "Decommissioned vessel",
        [99] = "Unknown vessel"
    };
    internal static readonly Dictionary<int, string> Sizes = new()
    {
        [0] = "Unclassified", [1] = "Light", [2] = "Medium", [3] = "Heavy", [4] = "Super-heavy",
        [5] = "Capital", [6] = "Supercapital", [7] = "Megastructure", [8] = "Reserved", [9] = "Unknown"
    };
    internal static readonly Dictionary<string, string> Emergencies = new(StringComparer.Ordinal)
    {
        ["77000"] = "General emergency", ["76000"] = "Communications failure", ["75000"] = "Vessel hijacking",
        ["74000"] = "Critical propulsion failure", ["73000"] = "Critical power failure", ["72000"] = "Life-support failure",
        ["71000"] = "Uncontrolled vessel", ["70000"] = "Emergency assistance requested"
    };
    internal static readonly string[] Relationships = ["Friendly", "Allied", "Neutral", "Unknown", "Hostile"];

    internal static string Classify(bool friendly, bool nativeHostile, string? verifiedRelationship, bool hasOwner = true) =>
        friendly ? "Friendly" : nativeHostile ? "Hostile" :
        Relationships.FirstOrDefault(value => value.Equals(verifiedRelationship, StringComparison.OrdinalIgnoreCase)) ?? (hasOwner ? "Unknown" : "Neutral");

    internal static string TrackState(TimeSpan age) => age.TotalSeconds >= 30 ? "Lost" :
        age.TotalSeconds >= 6 ? "Stale" : "Active";

    internal static (int Offset, int Count) CivilianAtcWindow(int total, long ticks)
    {
        int count = Math.Min(total, 4);
        int offset = (int)((Math.Max(0, ticks) / 3000) % (total - count + 1));
        return (offset, count);
    }

    internal static bool ValidFaction(int faction) => faction is >= 0 and <= 79 or 99;
    internal static string? Build(int type, int size, int faction)
    {
        if (!Types.ContainsKey(type) || !Sizes.ContainsKey(size) || size == 8 || !ValidFaction(faction)) return null;
        string code = FormattableString.Invariant($"{type:D2}{size}{faction:D2}");
        return Emergencies.ContainsKey(code) ? null : code;
    }

    internal static bool TryDecode(string? code, out int type, out int size, out int faction)
    {
        type = size = faction = 0;
        if (code is not { Length: 5 } || code.Any(ch => ch is < '0' or > '9')) return false;
        type = int.Parse(code.AsSpan(0, 2), CultureInfo.InvariantCulture);
        size = code[2] - '0';
        faction = int.Parse(code.AsSpan(3, 2), CultureInfo.InvariantCulture);
        return Build(type, size, faction) == code;
    }

    internal static string Decode(string code)
    {
        if (Emergencies.TryGetValue(code, out var emergency)) return emergency;
        return TryDecode(code, out var type, out var size, out var faction)
            ? $"{Types[type]} · {Sizes[size]} · faction {faction:D2}" : "Invalid or reserved squawk";
    }

    internal static string Digits(string code) => string.Join(" ", code.Select(ch => ch switch
    {
        '0' => "zero", '1' => "one", '2' => "two", '3' => "three", '4' => "four",
        '5' => "five", '6' => "six", '7' => "seven", '8' => "eight", '9' => "nine",
        _ => ch.ToString()
    }));

    // Bracketed squawks work anywhere in a grid name; older declarations still resolve.
    internal static string? ShipSquawk(string name)
    {
        var bracket = SquawkBracket().Match(name);
        if (bracket.Success) return bracket.Groups[1].Value;
        var tag = SquawkTag().Match(name);
        if (tag.Success) return tag.Groups[1].Value;
        var suffix = SquawkSuffix().Match(name);
        return suffix.Success ? suffix.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\[([0-9]{5})\]", RegexOptions.CultureInvariant)]
    private static partial Regex SquawkBracket();

    [GeneratedRegex(@"\[(?:IFF|SQUAWK)\s+([^\]\s]+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SquawkTag();

    [GeneratedRegex(@"(?:^|\s|\[)([0-9]{5})\]?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SquawkSuffix();
}
