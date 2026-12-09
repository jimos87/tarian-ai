namespace SE2TARIAN;

internal sealed record EngineeringSnapshot(
    string GridName,
    double? MassKg,
    double? CargoKg,
    double? ActiveThrustN,
    FlightEstimate Flight,
    double? BatteryStoredMWh,
    double? BatteryCapacityMWh,
    double? BatteryChargeMW,
    double? BatteryDischargeMW,
    double? HydrogenFraction,
    double? OxygenFraction,
    bool Partial, Game.ShipSafetySystem.Reading Safety = default, Game.ShipGroundWarning.Warning GroundWarning = default,
    Game.ShipTrafficWarning.Advisory? Traffic = null, Game.TerrainRadar.Profile? Terrain = null,
    Game.ShipHostileWarning.Contact? Hostile = null, FlightAttitude? Attitude = null, Tarian.Companion.DepartureView? Departure = null,
    Game.CockpitOperations.Readings Operations = default, string? Certification = null)
{
    public bool HasInsufficientLift => Flight.LiftRatio is >= 0 and < 1;

    public string ToHudText()
    {
        string mass = $"Ship {Format(MassKg, "N0", " kg")}  ·  Cargo {Format(CargoKg, "N0", " kg")}";
        string thrust = $"Net thrust {Format(ActiveThrustN / 1000, "N1", " kN")}  ·  Lift T/W {Format(Flight.LiftRatio, "0.00", "")}";
        string stop = Flight.CannotBrake ? "unachievable at this attitude" : Format(Flight.StoppingDistanceMetres, "N0", " m");
        string lift = Flight.AdditionalLiftKg is double kg ? $"+{kg:N0} kg" : "unavailable";
        string handling = $"Cargo lift margin {lift}  ·  Est. stop {stop}";
        string batteries = BatteryLine();
        string gases = $"H2 {Format(HydrogenFraction, "P0", "")}  ·  O2 {Format(OxygenFraction, "P0", "")}";
        return string.Join(Environment.NewLine, new[] { GridName, mass, thrust, handling, batteries, gases, Advisory() }
            .Where(line => line is not null));
    }

    private string BatteryLine()
    {
        double? stored = BatteryStoredMWh;
        double? capacity = BatteryCapacityMWh;
        string charge = stored is double energy && capacity is > 0
            ? (energy / capacity.Value).ToString("P0") : "unavailable";
        if (BatteryChargeMW is not double incoming || BatteryDischargeMW is not double outgoing)
            return $"Battery {charge}  ·  rate unavailable";
        double netDraw = outgoing - incoming;
        double? hours = stored.HasValue && netDraw >= 0.001 ? EngineeringAssessment.EnduranceHours(stored.Value, netDraw) : null;
        string rate = $"{incoming:N2} in / {outgoing:N2} out MW";
        string duration = hours is double endurance ? $"  ·  ~{endurance * 60:N0} min" : "";
        return $"Battery {charge}  ·  {rate}{duration}";
    }

    public string? Advisory()
    {
        if (Partial)
            return "Engineer, some readings are incomplete.";
        if (HasInsufficientLift)
            return null;
        if (Flight.LiftRatio is < 1.25)
            return "Engineer, add lift capacity or offload cargo.";
        if (Flight.CannotBrake)
            return "Engineer, reorient for braking or add reverse thrust.";
        if (BatteryStoredMWh is double stored && BatteryCapacityMWh is > 0 && stored / BatteryCapacityMWh.Value < 0.15)
            return "Engineer, recharge or add battery capacity.";
        if (HydrogenFraction is < 0.15)
            return "Engineer, replenish hydrogen reserves.";
        if (OxygenFraction is < 0.15)
            return "Engineer, replenish oxygen reserves.";
        return "Engineer, lift and stopping estimates use the current attitude.";
    }

    private static string Format(double? value, string format, string unit) =>
        value is double number && double.IsFinite(number) ? number.ToString(format) + unit : "unavailable";
}
