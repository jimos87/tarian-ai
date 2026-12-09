namespace SE2TARIAN;

internal sealed record ColonyBusinessAccount(int Personal = 0, int Business = 0, int Shares = 0);
internal sealed record ColonyPropertyTitle(long Owner, bool Operating = false, long Tenant = 0);
internal sealed record ColonyBusinessEntry(long Sequence, long Period, string Description, ColonyPosting[] Postings);
internal sealed record ColonyBusinessState(Dictionary<long, ColonyBusinessAccount>? Accounts = null,
    Dictionary<string, ColonyPropertyTitle>? Titles = null, ColonyBusinessEntry[]? Journal = null,
    long Sequence = 0, long LastPeriod = 0);
internal sealed record ColonyPropertyView(string Id, string Name, string Kind, string Owner, bool Available,
    bool Operating, int Price, int Rent, bool Operational = false, string Tenant = "", bool CanLease = false, bool CanOperate = false);
internal sealed record ColonyBusinessView(int PersonalBalance, int BusinessBalance, int Treasury,
    int SharePrice, int SharesHeld, int SharesAvailable, ColonyPropertyView[] Properties, ColonyBusinessEntry[] Journal,
    int ShareSupply = LivingColonyBusiness.ShareSupply, int AvailableTreasury = 0, int Assets = 0);

internal static class LivingColonyBusiness
{
    internal const int ShareSupply = 100;
    private const int AccountLimit = 1_000_000;
    private const int JournalLimit = 150;
    private const int TreasuryReserve = 200;

    internal static ColonyBusinessView View(ColonyLedger ledger, long player)
    {
        var state = ledger.Business ?? new();
        var account = GetAccount(state, player);
        var properties = Facilities(ledger).Select(site =>
        {
            var title = GetTitle(state, site);
            return new ColonyPropertyView(site.Id, site.Name, site.Kind,
                title.Owner == 0 ? "Colony" : title.Owner == player ? "You" : "Private",
                title.Owner == 0 && title.Tenant == 0 && site.Operational, title.Operating, PropertyPrice(site),
                Rent(site), site.Operational, title.Tenant == 0 ? "" : title.Tenant == player ? "You" : "Private",
                site.Operational && title.Tenant == 0 && title.Owner != player,
                (title.Tenant == 0 ? title.Owner : title.Tenant) == player && (title.Tenant == 0 || site.Kind != "Housing"));
        }).ToArray();
        return new(account.Personal, account.Business, ledger.Treasury, SharePrice(ledger), account.Shares,
            AvailableShares(state), properties, (state.Journal ?? []).Where(entry => entry.Postings.Any(posting =>
                posting.Account == Personal(player) || posting.Account == Business(player))).ToArray(), ShareSupply,
            LivingColonyContracts.AvailableTreasury(ledger), properties.Where(property => property.Owner == "You").Sum(property => property.Price)
                + account.Shares * SharePrice(ledger));
    }

    internal static (ColonyLedger Ledger, string Notice) Apply(ColonyLedger ledger, long player, string action,
        string? value, int quantity)
    {
        if (player == 0) return (ledger, "Load your personal account first.");
        var state = ledger.Business ?? new();
        var account = GetAccount(state, player);
        switch (action)
        {
            case "ColonyWalletCollect":
                if (ledger.Wages <= 0) return (ledger, "No colony wages are available.");
                if (ledger.Wages > AccountLimit - account.Personal)
                    return (ledger, "The personal account is at its balance limit.");
                return (Credit(ledger with { Wages = 0 }, player, ledger.Wages, "Wages payable"),
                    $"Collected {ledger.Wages:N0} CR into your Tarian wallet.");

            case "ColonyTransfer":
                if (quantity is < 1 or > AccountLimit)
                    return (ledger, "Enter a positive whole-credit amount.");
                bool toBusiness = value == "business";
                if (!toBusiness && value != "personal") return (ledger, "Select the receiving account.");
                int delta = toBusiness ? quantity : -quantity;
                if (account.Personal - delta is < 0 or > AccountLimit ||
                    account.Business + delta is < 0 or > AccountLimit)
                    return (ledger, "Transfer exceeds the available funds or the receiving account limit.");
                return (Commit(ledger, player, account with { Personal = account.Personal - delta, Business = account.Business + delta },
                    "Account transfer", [new(Personal(player), -delta), new(Business(player), delta)]), "Wallet transfer posted.");

            case "ColonyBuyShares":
            case "ColonySellShares":
                return TradeShares(ledger, player, account, state, action == "ColonyBuyShares", quantity);

            case "ColonyBuyProperty":
            case "ColonySellProperty":
            case "ColonyToggleProperty":
            case "ColonyRentProperty":
            case "ColonyEndLease":
                var site = Facilities(ledger).FirstOrDefault(facility => facility.Id == value);
                return site is not null
                    ? TradeProperty(ledger, player, account, GetTitle(state, site), site, action)
                    : (ledger, "Select a registered property.");
            default:
                return (ledger, "Unknown wallet or property action.");
        }
    }

