namespace SE2TARIAN;

internal sealed record FactoryTarget(Guid Recipe, int Quantity, bool Project, bool Complete = false,
    bool Construction = false, int? ConstructionRunsRemaining = null);
internal sealed record FactoryRecord(Guid Id, int Grid, string Machine, string Name, string? StockContainer,
    List<FactoryTarget> Targets, string? BlockKey = null);
internal sealed record ShipyardRecord(int Slot, int Grid, string Name);
internal sealed record ShipRegistration(int Serial, int Grid, int ShipyardGrid, string Name, string Class,
    long Owner, long? Faction)
{
    public string RegistryId => $"TAR-{Serial:0000}";
}
internal sealed record IndustryState(int Revision, List<FactoryRecord> Factories, List<ShipyardRecord>? Shipyards = null,
    List<ShipRegistration>? Ships = null)
{
    public static IndustryState Empty() => new(0, []);
}
