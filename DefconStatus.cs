namespace Tarian.Companion;

internal sealed record DefconStatus(int Level, string? Track = null, double? Distance = null, double? ClosingSpeed = null)
{
    internal static readonly DefconStatus Normal = new(5);
}

internal static class DefconAssessment
{
    internal static DefconStatus Assess(IffContact track)
    {
        if (track.Simulated || track.State != "Active" || track.Iff != "Hostile" ||
            track.Distance is not double distance || !double.IsFinite(distance) || distance < 0)
            return DefconStatus.Normal;
        double? closing = InboundComponent(track.Relative, track.RelativeVelocity);
        double? trackInbound = InboundComponent(track.Relative, track.Velocity);
        bool inbound = closing is >= 1 && trackInbound is >= 1;
        int level = distance switch
        {
            <= 250 => 1,
            <= 500 when inbound => 2,
            <= 1000 when inbound => 3,
            <= 2000 => 4,
            _ => 5
        };
        return new(level, track.Name, distance, closing);
    }

    private static double? InboundComponent(IffVector? offset, IffVector? velocity)
    {
        if (offset is null || velocity is null || offset.Length <= 0) return null;
        double closing = -(offset.X * velocity.X + offset.Y * velocity.Y + offset.Z * velocity.Z) / offset.Length;
        return double.IsFinite(closing) ? closing : null;
    }
}
