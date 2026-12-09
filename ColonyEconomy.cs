namespace SE2TARIAN;

internal sealed record PendingShipPurchase(int Grid, int Station, long Player, int Credits, string Name);
internal sealed record YardLoan(Guid Id, long Player, string Ship, long Principal, long Balance, bool WorkStarted = false)
{
    internal const string Lender = "Clang Finance LTD";
}

internal sealed record ColonyLedger(int Treasury = 0, int Market = 0, int Wages = 0,
    double Seconds = 0, string Job = "", string LastReceipt = "", int[]? ClaimedSites = null,
    LivingColony? Living = null, ColonyFacility[]? Facilities = null, ColonyJournalEntry[]? Journal = null, ColonyBusinessState? Business = null, ColonyContractsState? Contracts = null, decimal MarketRemainder = 0, int? StarterSite = null, bool Opened = false, int? StarterProductionSite = null, bool WholesaleReserveFunded = false, decimal PeriodMarketSales = 0, string[]? MarketConnectorIds = null, int[]? PurchasedShipGrids = null, PendingShipPurchase? PendingShipPurchase = null, YardLoan? YardLoan = null,
    int EngineeringIncomeThisPeriod = 0);

internal readonly record struct ColonyCapacity(int Residents, int Housing, int Customers, int Food, int Powered, int Modules);

internal static class ColonyEconomy
{
    internal const int Period = 600;
    internal const int RevenueUnitsPerCredit = 10;
    internal const int CreditsPerPeriodCap = 800;
    internal const int MarketCap = 5_000_000;
    internal const int OpeningMarketReserve = 1_250_000;
    internal const int TreasuryCap = 20000;
    internal const double EngineeringCreditsPerSecond = .5;
    internal const int WageCap = 4000;
    internal static int AvailableMarketCap(ColonyLedger ledger) => MarketCap - (ledger.PendingShipPurchase?.Credits ?? 0);

