namespace SE2TARIAN;

internal static class TagReference
{
    internal sealed record Entry(string Group, string Tag, string Place, string Purpose);

    internal static readonly (string View, string Tag)[] ShipTags =
    [
        ("Flight", "[Flight LCD]"), ("Power", "[Power LCD]"), ("Safety", "[Safety LCD]"),
        ("Cargo", "[Cargo LCD]"), ("Mining", "[Mining LCD]"), ("Docking", "[Docking LCD]"),
        ("Landing", "[Landing LCD]"), ("Radar", "[Radar LCD]"), ("TCAS", "[TCAS LCD]"),
        ("GPWS", "[GPWS LCD]"), ("Traffic & terrain", "[Traffic Terrain LCD]"), ("Squawk", "[Squawk LCD]"), ("ATC", "[ATC LCD]"), ("Turnaround", "[Turnaround LCD]"),
        ("Preflight", "[Preflight LCD]")
    ];
    internal const string StockValueLcd = "[Stock Value LCD]";
    internal const string OreLcd = "[Ore LCD]";
    internal const string IngotsLcd = "[Ingots LCD]";
    internal const string ComponentsLcd = "[Components LCD]";
    internal static readonly (string View, string Tag)[] BaseTags =
    [
        ("Base power", "[BM POWER]"),
        ("Base storage", "[BM STORAGE]"),
        ("Base production", "[BM PRODUCTION]"),
        ("Base supplies", "[BM SUPPLIES]"),
        ("Base berths", "[BM BERTHS]")
    ];

    internal static readonly (string View, string Tag)[] IffTags =
    [
        ("Traffic", "[Traffic LCD]"), ("Civilian ATC", "[Civilian ATC LCD]"),
        ("Military IFF", "[Military IFF LCD]"), ("Tactical contacts", "[Tactical LCD]"),
        ("Transponder", "[Transponder LCD]"), ("Emergency contacts", "[Emergency Contacts LCD]"),
        ("QRA emergency", "[QRA LCD]"), ("IFF diagnostics", "[IFF Diagnostics LCD]"),
        ("DEFCON", "[DEFCON LCD]")
    ];
    internal static readonly (string View, string Tag)[] StationTags =
    [
        ("Base", "[BM]"), .. BaseTags, ("Colony treasury", "[Treasury LCD]"), ("Port ATC", "[Port ATC LCD]"), ("Factory", "[Factory LCD]"),
        ("Research", "[Research LCD]"),
        ("Shipyard quote", "[Shipyard LCD]"), ("Shipyard build", "[Shipyard Build LCD]"),
        ("Shipyard progress", "[Shipyard Progress LCD]"),
        ("Shipyard ores", "[Shipyard Ore LCD]"), ("Shipyard ingots", "[Shipyard Ingots LCD]"),
        ("Shipyard parts", "[Shipyard Parts LCD]"),
        ("Character", "[Character LCD]"), .. IffTags
    ];

    private static readonly Entry[] Setup =

