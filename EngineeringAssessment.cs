namespace SE2TARIAN;

internal readonly record struct ShipVector(double X, double Y, double Z)
{
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public ShipVector Scale(double factor) => new(X * factor, Y * factor, Z * factor);
}

// Newtons of usable force per grid axis. Negative is stored as a positive magnitude.
internal readonly record struct DirectionalThrust(ShipVector Positive, ShipVector Negative);

internal readonly record struct FlightEstimate(
    double? LiftRatio, double? AdditionalLiftKg, double? StoppingDistanceMetres, bool CannotBrake);

internal readonly record struct FlightAttitude(double Pitch, double? Yaw, double? Roll, double? AngleOfAttack,
    double? SpeedKph, double? VerticalSpeed, bool GravityHorizon, double? PlanarSpeedKph = null);

internal static class EngineeringAssessment
{
    private const double Epsilon = 1e-6;
    public const double LiftReserveFraction = 0.20;
    public const double SafetyLiftRatio = 1.50;

    internal static double? CargoBeforeLiftTarget(double? loadedKg, double? ratio)
    {
        if (loadedKg is not > 0 || ratio is not >= 0 || !double.IsFinite(loadedKg.Value) || !double.IsFinite(ratio.Value))
            return null;
        return Math.Max(0, loadedKg.Value * (ratio.Value / SafetyLiftRatio - 1));
    }

    internal static double? VerticalStoppingDistance(double sink, double upwardAcceleration)
    {
        if (!double.IsFinite(sink) || !double.IsFinite(upwardAcceleration)) return null;
        if (sink <= 0) return 0;
        return upwardAcceleration > 0 ? sink * sink / (2 * upwardAcceleration) : null;
    }

    internal static double SpeedLimitCorrection(double current, double predicted, double cap, double brakingStep) =>
        Math.Max(0, predicted - Math.Max(cap, current - brakingStep));

    internal static FlightAttitude Attitude(double noseUp, double rightUp, double cabinUp,
        double north, double east, double forwardSpeed, double cabinUpSpeed, double speed, double verticalSpeed,
        bool gravityHorizon)
    {
        const double degrees = 180 / Math.PI;
        bool vertical = Math.Abs(noseUp) >= .9999;
        double? yaw = !vertical && north * north + east * east > 1e-8
            ? (Math.Atan2(east, north) * degrees + 360) % 360 : null;
        double? roll = vertical ? null : Math.Atan2(-rightUp, cabinUp) * degrees;
        double? aoa = double.IsFinite(speed) && speed >= 2 && forwardSpeed >= 1
            ? Math.Atan2(-cabinUpSpeed, forwardSpeed) * degrees : null;
        return new(Math.Asin(Math.Clamp(noseUp, -1, 1)) * degrees, yaw, roll, aoa,
            double.IsFinite(speed) ? speed * 3.6 : null, double.IsFinite(verticalSpeed) ? verticalSpeed : null, gravityHorizon);
    }

    internal static double TerrainClosureSeconds(double hullGapMetres, double closingMetresPerSecond, double forwardMetresPerSecond) =>
        double.IsFinite(hullGapMetres) && closingMetresPerSecond > .15 && forwardMetresPerSecond > .15
            ? Math.Max(0, hullGapMetres) / closingMetresPerSecond : double.PositiveInfinity;

    internal static double ExcessLiftImpulse(double appliedImpulse, double massKg, double rawGravity,
        double appliedGravityAlongUp, double seconds)
    {
        if (!double.IsFinite(appliedImpulse) || !double.IsFinite(massKg) || massKg <= 0 ||
            !double.IsFinite(rawGravity) || rawGravity < .05 || !double.IsFinite(appliedGravityAlongUp))
            return 0;
        double allowed = massKg * seconds * Math.Max(0, (SafetyLiftRatio - 1) * rawGravity - appliedGravityAlongUp);
        return Math.Max(0, appliedImpulse - allowed);
    }

    public static FlightEstimate Estimate(double massKg, DirectionalThrust thrust, ShipVector gravity, ShipVector velocity)
    {
        if (massKg <= 0 || !double.IsFinite(massKg))
            return default;

        double gravityMagnitude = gravity.Length;
        double? ratio = null;
        double? additionalLift = null;
        if (gravityMagnitude > Epsilon)
        {
            var up = gravity.Scale(-1 / gravityMagnitude);
            double liftForce = ForceAlong(thrust, up);
            ratio = liftForce / (massKg * gravityMagnitude);
            additionalLift = Math.Max(0, liftForce * (1 - LiftReserveFraction) / gravityMagnitude - massKg);
        }

        double speed = velocity.Length;
        if (speed < 0.05)
            return new FlightEstimate(ratio, additionalLift, 0, false);

        // Solve the allowable acceleration interval for F = mass * (brakingAcceleration - gravity).
        var braking = velocity.Scale(-1 / speed);
        double lower = 0;
        double upper = double.PositiveInfinity;
        bool feasible = LimitAxis(thrust.Positive.X, thrust.Negative.X, gravity.X, braking.X, massKg, ref lower, ref upper)
            && LimitAxis(thrust.Positive.Y, thrust.Negative.Y, gravity.Y, braking.Y, massKg, ref lower, ref upper)
            && LimitAxis(thrust.Positive.Z, thrust.Negative.Z, gravity.Z, braking.Z, massKg, ref lower, ref upper);
        if (!feasible || upper < lower || upper <= Epsilon || !double.IsFinite(upper))
            return new FlightEstimate(ratio, additionalLift, null, true);

        return new FlightEstimate(ratio, additionalLift, speed * speed / (2 * upper), false);
    }

    public static double? EnduranceHours(double storedMWh, double netDischargeMW) =>
        storedMWh >= 0 && netDischargeMW > Epsilon && double.IsFinite(netDischargeMW)
            ? storedMWh / netDischargeMW : null;

    internal static double ForceAlong(DirectionalThrust thrust, ShipVector direction) =>
        Math.Min(AxisForce(thrust.Positive.X, thrust.Negative.X, direction.X),
            Math.Min(AxisForce(thrust.Positive.Y, thrust.Negative.Y, direction.Y),
                AxisForce(thrust.Positive.Z, thrust.Negative.Z, direction.Z)));

    private static double AxisForce(double positive, double negative, double direction) =>
        Math.Abs(direction) <= Epsilon ? double.PositiveInfinity
            : (direction > 0 ? positive : negative) / Math.Abs(direction);

    private static bool LimitAxis(double positive, double negative, double gravity, double direction, double mass,
        ref double lower, ref double upper)
    {
        double minimum = gravity - negative / mass;
        double maximum = gravity + positive / mass;
        if (Math.Abs(direction) <= Epsilon)
            return minimum <= Epsilon && maximum >= -Epsilon;

        double first = minimum / direction;
        double second = maximum / direction;
        lower = Math.Max(lower, Math.Min(first, second));
        upper = Math.Min(upper, Math.Max(first, second));
        return lower <= upper;
    }
}
