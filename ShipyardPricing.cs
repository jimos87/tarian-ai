namespace SE2TARIAN;

internal enum YardPayment { Standard, Economy, Loan }

internal readonly record struct YardMaterialValue(decimal Retail, decimal Payout, bool Partial)
{
    internal static YardMaterialValue From(IEnumerable<(Guid Item, int Units)> parts)
    {
        decimal retail = 0;
        bool partial = false;
        foreach (var (item, units) in parts)
        {
            if (CommodityPricing.KeenValue(item, units) is decimal value) retail += value;
            else if (units > 0) partial = true;
        }
        return new(retail, CommodityPricing.KeenStationPayout(retail) ?? 0, partial);
    }
}

internal readonly record struct ShipyardPricing(long Credits, int Seconds)
{
    public const int RequiredResearchRank = 1;
    internal const decimal LoanInterestRate = 2.50m;
    internal static int BuybackOffer(decimal conditionValue) =>
        (int)Math.Clamp(decimal.Floor(conditionValue * 0.60m), 0, int.MaxValue);

    public static ShipyardPricing Estimate(double dryKg, int remainingBlocks, YardMaterialValue materials)
    {
        double tonnes = dryKg / 1000;
        long fee = checked((long)Math.Ceiling(Math.Max(25m + 5m * remainingBlocks, materials.Payout * 0.20m)));
        return new(fee,
            checked((int)Math.Ceiling(30 + 4 * tonnes + remainingBlocks)));
    }

    internal ShipyardPricing ForPayment(YardPayment payment) => payment switch
    {
        YardPayment.Economy => new((long)Math.Ceiling(Credits * 0.55m), checked(Seconds * 2)),
        YardPayment.Loan => new(0, Seconds),
        _ => this
    };

    internal long LoanTotal => checked((long)Math.Ceiling(Credits * (1 + LoanInterestRate)));
}