    [
        new("Base", "[Auto Close]", "Owned or registered colony door", "Closes five seconds after fully opening."),
        new("Colony", "[Town Hall]", "Owned static grid name or finished functional block", "A working, owned Town Hall commissions a sandbox settlement."),
        new("Colony", "[Colony]", "Static grid name", "Install a working control or button panel. Detects housing by beds, seats or respawn blocks, and energy by solar panels or wind turbines."),
        new("Colony", "[Colony] [Farm]", "Static grid name", "Use this name for virtual farms with ordinary cargo storage."),
        new("Colony", "[Colony] [Shop]", "Static grid name", "Add a [Trade Stock] container with ingots or components."),
        new("Colony", "[Market]", "Finished functional block", "Opens physical trade when the settlement has shop capacity and trade stock."),
        new("Colony", "[Trade Stock]", "Cargo container", "Keeps sale stock and receives ore sold by the player. Combine with [Ore] to feed smelters."),
        new("Colony", "[Market Berth]", "Connector on market grid", "Dock one owned ship here for bulk trades."),
        new("Colony", "[Trade Cargo]", "Ship cargo container", "Opt this ship inventory into Buy to ship and Sell from ship."),
        new("Colony", "[Market Production]", "Smelter or assembler", "Runs real batches from delivered materials and stocks the colony market with finished output."),
        new("Colony", "[Factory Feed]", "Cargo on a [Colony] grid", "Accepts ore deliveries for market smelters and assemblers."),
        new("Colony", "[Warehouse]", "Cargo container tagged [Trade Stock]", "Registers the colony warehouse after the market berth stage."),
        new("Industry", StockValueLcd, "LCD block", "Values ore, ingots and components stored on the LCD's grid without cockpit telemetry."),
        new("Industry", OreLcd, "LCD block", "Shows ore inventory and value on this grid."),
        new("Industry", IngotsLcd, "LCD block", "Shows ingot inventory and value on this grid."),
        new("Industry", ComponentsLcd, "LCD block", "Shows component inventory and value on this grid."),
        new("Industry", "[Shipyard]", "Owned, powered antenna", "Scans unfinished and damaged ships within 500 m. Shipyard Engineering I unlocks paid yard work."),
        new("Industry", "[Factory]", "Parts production block", "Registers a compatible production machine."),
        new("Industry", "[Smelter]", "Smelter or refinery", "Registers a compatible ore processing machine."),
        new("Industry", "[Ore]", "Cargo container", "Sorting destination for ores."),
        new("Industry", "[Ingots]", "Cargo container", "Sorting destination for refined materials."),
        new("Industry", "[Components]", "Cargo container", "Sorting destination and factory component storage."),
        new("Port", "[Berth Sign:A03]", "Station LCD", "Shows live status for connector [Berth] A03 on the same grid."),
        new("Port", "[Berth Red:A03]", "Top light panel", "Stop, unavailable, or QRA scramble for berth A03."),
        new("Port", "[Berth Amber:A03]", "Middle light panel", "Servicing or preflight for berth A03."),
        new("Port", "[Berth Green:A03]", "Bottom light panel", "Available or cleared for takeoff for berth A03."),
        new("Port", "[Tower:Barn Control]", "Station grid name", "Sets the tower callsign. Replace Barn Control with your own."),
        new("Port", "[Berth]", "Station connector", "Gives a connector priority for approach assignment."),
        new("Port", "[Faction Port]", "Station grid name", "Allows approach calls for the station owner's faction."),
        new("Port", "[No Cargo]", "Station grid name", "Disables timed cargo service at this port."),
        new("Ship", "[APU]", "Battery", "Keeps a standby battery available while parked."),
        new("Ship", "[Civilian]  [Freight]  [Military]", "Ship grid name", "Selects a ship lighting preset. Use one tag."),
        new("Ship", "[Passenger]", "Ship grid name", "Uses passenger boarding and disembarkation procedures."),
        new("Ship", "[Mining]", "Ship grid name", "Uses ore offload and drill servicing procedures."),
        new("Ship", "[Survey]", "Ship grid name", "Uses survey handover procedures."),
        new("Ship", "[Military] [Fighter]", "Ship grid name", "Selects the fighter flight operations preset."),
        new("Ship", "[21301]", "Ship grid display name", "Declares a five-digit squawk from anywhere in the grid name."),
        new("Ship", "[Military] [Escort]", "Ship grid name", "Uses the escort turnaround preset."),
        new("Ship", "[Military] [Fleet Logistics]", "Ship grid name", "Uses the fleet supply turnaround preset."),
        new("Ship", "[Military] [Recovery]", "Ship grid name", "Uses the military recovery turnaround preset."),
        new("Alerts", "[TA]", "Sound block", "Plays the selected sound when turnaround advances."),
        new("Alerts", "[GPWS]", "Sound block", "Fallback sound for ground proximity alerts."),
        new("Alerts", "[GPWS PULL UP]", "Sound block", "Dedicated pull-up alert."),
        new("Alerts", "[GPWS SINK RATE]", "Sound block", "Dedicated excessive descent alert."),
        new("Alerts", "[GPWS TERRAIN]", "Sound block", "Dedicated terrain alert."),
        new("Alerts", "[HOSTILE]", "Sound block", "Dedicated hostile contact alert."),
        new("Alerts", "[QRA LCD]", "Owned LCD name", "Overrides normal content while QRA is active. Keep the normal role tag as well."),
        new("Alerts", "[Strobe]", "Light block", "Strobe lighting for the ship preset."),
        new("Alerts", "[Warning Light]", "Light block", "General ship warning light."),
        new("Alerts", "[Hostile Light]", "Light block", "Hostile contact warning light."),
        new("Alerts", "[GPWS Light]", "Light block", "Terrain warning light."),
        new("Alerts", "[TCAS Light]", "Light block", "Traffic warning light.")
    ];

    internal static IEnumerable<Entry> Search(string? search)
    {
        string term = search?.Trim() ?? "";
        return Setup
            .Concat(ShipTags.Select(x => new Entry("Ship LCDs", x.Tag, "Ship LCD", $"Shows {x.View} on the piloted ship.")))
            .Concat(StationTags.Select(x => new Entry("Station LCDs", x.Tag, "Station LCD", x.Tag == "[BM]" ? "Rotates through power, storage, production, supplies, and berths." : $"Shows {x.View}.")))
            .Where(x => $"{x.Group} {x.Tag} {x.Place} {x.Purpose}".Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
