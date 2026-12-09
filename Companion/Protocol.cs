using SE2TARIAN.Game;

namespace Tarian.Companion;

internal static class Protocol
{
    public const string Pipe = "Tarian.SE2.Companion.v1";
}
internal sealed record Choice(string Id, string Name, string? BuildKey = null)
{
    public override string ToString() => Name;
}
internal sealed record Machine(Guid Id, string Name, string Status, Recipe[] Recipes);
internal sealed record Recipe(Guid Id, string Name, string Detail);
internal sealed record Vessel(string Id, string Name, double DryKg, double Gravity, double? Lift,
    double? Forward, string Power, ShipCargoPlanning.Hold[] Holds,
    double? DetectedGravity = null, double? RatedDrawKw = null, int? Blocks = null, int? Projected = null, string? BuildKey = null);
internal sealed record Status(string? World, string Base, string Logistics, string Yard, string Research,
    Machine[] Machines, Vessel[] Vessels, ShipCargoPlanning.Cargo[] Cargo,
    ShipCargoPlanning.Container[] Containers, Choice[] Skills, Choice[] Yards, Choice[] Targets, string? NamingSession = null, CargoLoadingView? Loading = null, DepartureView? Departure = null, QualificationView[]? Qualifications = null, JourneyView? Journey = null, ColonyView? Colony = null, IffView? Iff = null, QraView? Qra = null);
internal sealed record ColonyListing(Guid Id, string Name, bool SellsToColony, int Stock, int Demand, int Price, decimal? CreditsPerTonne = null, decimal Retail = 0, decimal Buyback = 0, decimal? KeenUnitPrice = null);
internal sealed record ColonyView(string Name, string State, int Residents, int Housing, int Food, int Customers, int Powered, int Modules,
    int Treasury, int Market, int Wages, string Job, int NextPeriod, string Notice, string Receipt, Choice[] Jobs, ColonyListing[] Listings,
    ColonySimulationView? Simulation = null, SE2TARIAN.ColonyBusinessView? Business = null, SE2TARIAN.ColonyContractsView? Contracts = null);
internal sealed record ColonySimulationView(int Happiness, int Defcon, int Water, int Oxygen, int EmploymentSlots,
    int Condition, SE2TARIAN.ColonyDevelopment Development, SE2TARIAN.ColonyFacility[] Facilities, SE2TARIAN.ColonyJournalEntry[] Journal, int Commerce = 0, string? Incident = null,
    bool Established = false, int PeriodGdp = 0, long LifetimeGdp = 0, int ProductionBonus = 0);
internal sealed record JourneyView(string Phase, string Guidance, string[] ActiveObjectives);
internal sealed record QualificationView(string Name, string Training, int Level, int Required, string Work);
internal sealed record AboardCargo(Guid Item, string Name, double Units, double? OreKg = null, decimal? BuybackValue = null, decimal? KeenValue = null);
internal sealed record MiningWorkOrder(string Ship, string Yard, string[] Ore, bool Partial);
internal sealed record DepartureView(string Ship, double? MassKg, double? Lift, bool? InGravity, double LiftTarget,
    double? Battery, double? Hydrogen, bool NeedsHydrogen, bool ConnectorLocked, bool Secured,
    int? Unfinished, bool CargoScanComplete, string[] Holds, AboardCargo[] Cargo, TurnaroundDock? Turnaround = null, FlightTrack? Flight = null, string[]? RecentOre = null, DetectedShipClass? Classification = null, string? IffIdentity = null, string? IffSquawk = null, decimal? MinedBuybackValue = null, MiningWorkOrder? MiningOrder = null);
internal sealed record DetectedShipClass(string WeightBand, double DryTonnes, int Drills, int Welders, int Grinders, int Weapons)
{
    public string Role => (Drills > 0, Welders > 0, Grinders > 0) switch
    {
        (true, false, false) => "Miner",
        (false, true, false) => "Construction vessel",
        (false, false, true) => "Salvage vessel",
        (false, false, false) => Weapons > 0 ? "Armed vessel" : "General-purpose vessel",
        _ => "Multipurpose work vessel"
    };

    internal static DetectedShipClass From(double dryKg, int drills, int welders, int grinders, int weapons) =>
        new(dryKg < 20000 ? "Light" : dryKg < 100000 ? "Medium" : dryKg < 500000 ? "Heavy" : "Capital",
            dryKg / 1000, drills, welders, grinders, weapons);
}
internal sealed record FlightTrack(double X, double Y, double Z, double? SpeedKph, ApproachCall? Approach, double? ClimbMetresPerSecond = null, string? Mode = null);
internal sealed record ApproachCall(string Station, string Berth, double DistanceMetres, bool Available, string? Controller = null, bool CargoService = true);
internal sealed record TurnaroundDock(string Berth, double ElapsedSeconds, int Seats, int Seated, CargoLoadingView? Loading, string? Id = null, string? Phase = null, TurnaroundStage? Stage = null, PreflightCheck[]? Checklist = null, string? Controller = null, bool CargoService = true, string? Preset = null, string? Notice = null, bool ExtendedDockingScheduled = false, bool ClearedForTakeoff = false, string? BerthConnectorId = null, bool HoldsOverridden = false);
internal sealed record PreflightCheck(string Name, string Reading, string? Blocker = null);
internal sealed record TurnaroundStage(string Name, int Seconds, int Duration, string? Hold = null);
internal sealed record CargoLoadLine(Guid Item, double Units);
internal sealed record CargoLoadProgress(Guid Id, string Name, double Wanted, double Loaded);
internal sealed record CargoLoadingView(Choice[] Berths, string? Berth, string State, CargoLoadProgress[] Lines, bool Active = false, double? RemainingKg = null, double? RateKgPerSecond = null, bool Unload = false);
internal sealed record Request(string Action, string? World = null, Guid Machine = default, Guid Recipe = default,
    int Quantity = 0, int Yard = 0, string? Value = null, string? Name = null, long? Credits = null, CargoLoadLine[]? Manifest = null,
    IffVessel? Vessel = null, IffFaction? Faction = null, IffSettings? IffSettings = null);
internal sealed record Response(Status? Status, string Message)
{
    public long? QuoteCredits { get; init; }
    public string? QuoteTarget { get; init; }
    public double? WalletCredits { get; init; }
}