    internal static ColonyLedger AccrueEngineeringIncome(ColonyLedger ledger, double elapsedSeconds)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds is <= 0 or > 4) return ledger;
        double seconds = ledger.Seconds + elapsedSeconds;
        int due = (int)(Math.Floor(seconds * EngineeringCreditsPerSecond) -
            Math.Floor(ledger.Seconds * EngineeringCreditsPerSecond));
        int credits = Math.Clamp(due, 0, Math.Max(0, TreasuryCap - ledger.Treasury));
        return ledger with { Seconds = seconds, Treasury = ledger.Treasury + credits,
            EngineeringIncomeThisPeriod = ledger.EngineeringIncomeThisPeriod + credits };
    }

    internal static int Bonus(int rank) => rank >= 10 ? 4 : rank >= 8 ? 3 : rank >= 5 ? 2 : rank >= 2 ? 1 : 0;

    internal static ColonyCapacity Measure(int homes, int farms, int shops, int plants, int habitation, int agriculture, int commerce, int utility)
    {
        int power = plants * (5 + Bonus(utility));
        int buildings = 1 + homes + farms + shops;
        int slots = Math.Max(0, power - 1);
        int poweredHomes = Math.Min(homes, slots);
        int poweredFarms = Math.Min(farms, Math.Max(0, slots - poweredHomes));
        int poweredShops = Math.Min(shops, Math.Max(0, slots - poweredHomes - poweredFarms));
        int housing = poweredHomes * (5 + Math.Min(3, Bonus(habitation)));
        int food = poweredFarms * (15 + 2 * Bonus(agriculture));
        int customers = poweredShops * (10 + (Bonus(commerce) * 3 + 1) / 2);
        return new(Math.Min(housing, food), housing, customers, food, Math.Min(buildings, power), buildings);
    }

    internal static int RevenueUnits(ColonyCapacity capacity, int administration)
    {
        if (capacity.Residents == 0) return 0;
        int upkeep = capacity.Powered * Math.Max(0, 25 - administration);
        return Math.Clamp(capacity.Residents * 170 + Math.Min(capacity.Residents, capacity.Customers) * 150 - upkeep,
            0, CreditsPerPeriodCap * RevenueUnitsPerCredit);
    }

    internal static ColonyLedger ClosePeriod(ColonyLedger ledger, int revenueUnits, int wageRate, int marketCustomers = 0,
        int regionalTradeCredits = 0, int serviceCredits = 0)
    {
        int credits = Math.Clamp(revenueUnits / RevenueUnitsPerCredit + regionalTradeCredits + serviceCredits, 0, CreditsPerPeriodCap);
        int marketShare = credits * 70 / 100;
        int wages = Math.Min(Math.Min(wageRate, marketShare / 4), WageCap - ledger.Wages);
        int marketMultiplier = ledger.WholesaleReserveFunded && marketCustomers > 0
            ? 4 + Math.Min(marketCustomers, 18) * 2 : 1;
        int marketIncome = marketMultiplier * marketShare - wages;
        return ledger with
        {
            Treasury = Math.Min(TreasuryCap, ledger.Treasury + credits - marketShare),
            Market = Math.Min(AvailableMarketCap(ledger), ledger.Market + marketIncome),
            PeriodMarketSales = 0,
            Wages = ledger.Wages + wages,
            Seconds = Math.Max(0, ledger.Seconds - Period),
            EngineeringIncomeThisPeriod = 0,
            LastReceipt = $"Period closed · {credits} CR converted · {wages} CR wages" +
                (regionalTradeCredits > 0 ? $" · {regionalTradeCredits:N0} CR simulated trade" : "") +
                (serviceCredits > 0 ? $" · {serviceCredits:N0} CR local output" : "") +
                (marketIncome > marketShare ? $" · {marketIncome - marketShare + wages:N0} CR regional trade income" : "")
        };
    }

    internal static ColonyLedger Open(ColonyLedger ledger, LivingColony population)
    {
        if (ledger.Opened) return ledger;
        int treasury = Math.Max(0, 300 - ledger.Treasury);
        int market = Math.Max(0, 200 - ledger.Market);
        var journal = ledger.Journal ?? [];
        if (treasury > 0 || market > 0)
            journal = journal.Append(new ColonyJournalEntry(population.Periods,
                [new("Treasury", treasury), new("Market", market), new("Settlement opening capital", -treasury - market)]))
                .TakeLast(100).ToArray();
        return ledger with { Opened = true, Living = population, Treasury = ledger.Treasury + treasury,
            Market = ledger.Market + market, Journal = journal };
    }

    internal static ColonyLedger FundBulkMarket(ColonyLedger ledger, long period)
    {
        if (ledger.WholesaleReserveFunded) return ledger;
        int deposit = Math.Max(0, OpeningMarketReserve - ledger.Market);
        var journal = ledger.Journal ?? [];
        if (deposit > 0)
            journal = journal.Append(new ColonyJournalEntry(period,
                [new("Market", deposit), new("Regional trade capital", -deposit)]))
                .TakeLast(100).ToArray();
        return ledger with { WholesaleReserveFunded = true, Market = ledger.Market + deposit, Journal = journal };
    }

    internal static ColonyLedger ReserveShipPurchase(ColonyLedger ledger, PendingShipPurchase sale)
    {
        if (ledger.PendingShipPurchase is not null || sale.Grid < 0 || sale.Station < 0 || sale.Grid == sale.Station ||
            sale.Player == 0 || sale.Credits < 1 || sale.Credits > ledger.Market ||
            ledger.PurchasedShipGrids?.Contains(sale.Grid) == true)
            return ledger;
        return ledger with { Market = ledger.Market - sale.Credits, PendingShipPurchase = sale };
    }

    internal static ColonyLedger ResolveShipPurchase(ColonyLedger ledger, bool removed)
    {
        if (ledger.PendingShipPurchase is not { } sale) return ledger;
        if (!removed)
            return ledger with { Market = checked(ledger.Market + sale.Credits), PendingShipPurchase = null };
        var entry = new ColonyJournalEntry(ledger.Living?.Periods ?? 0,
            [new("Market", -sale.Credits), new("Hull recycling", sale.Credits)]);
        return ledger with { PendingShipPurchase = null, PurchasedShipGrids = [.. ledger.PurchasedShipGrids ?? [], sale.Grid],
            Journal = (ledger.Journal ?? []).Append(entry).TakeLast(100).ToArray(),
            LastReceipt = $"Colony bought {sale.Name} for {sale.Credits:N0} CR." };
    }
}
