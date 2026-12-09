namespace SE2TARIAN.Game;

internal enum ContactIcon { None, Station, Grid }

internal sealed record DashboardRow(string Label, string? Value = null, double? Meter = null,
    bool Heading = false, bool Positive = false, double? Marker = null, ContactIcon Contact = ContactIcon.None, string? Action = null)
{
    public static DashboardRow[] Resources(double? stored, double? capacity, double? input,
        double? output, double? hydrogen, double? oxygen)
    {
        double? battery = capacity is > 0 ? stored / capacity : null;
        double? hours = stored is double energy && output - input is >= 0.001
            ? EngineeringAssessment.EnduranceHours(energy, (output - input)!.Value) : null;
        return
        [
            new("Battery", battery?.ToString("P0") ?? "—", battery),
            new("Power in / out", input is double incoming && output is double outgoing
                ? $"{incoming:0.00} / {outgoing:0.00} MW" : "—"),
            new("Battery runtime", hours is double runtime ? $"~{runtime * 60:N0} min" : "—"),
            new("Hydrogen", hydrogen?.ToString("P0") ?? "—", hydrogen),
            new("Oxygen", oxygen?.ToString("P0") ?? "—", oxygen)
        ];
    }
}
