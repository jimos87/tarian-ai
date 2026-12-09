namespace SE2TARIAN;

internal static class FlightReadiness
{
    internal const double MinimumBattery = .20;
    internal const double MinimumHydrogen = .15;

    internal static string[] GetHolds(bool parked, bool connectorLocked, bool secured, bool? inGravity,
        double? lift, double minimumLift, double? battery, bool hydrogenPropulsion, double? hydrogen,
        int? unfinished, bool? propulsionAvailable)
    {
        var holds = new List<string>();
        if (parked) holds.Add("Start the ship");
        if (connectorLocked) holds.Add("Unlock the connector");
        else if (secured) holds.Add("Release the ship from its berth");
        if (propulsionAvailable is false && !parked) holds.Add("No operational thrusters");
        if (inGravity != false && lift is null) holds.Add("Lift reading unavailable");
        else if (inGravity == true && lift < minimumLift) holds.Add($"Lift below {minimumLift:0.00} TWR");
        if (battery is < MinimumBattery) holds.Add("Battery below 20%");
        if (hydrogenPropulsion && hydrogen is null) holds.Add("Hydrogen reserve unavailable");
        else if (hydrogenPropulsion && hydrogen is < MinimumHydrogen) holds.Add("Hydrogen below 15%");
        if (unfinished is null) holds.Add("Block inspection incomplete");
        else if (unfinished is > 0) holds.Add($"{unfinished} unfinished block(s)");
        return [.. holds];
    }
}
