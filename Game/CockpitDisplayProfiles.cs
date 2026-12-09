using Keen.VRage.DCS.Components;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static partial class CockpitDisplays
{
    private static readonly Page[] CommonPages = [Page.Flight, Page.TrafficTerrain, Page.Squawk, Page.Departure, Page.Cruise, Page.Atc];
    private static readonly Page[] UtilityPages = [.. CommonPages, Page.Power, Page.Docking, Page.Landing];
    private static readonly Page[] MinerPages = [.. CommonPages, Page.Mining, Page.Docking, Page.Cargo];
    private static readonly Page[] FreightPages = [.. CommonPages, Page.Cargo, Page.Docking, Page.Endurance];
    private static readonly Page[] ShuttlePages = [.. CommonPages, Page.Landing, Page.Docking, Page.Endurance];
    private static readonly Page[] MilitaryPages = [.. CommonPages, Page.Tactical, Page.Readiness, Page.Docking];
    private static readonly Page[] MilitaryFreightPages = [.. CommonPages, Page.Tactical, Page.Cargo, Page.Docking];
    private static readonly Page[] ConstructionPages = [.. CommonPages, Page.WorkOrder, Page.Cargo, Page.Docking];
    private static readonly Page[] SalvagePages = [.. CommonPages, Page.Docking, Page.Cargo, Page.Endurance];
    private static readonly Page[] ExplorerPages = [.. CommonPages, Page.Survey, Page.Endurance, Page.Radar];
    private static readonly Page[] RescuePages = [.. CommonPages, Page.Response, Page.Landing, Page.Docking];

    private static Page[] Profile(string gridName, string? squawk)
    {
        if (!IffCatalog.TryDecode(squawk, out int type, out _, out _) || type is 0 or 99)
            IffCatalog.TryDecode(IffCatalog.ShipSquawk(gridName), out type, out _, out _);

        return type switch
        {
            21 or 71 => MinerPages,
            45 or 59 => MilitaryFreightPages,
            >= 40 and <= 58 or 64 or 74 or 83 or 85 => MilitaryPages,
            >= 10 and <= 16 or 72 => FreightPages,
            2 or 3 or 60 or 61 or 62 => ShuttlePages,
            23 or 75 or 84 => ConstructionPages,
            24 or 36 => SalvagePages,
            5 or 6 or 63 or 73 => ExplorerPages,
            >= 30 and <= 35 => RescuePages,
            _ when gridName.Contains("[Military]", StringComparison.OrdinalIgnoreCase) => MilitaryPages,
            _ when gridName.Contains("[Mining]", StringComparison.OrdinalIgnoreCase) ||
                   gridName.Contains("[Miner]", StringComparison.OrdinalIgnoreCase) => MinerPages,
            _ when gridName.Contains("[Freight]", StringComparison.OrdinalIgnoreCase) => FreightPages,
            _ => UtilityPages
        };
    }

    internal static bool UsesPage(Entity cockpit, string name, string? squawk, Page page)
    {
        var profile = Profile(name, squawk);
        if (!Selections.TryGetValue(cockpit, out var selection))
            return false;

        int index = Array.IndexOf(profile, page);
        return index >= 0 && (selection.Page == page ||
            index >= CommonPages.Length && index - CommonPages.Length < selection.SurfaceCount - 3);
    }

    private static InstrumentPanel TrafficTerrainPage(EngineeringSnapshot sample, bool gpws, bool tcas)
    {
        var ground = gpws ? sample.GroundWarning : ShipGroundWarning.Warning.None;
        var traffic = tcas ? sample.Traffic : null;
        bool terrainAlert = ground is ShipGroundWarning.Warning.PullUp or ShipGroundWarning.Warning.SinkRate
            or ShipGroundWarning.Warning.TerrainAhead or ShipGroundWarning.Warning.LowClearance;
        bool urgent = ground == ShipGroundWarning.Warning.PullUp || traffic is { Resolution: not "TRAFFIC" };
        string terrainStatus = !gpws ? "Off" : terrainAlert ? ShipGroundWarning.Label(ground) : "Monitoring";
        string trafficStatus = !tcas ? "Off" : traffic?.Resolution ?? "Monitoring";
        return new("TCAS / GPWS", ground == ShipGroundWarning.Warning.PullUp ? terrainStatus :
            traffic?.Resolution ?? (terrainAlert ? terrainStatus : "MONITORING"),
            traffic is null ? null : $"{traffic.Vessel} · {traffic.Range:N0} m",
            [new("TCAS", trafficStatus), new("GPWS", terrainStatus)],
            Tone: urgent ? "danger" : terrainAlert || traffic is not null ? "caution" : "normal");
    }

    private static InstrumentPanel SquawkPage(EngineeringSnapshot sample, string? code)
    {
        bool classified = IffCatalog.TryDecode(code, out int type, out int size, out _);
        return new("SQUAWK / TRANSPONDER", code ?? "NOT SET", sample.GridName,
            classified ? [new("Vessel type", IffCatalog.Types[type]), new("Size", IffCatalog.Sizes[size])] :
            [new("Set identity", "Tarian · MAP · IFF & Traffic")],
            Tone: code is not null && IffCatalog.Emergencies.ContainsKey(code) ? "danger" : "normal");
    }

    private static InstrumentPanel TacticalPage(EngineeringSnapshot sample) =>
        new("TACTICAL IFF", sample.Hostile is null ? "MONITORING" : "HOSTILE CONTACT",
            sample.Hostile?.Name, sample.Hostile is { } contact ? [new("Range", $"{contact.Range:N0} m")] : [],
            Tone: sample.Hostile is null ? "normal" : "danger");

    private static InstrumentPanel ReadinessPage(EngineeringSnapshot sample) =>
        new("SHIP READINESS", sample.Departure?.Unfinished is > 0 ? "CHECK AIRFRAME" : "SYSTEM STATUS", sample.GridName,
            [new("Battery", Number(sample.Departure?.Battery, "P0")),
             new("Hydrogen", Number(sample.HydrogenFraction, "P0")),
             new("Unfinished blocks", Number(sample.Departure?.Unfinished, "N0")),
             new("Lift TWR", Number(sample.Flight.LiftRatio, "0.00"))]);

    private static InstrumentPanel WorkOrderPage(EngineeringSnapshot sample) =>
        new("CONSTRUCTION SUPPORT", "VESSEL STATUS", sample.GridName,
            [new("Cargo aboard", Number(sample.CargoKg / 1000, "N2", " t")),
             new("Lift margin", Number(sample.Flight.AdditionalLiftKg, "N0", " kg")),
             new("Work orders and parts", "Tarian · DATA · Industry")]);

    private static InstrumentPanel SurveyPage(EngineeringSnapshot sample) =>
        RadarPage(sample.Terrain) with { Title = "SURVEY / TERRAIN" };

    private static InstrumentPanel EndurancePage(EngineeringSnapshot sample) =>
        new("ENDURANCE", Number(sample.Departure?.Battery, "P0", " battery"), sample.GridName,
            [new("Hydrogen", Number(sample.HydrogenFraction, "P0")), new("Oxygen", Number(sample.OxygenFraction, "P0")),
             new("Power draw", Number(sample.BatteryDischargeMW, "N2", " MW"))]);

    private static InstrumentPanel ResponsePage(EngineeringSnapshot sample) =>
        new("RESPONSE / RECOVERY", sample.Departure?.Secured == true ? "SECURED" : "STANDBY", sample.Departure?.Turnaround?.Berth,
            [new("Oxygen", Number(sample.OxygenFraction, "P0")), new("Lift TWR", Number(sample.Flight.LiftRatio, "0.00"))]);
}
