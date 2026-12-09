namespace Tarian.Companion;

internal static class EquipmentSizing
{
    internal static IEnumerable<string> Report(PartsCatalog catalog, double? mass, double gravity, double lift,
        double forward, double powerKw, double batteryMinutes, double fuelLitres)
    {
        var lines = new List<string>();
        Add("THRUSTER OPTIONS", mass is null ? "Enter total dry mass first." : null,
            catalog.Parts.Where(part => part.Category == "Thrusters" && part.Thrust is > 0),
            part => $"{Math.Ceiling(mass!.Value * gravity * lift / part.Thrust!.Value):N0} lift / " +
                $"{Math.Ceiling(mass.Value * forward / part.Thrust.Value):N0} forward · {part.Thrust.Value / 1000:N1} kN each");

        Add("HYDROGEN TANK OPTIONS", fuelLitres <= 0 ? "Enter a hydrogen reserve in litres." : null,
            catalog.Parts.Where(part => part.Category == "Tanks" && part.Root.File.StartsWith("HydrogenTank") &&
                ContainerStat(part, "MaxCapacity") > 0),
            part => $"{Math.Ceiling(fuelLitres / ContainerStat(part, "MaxCapacity")):N0} tanks · {ContainerStat(part, "MaxCapacity"):N0} L each");

        Add("BATTERY OPTIONS", powerKw <= 0 ? "Enter electrical load to size batteries." :
            batteryMinutes <= 0 ? "Enter battery reserve minutes to size for both output and runtime." : null,
            catalog.Parts.Where(part => part.Category == "Batteries" &&
                ContainerStat(part, "MaxCapacity") > 0 && ContainerStat(part, "MaxDischargeRate") > 0),
            part =>
            {
                double capacity = ContainerStat(part, "MaxCapacity") / 3600;
                double discharge = ContainerStat(part, "MaxDischargeRate");
                double count = Math.Ceiling(Math.Max(powerKw / discharge, powerKw * batteryMinutes / 60 / capacity));
                return $"{count:N0} batteries · {capacity:N1} kWh and {discharge:N0} kW each";
            });

        Add("SOLAR OPTIONS · PEAK SUN", powerKw <= 0 ? "Enter electrical load." : null,
            catalog.Parts.Where(part => part.Category == "SolarPanel" && Stat(part, "SolarGeneratorDefinition", "MaxOutput") > 0),
            part => Supply(part, "SolarGeneratorDefinition", "MaxOutput", powerKw));

        Add("REACTOR OPTIONS", powerKw <= 0 ? "Enter electrical load." : null,
            catalog.Parts.Where(part => part.Category == "Reactor" &&
                Stat(part, "ItemToResourceConverterDefinition", "MaxResourceProduction") > 0),
            part => Supply(part, "ItemToResourceConverterDefinition", "MaxResourceProduction", powerKw));

        lines.Add("");
        lines.Add("Each row is a separate way to meet its target. Include propulsion and ship systems in electrical load.");
        return lines;

        void Add(string heading, string? prompt, IEnumerable<PartsCatalog.Part> choices, Func<PartsCatalog.Part, string> size)
        {
            lines.Add(heading);
            if (prompt is not null) lines.Add(prompt);
            else
            {
                bool found = false;
                foreach (var part in choices.DistinctBy(part => part.Root.Id))
                {
                    lines.Add($"{part.Name}  ·  {size(part)}");
                    found = true;
                }
                if (!found) lines.Add("No matching rated parts in the scanned game files.");
            }
            lines.Add("");
        }
    }

    private static double ContainerStat(PartsCatalog.Part part, string field) =>
        Math.Max(Stat(part, "ResourceContainerDefinition", field),
            Stat(part, "ResourceContainerInventoryDefinition", field));

    private static double Stat(PartsCatalog.Part part, string type, string field) =>
        part.Stats.Where(asset => asset.Type == type).Select(asset => asset.Number(field)).FirstOrDefault(value => value.HasValue) ?? 0;

    private static string Supply(PartsCatalog.Part part, string type, string field, double load)
    {
        double output = Stat(part, type, field);
        return $"{Math.Ceiling(load / output):N0} units · {output:N0} kW each";
    }
}
