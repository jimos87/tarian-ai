namespace SE2TARIAN;

internal sealed record ColonyContractOffer(
    string Id, string Title, string Objective, int Reward, string Kind, string? Target = null,
    double? X = null, double? Y = null, double? Z = null);

internal sealed record ColonyContractAssignment(
    string Id, string Title, string Objective, int Reward, long Player, string Kind, string? Target,
    string[] ExistingFacilities, long AcceptedPeriod, double? X = null, double? Y = null, double? Z = null,
    Dictionary<int, double>? GeneratedEnergy = null, int InfrastructureGrant = 0);

internal sealed record ColonyContractCompletion(
    string Id, string Title, int Reward, DateTimeOffset CompletedAt, long Player, string Facility);

internal sealed record ColonyContractsState(
    ColonyContractAssignment? Active = null, ColonyContractCompletion[]? History = null,
    string[]? PaidFacilityClaims = null, Dictionary<long, int>? Reputation = null, string[]? FundedMilestones = null);

internal sealed record ColonyContractsView(
    string Career, int Reputation, ColonyContractOffer[] Offers,
    ColonyContractAssignment? Active, ColonyContractCompletion[] History);

internal static class LivingColonyContracts
{
    private const int RepairEntryCondition = 90;
    private const int CompletionCondition = 95;
    internal const double RequiredStationKWh = 5;

    internal static int AvailableTreasury(ColonyLedger ledger) =>
        Math.Max(0, ledger.Treasury - (ledger.Contracts?.Active?.Reward ?? 0));

    internal static ColonyLedger ReopenRepair(ColonyLedger ledger, string facilityId)
    {
        if (ledger.Contracts is not { PaidFacilityClaims: { } claims } contracts)
            return ledger;
        string claim = Claim(facilityId, repair: true);
        return ledger with { Contracts = contracts with { PaidFacilityClaims = claims.Where(id => id != claim).ToArray() } };
    }

    internal static ColonyContractsView View(ColonyLedger ledger, ColonyCapacity capacity, long player,
        IReadOnlyDictionary<int, (double AvailableKw, double RatedKw)>? stationPower = null)
    {
        var state = ledger.Contracts;
        int reputation = state?.Reputation?.GetValueOrDefault(player) ?? 0;
        string career = reputation switch
        {
            >= 30 => "Master Engineer",
            >= 18 => "Chief Colonial Engineer",
            >= 9 => "Senior Engineer",
            >= 3 => "Registered Contractor",
            _ => "Independent Engineer"
        };
        var active = state?.Active is { } assignment && assignment.Player == player ? assignment : null;
        if (active is { Kind: "Energy", Target: null })
        {
            double progress = active.GeneratedEnergy?.Values.DefaultIfEmpty().Max() ?? 0;
            var station = EnergyCandidates(ledger, active)
                .OrderByDescending(grid => active.GeneratedEnergy?.GetValueOrDefault(grid) ?? 0)
                .ThenByDescending(grid => stationPower?.GetValueOrDefault(grid).AvailableKw ?? 0).FirstOrDefault();
            var power = stationPower?.GetValueOrDefault(station) ?? default;
            string output = station == 0 ? "Waiting for an eligible new power station."
                : $"Available now: {power.AvailableKw:N1} kW · Full capacity: {power.RatedKw:N1} kW.";
            active = active with { Objective = $"{active.Objective}\n{output}\nOutput test: {progress:N2} / {RequiredStationKWh:N2} kWh.",
                GeneratedEnergy = null };
        }
        ColonyContractOffer[] offers = state?.Active is null && player != 0 ? Offers(ledger, capacity, player).Select(offer =>
        {
            int grant = GrantFor(ledger, offer);
            return grant > 0 ? offer with { Objective = $"{offer.Objective}\nRegional infrastructure grant covers {grant:N0} CR of the reward." }
                : offer;
        }).ToArray() : [];
        return new(career, reputation, offers,
            active,
            (state?.History ?? []).Where(entry => entry.Player == player).Reverse().ToArray());
    }

