namespace SE2TARIAN;

internal enum ColonyIncidentKind { FoodDeliveryDelayed, PowerMaintenance, MarketSurge }
internal sealed record ColonyIncident(ColonyIncidentKind Kind, long ThroughPeriod, int? DamagedGeneratorGrid = null)
{
    internal string Summary => Kind switch
    {
        ColonyIncidentKind.FoodDeliveryDelayed => "Food delivery delayed · immigration paused while reserves are rationed",
        ColonyIncidentKind.PowerMaintenance => "Generator failure · relying on spare generation or batteries",
        ColonyIncidentKind.MarketSurge => "Trade convoy arrived · commerce increased",
        _ => ""
    };
}

internal sealed record TurnaroundIncident(string Hold, string Resolution, int Seconds);

internal static class OperationalIncidents
{
    internal static bool IsBlackout(int workingGenerators, int serviceLoads, double batteryMWh, double secondsSinceFailure,
        bool failedGeneratorAlreadyExcluded = false)
    {
        int sparePower = Math.Max(0, workingGenerators - (failedGeneratorAlreadyExcluded ? 0 : 1)) * 5;
        int uncovered = Math.Max(0, serviceLoads - sparePower);
        // Each uncovered simulated service slot needs an estimated 80 kW.
        return uncovered > 0 && (batteryMWh <= 0 ||
            batteryMWh * 3600 <= uncovered * 0.08 * Math.Max(0, secondsSinceFailure));
    }

    internal static ColonyIncident? RollColony(int roll, long period, bool food, bool power, bool market)
    {
        if (roll >= 12) return null;
        var candidates = new List<ColonyIncident>(3);
        if (food) candidates.Add(new(ColonyIncidentKind.FoodDeliveryDelayed, period + 1));
        if (power) candidates.Add(new(ColonyIncidentKind.PowerMaintenance, period + 1));
        if (market) candidates.Add(new(ColonyIncidentKind.MarketSurge, period));
        return candidates.Count == 0 ? null : candidates[roll % candidates.Count];
    }

    internal static TurnaroundIncident? RollTurnaround(int roll, bool hasCargo)
    {
        if (roll >= 10) return null;
        return hasCargo && roll >= 5
            ? new("Cargo reported missing · ground crew checking the manifest", "Cargo located · manifest recheck complete.", 35)
            : new("APU failed to start · ground crew preparing a restart", "APU restart complete. Resuming departure checks.", 25);
    }
}