    internal static ColonyLedger Credit(ColonyLedger ledger, long player, int amount, string source, string? description = null)
    {
        var account = GetAccount(ledger.Business ?? new(), player);
        if (player == 0 || amount <= 0 || amount > AccountLimit - account.Personal) return ledger;
        return Commit(ledger, player, account with { Personal = account.Personal + amount }, description ?? source,
            [new(source, -amount), new(Personal(player), amount)]);
    }

    internal static ColonyLedger Tick(ColonyLedger ledger, int defcon)
    {
        var state = ledger.Business ?? new();
        long period = ledger.Living?.Periods ?? 0;
        if (period <= state.LastPeriod) return ledger;
        ledger = ledger with { Business = state with { LastPeriod = period } };

        int residents = ledger.Living?.Population ?? 0;
        if (residents <= 0 || defcon <= 2) return ledger;

        int occupancy = residents;
        int commercialSlots = residents;
        foreach (var site in Facilities(ledger).Where(site => site.Operational).OrderBy(site => site.Id, StringComparer.Ordinal))
        {
            var title = GetTitle(ledger.Business!, site);
            bool housing = site.Kind == "Housing";
            if (title.Tenant != 0)
            {
                ledger = CollectRent(ledger, site, title);
                title = GetTitle(ledger.Business!, site);
                if (housing && title.Tenant != 0)
                {
                    occupancy = Math.Max(0, occupancy - 1);
                    continue;
                }
            }
            long operatorId = title.Tenant == 0 ? title.Owner : title.Tenant;
            if (operatorId == 0 || !title.Operating) continue;
            int customerCapacity = housing ? site.Capacity : Math.Min(site.Capacity, site.Employees * 2);
            int customers = Math.Min(housing ? occupancy : commercialSlots, customerCapacity);
            if (customers <= 0) continue;
            if (!housing && (period + site.Grid) % 4 == 0) customers = (customers + 1) / 2;
            var account = GetAccount(ledger.Business!, operatorId);
            int gross = Math.Min(Rent(site) * customers * Math.Clamp(site.Condition, 0, 100) / 100, Math.Max(0, ledger.Market - 100));
            if (defcon == 3) gross /= 2;
            int wages = housing ? 0 : Math.Min(customers, site.Employees);
            int maintenance = housing ? 1 : 2;
            int utilities = 1;
            int profit = gross - wages - maintenance - utilities;
            if (profit <= 0) continue;
            int tax = Math.Min(profit / 10, ColonyEconomy.TreasuryCap - ledger.Treasury);
            if (profit - tax > AccountLimit - account.Business) continue;
            ledger = Commit(ledger with { Market = ledger.Market - gross, Treasury = ledger.Treasury + tax }, operatorId,
                account with { Business = account.Business + profit - tax }, housing ? $"Tenancy revenue · {site.Name}" : $"Business revenue · {site.Name}",
                [new("Colony market", -gross), new(Business(operatorId), profit - tax), new("Simulated worker wages", wages),
                    new("Maintenance", maintenance), new("Utilities", utilities), new("Colony treasury", tax)]);
            if (housing) occupancy -= customers;
            else commercialSlots -= customers;
        }

        int earnings = ledger.Journal?.LastOrDefault()?.Postings.FirstOrDefault(posting => posting.Account == "Treasury")?.Credits ?? 0;
        var holders = ledger.Business!.Accounts ?? [];
        int distribution = defcon >= 4 ? Math.Min(Math.Max(0, earnings / 4), SpendableTreasury(ledger)) : 0;
        int sharesHeld = holders.Values.Sum(account => account.Shares);
        int perShare = sharesHeld == 0 ? 0 : Math.Min(3, distribution / sharesHeld);
        if (perShare == 0) return ledger;
        foreach (var (owner, account) in holders.OrderBy(entry => entry.Key))
        {
            int payment = account.Shares * perShare;
            if (payment <= 0 || payment > AccountLimit - account.Personal) continue;
            ledger = Credit(ledger with { Treasury = ledger.Treasury - payment }, owner, payment, "Colony treasury", "Share dividends");
        }
        return ledger;
    }