    internal static ColonyLedger RecordGeneration(ColonyLedger ledger, long player, double seconds,
        IEnumerable<(int Grid, double Kilowatts)> readings)
    {
        if (ledger.Contracts is not { Active: { Kind: "Energy", Target: null } active } state ||
            active.Player != player || seconds is <= 0 or > 4) return ledger;
        var candidates = EnergyCandidates(ledger, active).ToHashSet();
        Dictionary<int, double>? readingsByGrid = null;
        foreach (var (grid, kilowatts) in readings)
        {
            if (!candidates.Contains(grid) || !double.IsFinite(kilowatts) || kilowatts <= 0) continue;
            readingsByGrid ??= new(active.GeneratedEnergy ?? []);
            readingsByGrid[grid] = Math.Min(RequiredStationKWh, readingsByGrid.GetValueOrDefault(grid) + kilowatts * seconds / 3600);
        }
        return readingsByGrid is null ? ledger : ledger with { Contracts = state with
        {
            Active = active with { GeneratedEnergy = readingsByGrid }
        } };
    }

    private static IEnumerable<int> EnergyCandidates(ColonyLedger ledger, ColonyContractAssignment active) =>
        (ledger.Facilities ?? []).Where(facility => facility.Kind == "Energy" && facility.Owner == active.Player &&
            facility.Operational && facility.Condition >= CompletionCondition &&
            !active.ExistingFacilities.Contains(facility.Id, StringComparer.Ordinal))
            .Select(facility => facility.Grid).Distinct();

    internal static (ColonyLedger Ledger, string Notice) Apply(
        ColonyLedger ledger, ColonyCapacity capacity, long player, string action, string? value)
    {
        if (player == 0) return (ledger, "Engineer identity unavailable.");
        var state = ledger.Contracts ?? new();
        if (action == "ColonyContractCancel")
        {
            if (state.Active is not { } active || active.Player != player || active.Id != value)
                return (ledger, "No matching contract to cancel.");
            ledger = ApplyGrant(ledger, -active.InfrastructureGrant);
            return (ledger with { Contracts = state with { Active = null } },
                $"Cancelled {active.Title}. The {active.Reward - active.InfrastructureGrant} CR treasury reservation was released." +
                (active.InfrastructureGrant > 0 ? $" The {active.InfrastructureGrant:N0} CR grant was returned." : ""));
        }
        if (action != "ColonyContractAccept") return (ledger, "Unknown contract action.");
        if (state.Active is not null) return (ledger, "Complete or cancel the active contract first.");

        var offer = Offers(ledger, capacity, player).FirstOrDefault(item => item.Id == value);
        if (offer is null) return (ledger, "That colony requirement changed. Refresh the contract board.");
        int grant = GrantFor(ledger, offer);
        if (AvailableTreasury(ledger) + grant < offer.Reward)
            return (ledger, $"The colony needs {offer.Reward} CR available to fund this contract.");
        string[] baseline = (ledger.Facilities ?? []).Where(facility => facility.Kind == offer.Kind)
            .Select(facility => facility.Id).Distinct(StringComparer.Ordinal).ToArray();
        if (offer.Kind == "Market Berth" && offer.Target is null)
            baseline = baseline.Union(ledger.MarketConnectorIds ?? [], StringComparer.Ordinal).ToArray();
        var contract = new ColonyContractAssignment(Guid.NewGuid().ToString("N"), offer.Title, offer.Objective,
            offer.Reward, player, offer.Kind, offer.Target, baseline, ledger.Living?.Periods ?? 0,
            offer.X, offer.Y, offer.Z, InfrastructureGrant: grant);
        ledger = ApplyGrant(ledger, grant);
        return (ledger with { Contracts = state with { Active = contract } },
            $"Accepted {contract.Title}. The colony reserved {contract.Reward} CR." +
            (grant > 0 ? $" Regional infrastructure grant: {grant:N0} CR." : ""));
    }

    private static int GrantFor(ColonyLedger ledger, ColonyContractOffer offer)
    {
        if (!ledger.Opened || offer.Target is not null ||
            offer.Kind is not ("Farm" or "Energy" or "Refinery" or "Factory" or "Defense" or "Market" or "Market Berth" or "Warehouse") ||
            ledger.Contracts?.FundedMilestones?.Contains(offer.Kind, StringComparer.Ordinal) == true)
            return 0;
        return Math.Max(0, offer.Reward - AvailableTreasury(ledger));
    }

