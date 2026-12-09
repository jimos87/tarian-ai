namespace SE2TARIAN;

internal sealed record LivingColony(int Population, int Happiness, long Periods = 0, int Commerce = 0,
    ColonyIncident? Incident = null, long NextIncidentPeriod = 0, int BlackoutPeriods = 0,
    bool Established = false, long LifetimeGdp = 0, int LastPeriodGdp = 0);
internal sealed record ColonyPosting(string Account, int Credits);
internal sealed record ColonyJournalEntry(long Period, ColonyPosting[] Postings);
internal sealed record ColonyFacility(string Id, string Name, string Kind, int Grid, long Owner,
    double X, double Y, double Z, bool Operational, int Condition, int Capacity, int Employees);
internal sealed record ColonyDevelopment(int Level, string Name, int Points);
internal readonly record struct ColonyServices(int Water, int Oxygen, int Employment, int Condition);

internal static class LivingColonyEconomy
{
    internal const int ColonyProductionBonus = 25;
    internal const int CreditsPerRegionalOrder = 5;

    internal static int ProductionBonus(LivingColony colony) => colony.LifetimeGdp switch
    {
        >= 5_000 => 50,
        >= 1_000 => 35,
        _ => ColonyProductionBonus
    };

    internal static int FactoryReward(LivingColony? colony, int baseReward) => colony is { Established: true }
        ? baseReward * (100 + ProductionBonus(colony) - ColonyProductionBonus) / 100 : baseReward;

    internal static LivingColony RecordOutput(LivingColony colony, bool operating, int gdp)
    {
        int output = operating ? Math.Max(0, gdp) : 0;
        return colony with { Established = colony.Established || operating, LastPeriodGdp = output,
            LifetimeGdp = Math.Min(long.MaxValue - output, colony.LifetimeGdp) + output };
    }

    internal static int ServiceOutput(ColonyCapacity capacity, IEnumerable<ColonyFacility> facilities)
    {
        int workshops = facilities.Count(facility => facility.Operational && facility.Condition >= 95 &&
            facility.Kind is "Refinery" or "Factory");
        int staffedWorkshops = Math.Min(workshops, capacity.Residents);
        return Math.Min(capacity.Food, capacity.Residents) * 2 +
            Math.Min(capacity.Powered, capacity.Residents) + staffedWorkshops * 3;
    }

    internal static bool HasCoreInfrastructure(IEnumerable<ColonyFacility> facilities) =>
        new[] { "Farm", "Energy", "Refinery", "Shop" }.All(kind =>
            facilities.Any(facility => facility.Kind == kind && facility.Operational && facility.Condition >= 95));

    internal static int RegionalOrders(bool operating, ColonyCapacity capacity, int defcon) =>
        operating && defcon >= 3 ? Math.Clamp(Math.Min(capacity.Customers, capacity.Residents), 0, 4) : 0;

    internal static ColonyServices Services(ColonyCapacity capacity, IReadOnlyCollection<ColonyFacility> facilities)
    {
        int condition = facilities.Count == 0 ? 0 : (int)Math.Round(facilities.Average(facility => facility.Condition));
        return new(capacity.Food, capacity.Housing,
            facilities.Where(facility => facility.Operational).Sum(facility => facility.Employees), condition);
    }

    internal static LivingColony Advance(LivingColony current, ColonyCapacity capacity, ColonyServices services, int defcon,
        int residentPurchases = 0, decimal marketSales = 0, bool blackout = false, int regionalOrders = 0)
    {
        int limit = Math.Min(Math.Min(capacity.Housing, capacity.Food), Math.Min(services.Water, services.Oxygen));
        int security = defcon switch { 1 => 36, 2 => 28, 3 => 18, 4 => 8, _ => 0 };
        int shortage = current.Population > limit ? 25 : 0;
        bool foodDelayed = current.Incident?.Kind == ColonyIncidentKind.FoodDeliveryDelayed;
        int outagePeriods = blackout ? Math.Min(2, current.BlackoutPeriods + 1) : 0;
        int commerce = blackout ? 0 : Math.Clamp(Math.Min(6, residentPurchases) + regionalOrders +
            (int)Math.Clamp(marketSales / 5000m, 0, 4), 0, 10);
        if (!blackout && current.Incident?.Kind == ColonyIncidentKind.MarketSurge) commerce = Math.Min(10, commerce + 2);
        int employment = blackout ? 0 : services.Employment;
        int target = Math.Clamp(75 + Math.Min(10, employment) + commerce - security - shortage -
            (blackout ? 20 : foodDelayed ? 8 : 0) -
            (100 - services.Condition) / 5, 0, 100);
        int happiness = current.Happiness + Math.Clamp(target - current.Happiness, -10, 10);
        int change = (current.Population > limit || outagePeriods >= 2) && current.Population > 0 ? -1 :
            !blackout && !foodDelayed && current.Population < limit && happiness >= 55 && defcon >= 4
            ? Math.Min(limit - current.Population, commerce >= 4 && employment > current.Population ? 2 : 1)
            : 0;
        return current with { Population = Math.Max(0, current.Population + change), Happiness = happiness,
            Periods = checked(current.Periods + 1), Commerce = commerce, BlackoutPeriods = outagePeriods };
    }

    internal static ColonyDevelopment Development(IEnumerable<ColonyFacility> facilities, LivingColony? colony = null)
    {
        int points = facilities.Where(facility => facility.Operational)
            .DistinctBy(facility => facility.Id)
            .GroupBy(facility => facility.Kind)
            .Sum(group => Math.Min(6, group.Count()) * 2);
        if (colony is { Established: true })
            return colony.LifetimeGdp switch
            {
                >= 5_000 => new(5, "Metropolis", points),
                >= 1_000 => new(4, "Industrial Hub", points),
                _ => new(3, "Established Colony", points)
            };
        return points switch
        {
            >= 50 => new(5, "Metropolis", points),
            >= 34 => new(4, "Industrial Hub", points),
            _ when points >= 22 || HasCoreInfrastructure(facilities) => new(3, "Colony", points),
            >= 10 => new(2, "Settlement", points),
            _ => new(1, "Outpost", points)
        };
    }

    internal static ColonyLedger PostPeriod(ColonyLedger before, ColonyLedger after, LivingColony population)
    {
        if (before.Living is { } prior && population.Periods <= prior.Periods)
            return before;
        int treasury = after.Treasury - before.Treasury;
        int market = after.Market - before.Market;
        int wages = after.Wages - before.Wages;
        var entry = new ColonyJournalEntry(population.Periods,
            [new("Treasury", treasury), new("Market", market), new("Wages payable", wages),
             new("Simulated colony income", -(treasury + market + wages))]);
        var journal = (before.Journal ?? []).AsEnumerable();
        if (before.EngineeringIncomeThisPeriod > 0)
            journal = journal.Append(new ColonyJournalEntry(population.Periods,
                [new("Treasury", before.EngineeringIncomeThisPeriod), new("Regional engineering income", -before.EngineeringIncomeThisPeriod)]));
        return after with
        {
            Living = population,
            Journal = journal.Append(entry).TakeLast(100).ToArray()
        };
    }
}
