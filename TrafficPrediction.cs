namespace SE2TARIAN;

internal static class TrafficPrediction
{
    internal const int ScanRangeMetres = 500;

    internal static (double Seconds, double Height)? Conflict(ShipVector position, ShipVector velocity,
        ShipVector forward, ShipVector up, double separation)
    {
        double range = position.Length;
        if (!(range > .1 && range <= ScanRangeMetres) || Dot(position, forward) < range * .5)
            return null;

        double speedSquared = Dot(velocity, velocity);
        double closing = -Dot(position, velocity);
        if (!(speedSquared >= 1 && closing > 0))
            return null;

        double seconds = closing / speedSquared;
        if (!(seconds > 0 && seconds <= 12))
            return null;

        var atPass = new ShipVector(position.X + velocity.X * seconds, position.Y + velocity.Y * seconds,
            position.Z + velocity.Z * seconds);
        if (atPass.Length > separation || !double.IsFinite(atPass.Length))
            return null;

        return (seconds, Dot(atPass, up));
    }

    private static double Dot(ShipVector a, ShipVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}