    private static ColonyLedger CollectRent(ColonyLedger ledger, ColonyFacility site, ColonyPropertyTitle title)
    {
        var renter = GetAccount(ledger.Business!, title.Tenant);
        bool housing = site.Kind == "Housing";
        int rent = Rent(site);
        if ((housing ? renter.Personal : renter.Business) < rent)
            return SetTitle(ledger, site.Id, title with { Tenant = 0, Operating = false });

        var owner = GetAccount(ledger.Business!, title.Owner);
        if (title.Owner == 0 ? ledger.Treasury > ColonyEconomy.TreasuryCap - rent : owner.Business > AccountLimit - rent)
            return ledger;

        ledger = Commit(ledger, title.Tenant,
            housing ? renter with { Personal = renter.Personal - rent } : renter with { Business = renter.Business - rent },
            $"Rental payment · {site.Name}", [new(housing ? Personal(title.Tenant) : Business(title.Tenant), -rent),
                new(title.Owner == 0 ? "Colony treasury" : Business(title.Owner), rent)]);
        if (title.Owner == 0) return ledger with { Treasury = ledger.Treasury + rent };

        var state = ledger.Business!;
        var accounts = new Dictionary<long, ColonyBusinessAccount>(state.Accounts!)
            { [title.Owner] = owner with { Business = owner.Business + rent } };
        return ledger with { Business = state with { Accounts = accounts } };
    }

    private static (ColonyLedger Ledger, string Notice) TradeShares(ColonyLedger ledger, long player,
        ColonyBusinessAccount account, ColonyBusinessState state, bool buy, int quantity)
    {
        if (quantity < 1 || quantity > (buy ? AvailableShares(state) : account.Shares))
            return (ledger, "Share quantity exceeds the available supply or your holdings.");
        int amount = SharePrice(ledger) * quantity * (buy ? 1 : -1);
        if (amount > account.Personal || amount > ColonyEconomy.TreasuryCap - ledger.Treasury ||
            -amount > SpendableTreasury(ledger) || -amount > AccountLimit - account.Personal)
            return (ledger, "The wallet or colony treasury cannot fund this order.");
        return (Commit(ledger with { Treasury = ledger.Treasury + amount }, player,
            account with { Personal = account.Personal - amount, Shares = account.Shares + (buy ? quantity : -quantity) },
            $"{(buy ? "Bought" : "Sold")} {quantity} colony shares", [new(Personal(player), -amount), new("Colony treasury", amount)]),
            "Share transaction posted.");
    }

