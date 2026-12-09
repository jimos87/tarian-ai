using System.Text.Json;

namespace SE2TARIAN;

internal sealed class HudSettings
{
    public const double DefaultIdleSeconds = 60;
    public const int DefaultNearbyRadiusMetres = 2000;
    private DateTime? _lastWrite;
    private string? _lastError;

    public double IdleSeconds { get; private set; } = DefaultIdleSeconds;

    public int NearbyRadiusMetres { get; private set; } = DefaultNearbyRadiusMetres;
    public bool ReducedMotion { get; private set; }

    public void Reload(string path, Action<string> log)
    {
        try
        {
            if (!File.Exists(path))
            {
                _lastWrite = null;
                _lastError = null;
                IdleSeconds = DefaultIdleSeconds;
                NearbyRadiusMetres = DefaultNearbyRadiusMetres;
                ReducedMotion = false;
                return;
            }

            var lastWrite = File.GetLastWriteTimeUtc(path);
            if (_lastWrite == lastWrite)
                return;

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            double seconds = document.RootElement.TryGetProperty("idleSeconds", out var value)
                ? value.GetDouble() : DefaultIdleSeconds;
            if (!double.IsFinite(seconds) || seconds < 5 || seconds > 3600)
                throw new FormatException("idleSeconds must be between 5 and 3600.");

            int radius = document.RootElement.TryGetProperty("nearbyRadiusMetres", out var radiusValue)
                ? radiusValue.GetInt32() : DefaultNearbyRadiusMetres;
            if (radius < 100 || radius > 10000)
                throw new FormatException("nearbyRadiusMetres must be between 100 and 10000.");

            _lastWrite = lastWrite;
            _lastError = null;
            bool reducedMotion = document.RootElement.TryGetProperty("reducedMotion", out var motion) && motion.GetBoolean();
            ReducedMotion = reducedMotion;
            IdleSeconds = seconds;
            NearbyRadiusMetres = radius;
            log($"HUD settings applied. OLED timeout {IdleSeconds:0.##} s. Nearby radius {NearbyRadiusMetres} m.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or FormatException)
        {
            if (_lastError == ex.Message)
                return;
            _lastError = ex.Message;
            log($"HUD settings: {ex.Message} Keeping the previous settings.");
        }
    }
}
