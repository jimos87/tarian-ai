namespace SE2TARIAN;

internal readonly record struct WorldPosition(double X, double Y, double Z);
internal sealed record GridContact(string Name, double Metres, bool IsStatic, int GridId = -1);

internal sealed record AwarenessSnapshot(
    HudMode Mode,
    WorldPosition Position,
    string? GridName,
    string? Region,
    double? GravityG,
    string? Atmosphere,
    double? TemperatureC,
    int? NearbyGrids,
    string? NearestGrid,
    double? NearestGridMetres,
    bool NearbyPartial,
    int? NearestGridId = null,
    bool NearestGridStatic = false,
    IReadOnlyList<GridContact>? Contacts = null)
{
    public string LocationLine => Region is null
        ? $"World XYZ   {Position.X:N0} / {Position.Y:N0} / {Position.Z:N0} m"
        : $"Near {Region}  ·  XYZ {Position.X:N0} / {Position.Y:N0} / {Position.Z:N0} m";

    public string EnvironmentLine
    {
        get
        {
            string gravity = GravityG is double g ? $"{g:0.00} g" : "unavailable";
            string temperature = TemperatureC is double c ? $"{c:0.#} °C" : "unavailable";
            return $"Gravity {gravity}  ·  {Atmosphere ?? "Atmosphere unavailable"}  ·  Temp {temperature}";
        }
    }

    public string NearbyLine => NearbyGrids switch
    {
        null => "Nearby grids  ·  scan unavailable",
        0 when NearbyPartial => "Nearby grids  ·  partial scan, none observed",
        0 => "Nearby grids  ·  none detected",
        _ => $"Nearby grids  ·  {NearbyGrids}{(NearbyPartial ? "+  ·  partial scan" : "")}  ·  {NearestGrid} ({NearestGridMetres:N0} m)"
    };
}