    private static (ColonyLedger Ledger, string Notice) TradeProperty(ColonyLedger ledger, long player,
        ColonyBusinessAccount account, ColonyPropertyTitle title, ColonyFacility site, string action)
    {
        if (action == "ColonyRentProperty")
        {
            if (!site.Operational || title.Tenant != 0 || title.Owner == player)
                return (ledger, "This property is unavailable to rent.");
            if ((site.Kind == "Housing" ? account.Personal : account.Business) < Rent(site))
                return (ledger, "Fund the appropriate wallet for the first rental period.");
            return (SetTitle(ledger, site.Id, title with { Tenant = player, Operating = false }),
                "Lease registered. Rent is charged once per active settlement period.");
        }
        if (action == "ColonyEndLease")
        {
            if (title.Tenant != player) return (ledger, "Only the tenant can end this lease.");
            return (SetTitle(ledger, site.Id, title with { Tenant = 0, Operating = false }), "Lease ended.");
        }
        if (action == "ColonyToggleProperty")
        {
            long operatorId = title.Tenant == 0 ? title.Owner : title.Tenant;
            if (operatorId != player || title.Tenant != 0 && site.Kind == "Housing")
                return (ledger, "Only the registered operator can change its operating status.");
            if (!title.Operating && !site.Operational) return (ledger, "Restore the property before opening it.");
            return (SetTitle(ledger, site.Id, title with { Operating = !title.Operating }),
                title.Operating ? "Property closed." : "Property opened to simulated customers.");
        }

        bool buy = action == "ColonyBuyProperty";
        if (buy && (title.Owner != 0 || !site.Operational)) return (ledger, "This property is not listed for purchase.");
        if (!buy && title.Owner != player) return (ledger, "Only the registered property owner can sell it.");
        if (title.Tenant != 0) return (ledger, "End the active lease before transferring this title.");
        int price = PropertyPrice(site);
        int delta = buy ? price : -(price * 7 / 10);
        if (delta > account.Personal || delta > ColonyEconomy.TreasuryCap - ledger.Treasury ||
            -delta > SpendableTreasury(ledger) || -delta > AccountLimit - account.Personal)
            return (ledger, "The wallet or colony treasury cannot fund this transaction.");

        ledger = Commit(ledger with { Treasury = ledger.Treasury + delta }, player,
            account with { Personal = account.Personal - delta }, $"{(buy ? "Bought" : "Sold")} title · {site.Name}",
            [new(Personal(player), -delta), new("Colony treasury", delta)]);
        return (SetTitle(ledger, site.Id, new(buy ? player : 0)), "Simulated property title transferred.");
    }

    private static ColonyLedger Commit(ColonyLedger ledger, long player, ColonyBusinessAccount account,
        string description, ColonyPosting[] postings)
    {
        if (postings.Sum(posting => posting.Credits) != 0)
            throw new InvalidOperationException("Unbalanced colony wallet transaction.");
        var state = ledger.Business ?? new();
        var accounts = new Dictionary<long, ColonyBusinessAccount>(state.Accounts ?? []) { [player] = account };
        long sequence = checked(state.Sequence + 1);
        var entry = new ColonyBusinessEntry(sequence, ledger.Living?.Periods ?? 0, description, postings);
        return ledger with { Business = state with { Accounts = accounts, Sequence = sequence,
            Journal = (state.Journal ?? []).Append(entry).TakeLast(JournalLimit).ToArray() } };
    }

    private static ColonyLedger SetTitle(ColonyLedger ledger, string site, ColonyPropertyTitle title)
    {
        var state = ledger.Business ?? new();
        var titles = new Dictionary<string, ColonyPropertyTitle>(state.Titles ?? [], StringComparer.Ordinal) { [site] = title };
        return ledger with { Business = state with { Titles = titles } };
    }

    private static ColonyBusinessAccount GetAccount(ColonyBusinessState state, long player) =>
        state.Accounts?.GetValueOrDefault(player) ?? new();
    private static ColonyPropertyTitle GetTitle(ColonyBusinessState state, ColonyFacility site) =>
        state.Titles?.GetValueOrDefault(site.Id) ?? new(site.Owner);
    private static IEnumerable<ColonyFacility> Facilities(ColonyLedger ledger) =>
        (ledger.Facilities ?? []).Where(site => site.Kind is "Housing" or "Factory" or "Shop" or "Refinery").DistinctBy(site => site.Id);
    private static int AvailableShares(ColonyBusinessState state) =>
        Math.Clamp(ShareSupply - (state.Accounts?.Values.Sum(account => account.Shares) ?? 0), 0, ShareSupply);
    private static int SharePrice(ColonyLedger ledger) => Math.Clamp(
        10 + (ledger.Living?.Happiness ?? 0) / 10 + (ledger.Living?.Population ?? 0) / 3, 10, 150);
    private static int SpendableTreasury(ColonyLedger ledger) =>
        Math.Max(0, LivingColonyContracts.AvailableTreasury(ledger) - TreasuryReserve);
    private static int Rent(ColonyFacility site) => site.Kind == "Housing" ? 4 : 7;
    private static int PropertyPrice(ColonyFacility site) =>
        Math.Clamp((site.Kind == "Housing" ? 80 : 180) + Math.Max(0, site.Capacity) * 8 + site.Condition / 2, 50, 2500);
    private static string Personal(long player) => $"Engineer {player} · personal";
    private static string Business(long player) => $"Engineer {player} · business";
}