    private static ColonyLedger ApplyGrant(ColonyLedger ledger, int credits) => credits == 0 ? ledger : ledger with
    {
        Treasury = ledger.Treasury + credits,
        Journal = (ledger.Journal ?? []).Append(new ColonyJournalEntry(ledger.Living?.Periods ?? 0,
            [new("Treasury", credits), new("Regional infrastructure grant", -credits)])).TakeLast(100).ToArray()
    };

    internal static (ColonyLedger Ledger, string Notice) Verify(ColonyLedger ledger, long player)
    {
        if (ledger.Contracts is not { Active: { } work } state || work.Player != player)
            return (ledger, "");
        var priorClaims = state.PaidFacilityClaims ?? [];
        var matched = (ledger.Facilities ?? []).FirstOrDefault(facility =>
            facility.Owner == player && facility.Operational && facility.Condition >= CompletionCondition &&
            facility.Kind == work.Kind &&
            (work.Kind != "Energy" || work.Target is not null ||
                (work.GeneratedEnergy?.GetValueOrDefault(facility.Grid) ?? 0) >= RequiredStationKWh) &&
            (work.Target is not null ? facility.Id == work.Target :
                !work.ExistingFacilities.Contains(facility.Id, StringComparer.Ordinal)) &&
            !priorClaims.Contains(Claim(facility.Id, work.Target is not null), StringComparer.Ordinal));
        if (matched is null) return (ledger, "");
        if (work.Kind == "Market Berth" && work.Target is null &&
            !ReadyForBerths(ledger.Facilities ?? []))
            return (ledger, "Restore food, power, the factory and defense to commission this berth.");
        if (ledger.Treasury < work.Reward) return (ledger, "Contract verified. The treasury has insufficient funds.");
        var credited = LivingColonyBusiness.Credit(ledger, player, work.Reward, "Colony treasury", $"Contract · {work.Title}");
        if (ReferenceEquals(credited, ledger))
            return (ledger, "Contract verified. Make room in your colony wallet for the reward.");

        var completion = new ColonyContractCompletion(work.Id, work.Title, work.Reward,
            DateTimeOffset.UtcNow, player, matched.Name);
        var reputation = new Dictionary<long, int>(state.Reputation ?? new());
        reputation[player] = Math.Min(1000, reputation.GetValueOrDefault(player) + (work.Target is null ? 3 : 2));
        var result = credited with
        {
            Treasury = ledger.Treasury - work.Reward,
            Contracts = state with
            {
                Active = null,
                History = (state.History ?? []).Append(completion).TakeLast(100).ToArray(),
                Reputation = reputation,
                PaidFacilityClaims = [.. priorClaims, Claim(matched.Id, work.Target is not null)],
                FundedMilestones = work.InfrastructureGrant > 0 ? [.. state.FundedMilestones ?? [], work.Kind] : state.FundedMilestones
            },
            LastReceipt = $"Contract complete · {work.Title} · {work.Reward} CR paid to your colony wallet"
        };
        return (result, result.LastReceipt);
    }

