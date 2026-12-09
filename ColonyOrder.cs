namespace SE2TARIAN;

internal enum ColonyOrderStage { Loading, Delivery, Paid, Commissioned }

internal sealed record ColonyOrder(int Depot, int Outpost, double DepotStart, double OutpostStart, ColonyOrderStage Stage,
    bool NamedContainers = false)
{
    public const int Quantity = 20;
    public const int Payout = 100;
    public const int KitPrice = 100;
    public const string DepotContainer = "TARIAN Depot";
    public const string ReceivingContainer = "TARIAN Receiving";
    public bool NeedsNamedRestart => !NamedContainers && Stage is ColonyOrderStage.Loading or ColonyOrderStage.Delivery;
    public int Balance => Stage == ColonyOrderStage.Paid ? Payout : 0;

    public ColonyOrder Observe(double depot, double outpost)
    {
        if (Stage == ColonyOrderStage.Loading && DepotStart - depot >= Quantity)
            return this with { Stage = ColonyOrderStage.Delivery };
        if (Stage == ColonyOrderStage.Delivery && DepotStart - depot >= Quantity && outpost - OutpostStart >= Quantity)
            return this with { Stage = ColonyOrderStage.Paid };
        return this;
    }

    public ColonyOrder BuyKit() => Stage == ColonyOrderStage.Paid && Balance >= KitPrice
        ? this with { Stage = ColonyOrderStage.Commissioned } : this;

    public bool CanFollow(ColonyOrder? previous) => previous is null || previous.NeedsNamedRestart && NamedContainers
        ? Stage == ColonyOrderStage.Loading && (NamedContainers || Depot != Outpost) && DepotStart >= Quantity && OutpostStart >= 0 &&
            double.IsFinite(DepotStart) && double.IsFinite(OutpostStart)
        : (previous with { Stage = Stage }) == this && (int)Stage == (int)previous.Stage + 1;
}
