using Keen.Game2.Simulation.WorldObjects.CubeGrids;

namespace SE2TARIAN.Game;

internal sealed record PortRules(string Name, string? Controller, bool FactionAccess, bool CargoService)
{
    private const string FactionTag = "[Faction Port]";
    private const string NoCargoTag = "[No Cargo]";
    private const string TowerPrefix = "[Tower:";

    internal static PortRules Read(CubeGridComponent station)
    {
        string name = station.DisplayName.EvaluateText() ?? "Station";
        bool faction = name.Contains(FactionTag, StringComparison.OrdinalIgnoreCase);
        bool cargo = !name.Contains(NoCargoTag, StringComparison.OrdinalIgnoreCase);
        string? controller = null;
        int start = name.IndexOf(TowerPrefix, StringComparison.OrdinalIgnoreCase);
        int end = start < 0 ? -1 : name.IndexOf(']', start + TowerPrefix.Length);
        if (end >= 0)
        {
            controller = ShipyardRegistry.CleanName(name[(start + TowerPrefix.Length)..end]);
            name = name.Remove(start, end - start + 1);
        }
        name = name.Replace(FactionTag, "", StringComparison.OrdinalIgnoreCase)
            .Replace(NoCargoTag, "", StringComparison.OrdinalIgnoreCase).Trim();
        return new(name.Length == 0 ? "Station" : name, controller, faction, cargo);
    }
}