    private static ColonyContractOffer[] Offers(ColonyLedger ledger, ColonyCapacity capacity, long player)
    {
        var facilities = ledger.Facilities ?? [];
        var claimed = ledger.Contracts?.PaidFacilityClaims ?? [];
        var offers = facilities.Where(facility => facility.Owner == player && facility.Condition < RepairEntryCondition &&
                !claimed.Contains(Claim(facility.Id, repair: true), StringComparer.Ordinal))
            .OrderBy(facility => facility.Condition).ThenBy(facility => facility.Id, StringComparer.Ordinal).Take(3)
            .Select(facility => new ColonyContractOffer("repair/" + facility.Id, $"Restore {facility.Name}",
                $"Repair this {facility.Kind} to {CompletionCondition}% condition and return it to service.",
                45, facility.Kind, facility.Id, facility.X, facility.Y, facility.Z)).ToList();
        bool Has(string kind) => IsWorking(facilities, kind);
        var market = facilities.FirstOrDefault(facility => facility.Kind == "Market" && facility.Operational && facility.Owner == player);
        int berthsNeeded = 1 + Math.Clamp(capacity.Residents / 10, 0, 3);
        int berths = facilities.Count(facility => facility.Kind == "Market Berth" && facility.Operational);
        if (!Has("Farm"))
            offers.Add(new("build/Farm", "Establish food production",
                "Commission a [Colony] [Farm] grid with a working control panel and a grower or cargo storage.",
                90, "Farm"));
        else if (!Has("Energy"))
            offers.Add(new("build/Energy", "Establish the power supply",
                $"Commission a [Colony] grid with a working control panel and wind turbines, solar panels, or a fueled nuclear reactor. Generate {RequiredStationKWh:N0} kWh on that grid.",
                80, "Energy"));
        else if (!Has("Refinery"))
            offers.Add(new("build/Refinery", "Build the colony smelter",
                "Build an owned smelter or refinery on a stationary [Colony] grid near the Town Hall and name it with [Market Production].",
                LivingColonyEconomy.FactoryReward(ledger.Living, 200), "Refinery"));
        else if (!Has("Factory"))
            offers.Add(new("build/Factory", "Build the colony assembler",
                "Build an owned assembler on a stationary [Colony] grid near the Town Hall and name it with [Market Production].",
                LivingColonyEconomy.FactoryReward(ledger.Living, 150), "Factory"));
        else if (!Has("Defense"))
            offers.Add(new("build/Defense", "Establish colony defense",
                "Build a working turret on an owned stationary [Colony] grid near the Town Hall.",
                130, "Defense"));
        else if (market is null)
            offers.Add(new("build/Market", "Commission the market site",
                "Commission an owned stationary [Colony] [Market] grid with a working control panel near the Town Hall.",
                100, "Market"));
        else if (berths == 0 || (Has("Warehouse") && berths < berthsNeeded))
            offers.Add(new("build/MarketBerth", "Build a market berth",
                "Build a new connector on the market grid, name it [Market Berth], and bring it into service.",
                120, "Market Berth", X: market.X, Y: market.Y, Z: market.Z));
        else if (!Has("Warehouse"))
            offers.Add(new("build/Warehouse", "Build a colony warehouse",
                "Build cargo storage on an owned stationary [Colony] grid and tag the container [Warehouse] [Trade Stock].",
                110, "Warehouse"));
        else if (capacity.Powered < capacity.Modules)
            offers.Add(new("build/Energy", "Expand the power supply",
                $"Commission a new [Colony] grid with a working control panel and wind turbines, solar panels, or a fueled nuclear reactor. Generate {RequiredStationKWh:N0} kWh on that grid.",
                80, "Energy"));
        if (capacity.Housing <= capacity.Residents + 1)
            offers.Add(new("build/Housing", "Build residential capacity",
                "Commission a new [Colony] grid with a working control panel and bed, seat or respawn block.",
                75, "Housing"));
        if (Has("Warehouse") && Has("Farm") && capacity.Food <= capacity.Residents + 2)
            offers.Add(new("build/Farm", "Expand food production",
                "Commission a new [Colony] [Farm] grid with a working control panel and grower or cargo storage.",
                90, "Farm"));
        if (capacity.Customers == 0 && capacity.Residents > 0)
            offers.Add(new("build/Shop", "Open a colonial shop",
                "Commission a new [Colony] [Shop] grid with a working control panel and stocked [Trade Stock] cargo.",
                75, "Shop"));
        return offers.ToArray();
    }

    private static bool IsWorking(IEnumerable<ColonyFacility> facilities, string kind) =>
        facilities.Any(facility => facility.Kind == kind && facility.Operational && facility.Condition >= CompletionCondition);

    private static bool ReadyForBerths(IEnumerable<ColonyFacility> facilities) =>
        new[] { "Farm", "Energy", "Factory", "Refinery", "Defense" }.All(kind => IsWorking(facilities, kind));

    private static string Claim(string facilityId, bool repair) => (repair ? "repair/" : "build/") + facilityId;
}
