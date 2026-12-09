using System.Text.Json;

namespace SE2TARIAN;

internal enum FlightPhase { Transit, Takeoff, Climb, Approach, Cruise, Work, Mining, Battle }

internal sealed record FlightSpeedSettings
{
    public float Transit { get; init; } = 750;
    public float Takeoff { get; init; } = 150;
    public float Climb { get; init; } = 65;
    public float Approach { get; init; } = 20;
    public float Cruise { get; init; } = 750;
    public float Work { get; init; } = 15;
    public float Mining { get; init; } = 12;
    public float Battle { get; init; } = 1000;

    internal float For(FlightPhase phase) => phase switch
    {
        FlightPhase.Takeoff => Takeoff,
        FlightPhase.Climb => Climb,
        FlightPhase.Approach => Approach,
        FlightPhase.Cruise => Cruise,
        FlightPhase.Work => Work,
        FlightPhase.Mining => Mining,
        FlightPhase.Battle => Battle,
        _ => Transit
    };

    internal static bool IsValidSpeed(double value) => double.IsFinite(value) && value is >= 1 and <= 3000;

    internal static FlightSpeedSettings Load(string path)
    {
        if (!File.Exists(path))
            return new();
        var speeds = JsonSerializer.Deserialize<FlightSpeedSettings>(File.ReadAllText(path));
        if (speeds is null || Enum.GetValues<FlightPhase>().Any(phase => !IsValidSpeed(speeds.For(phase))))
            throw new InvalidDataException("Flight speed limits must be from 1 to 3,000 km/h.");
        return speeds;
    }

    internal void Save(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string staging = Path.Combine(directory, $"flight-speeds-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
