namespace SE2TARIAN;

internal static class ColonyTrade
{
    internal const int QuantityLimit = 1_000_000;
    internal const decimal MaxStockKg = 100_000m;

    internal static int Demand(decimal unitPrice, decimal kgPerUnit, decimal stock, decimal funds)
    {
        if (unitPrice <= 0 || funds <= 0) return 0;
        decimal stockRoom = (kgPerUnit > 0 ? MaxStockKg / kgPerUnit : QuantityLimit) - stock;
        return (int)Math.Clamp(Math.Min(stockRoom, funds / unitPrice), 0, QuantityLimit);
    }
}
