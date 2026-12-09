using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class CockpitVoice
{
    internal enum Cue
    {
        None, Shutdown, Startup, BatteryCharge, CargoLoading, BerthArrival, BerthService,
        FinalChecks, ExtendedDock, DepartureHold, QraScramble, ApuStart, TakeoffClear, QraInterrogate,
        OxygenLow, HydrogenLow, BatteryLow, BatteryCritical,
        InsufficientLift, Hostile, Terrain, SinkRate, Dive, Climb, PullUp
    }

    private static readonly string DirectoryPath = Path.Combine(
        Path.GetDirectoryName(typeof(CockpitVoice).Assembly.Location)!, "Voices");
    private static readonly int Available = OperatingSystem.IsWindows()
        ? Enum.GetValues<Cue>().Where(cue => cue != Cue.None && File.Exists(PathFor(cue))).Aggregate(0, (mask, cue) => mask | Bit(cue))
        : 0;
    private static readonly ConcurrentQueue<(Entity Grid, Cue Cue, Cue? Background)> Events = new();
    private static readonly double QraClipSeconds = HasClip(Cue.QraScramble) ? Duration(PathFor(Cue.QraScramble)) : 0;
    private static long _endsAt;
    private static int _failed;
    private static Entity? _grid;
    private static Cue _playing;
    private static int _active, _pending, _procedure;
    private const string QraAlias = "tarian_qra_voice";
    private static long _qraPlayback;
    private static bool _qraPaused;

    internal static void Announce(Entity grid, Cue cue) => Events.Enqueue((grid, cue, null));
    internal static void SetProcedure(Entity grid, Cue cue, Cue background) => Events.Enqueue((grid, cue, background));
    internal static double QraSeconds => HasClip(Cue.QraScramble) ? Math.Max(5, QraClipSeconds) : 5;

    internal static bool HasClip(Cue cue) => (Available & ~Volatile.Read(ref _failed) & Bit(cue)) != 0;

    internal static Cue ForWarning(ShipGroundWarning.Warning warning) => warning switch
    {
        ShipGroundWarning.Warning.PullUp => Cue.PullUp,
        ShipGroundWarning.Warning.SinkRate => Cue.SinkRate,
        ShipGroundWarning.Warning.TerrainAhead or ShipGroundWarning.Warning.LowClearance => Cue.Terrain,
        ShipGroundWarning.Warning.HostileContact => Cue.Hostile,
        _ => Cue.None
    };

    internal static void Update(Entity? grid, EngineeringSnapshot? snapshot, string? worldKey)
    {
        if (!ReferenceEquals(_grid, grid) || snapshot is null)
        {
            StopLegacy();
            _grid = grid;
            _pending = _active = _procedure = 0;
        }
        while (Events.TryDequeue(out var announcement))
            if (snapshot is not null && ReferenceEquals(grid, announcement.Grid))
            {
                if (announcement.Background is not { } background)
                {
                    _pending |= Bit(announcement.Cue);
                    if (announcement.Cue == Cue.Shutdown)
                    {
                        _pending &= ~Bit(Cue.ApuStart);
                        if (_playing == Cue.ApuStart) StopLegacy();
                    }
                    continue;
                }
                int wanted = (Bit(announcement.Cue) | Bit(background)) & Available & ~Volatile.Read(ref _failed);
                int added = wanted & ~_procedure;
                int removed = _procedure & ~wanted;
                _pending = (_pending & ~removed) | added;
                if ((removed & Bit(_playing)) != 0)
                    StopLegacy();
                else if (_playing is Cue.BatteryCharge or Cue.CargoLoading && (added & Bit(announcement.Cue)) != 0)
                {
                    _pending |= wanted & Bit(_playing);
                    StopLegacy();
                }
                _procedure = wanted;
            }
        if (snapshot is null)
        {
            UpdateQra(worldKey, Cue.None, grid is not null);
            return;
        }

        bool gpws = CockpitAlerts.GpwsEnabled, tcas = CockpitAlerts.TcasEnabled;
        if ((!gpws && _playing is (Cue.PullUp or Cue.SinkRate or Cue.Terrain)) ||
            ((!tcas || ShipSafetySystem.QuietLowLevelAlerts) && _playing is (Cue.Climb or Cue.Dive)))
            StopLegacy();
        int active = gpws ? Bit(ForWarning(snapshot.GroundWarning)) : 0;
        if (tcas && !ShipSafetySystem.QuietLowLevelAlerts && snapshot.Traffic is { Resolution: "CLIMB" or "DIVE" } traffic)
            active |= Bit(traffic.Resolution == "DIVE" ? Cue.Dive : Cue.Climb);
        if (snapshot.Hostile is not null)
            active |= Bit(Cue.Hostile);
        double? battery = snapshot.BatteryCapacityMWh is > 0 ? snapshot.BatteryStoredMWh / snapshot.BatteryCapacityMWh : null;
        Add(Cue.BatteryCritical, battery, .10, .13);
        Add(Cue.BatteryLow, battery is > .10 ? battery : null, .20, .24);
        Add(Cue.HydrogenLow, snapshot.HydrogenFraction, .15, .19);
        Add(Cue.OxygenLow, snapshot.OxygenFraction, .15, .19);
        if (snapshot.Safety.LiftShortfall || snapshot.HasInsufficientLift && snapshot.Safety.AppliedRatio is > 0)
            active |= Bit(Cue.InsufficientLift);

        const int oneShot = (1 << (int)Cue.Shutdown) | (1 << (int)Cue.Startup) | (1 << (int)Cue.ApuStart);
        _pending = ((_pending & (active | oneShot | _procedure)) | (active & ~_active)) & Available & ~Volatile.Read(ref _failed);
        _active = active;

        if (_playing != Cue.None && Stopwatch.GetTimestamp() >= _endsAt)
            _playing = Cue.None;
        var next = _pending == 0 ? Cue.None : (Cue)System.Numerics.BitOperations.Log2((uint)_pending);
        if (UpdateQra(worldKey, next, grid is not null) || next == Cue.None)
            return;
        bool startApu = next == Cue.ApuStart && _playing is Cue.Shutdown or Cue.Startup;
        if (_playing != Cue.None && !startApu && (next < Cue.InsufficientLift || next <= _playing))
            return;
        StopLegacy();
        _pending &= ~Bit(next);
        Play(next);

        void Add(Cue cue, double? value, double entry, double exit)
        {
            if (value is double fraction && fraction < ((_active & Bit(cue)) != 0 ? exit : entry))
                active |= Bit(cue);
        }
    }

    internal static void Stop()
    {
        StopLegacy();
        CloseQra();
    }

    private static void StopLegacy()
    {
        if (_playing == Cue.None)
            return;
        PlaySound(null, IntPtr.Zero, 0);
        _playing = Cue.None;
    }

    private static void Play(Cue cue)
    {
        var path = PathFor(cue);
        double duration = Duration(path);
        const uint asyncFileNoDefault = 0x00020003;
        if (duration > 0 && PlaySound(path, IntPtr.Zero, asyncFileNoDefault))
        {
            _playing = cue;
            _endsAt = Stopwatch.GetTimestamp() + (long)(duration * Stopwatch.Frequency);
            Log.Write($"Cockpit voice · {cue}");
            return;
        }
        StopLegacy();
        Interlocked.Or(ref _failed, Bit(cue));
        Log.Write($"Cockpit voice · {cue} failed to play");
    }

    private static bool UpdateQra(string? worldKey, Cue pending, bool inCockpit)
    {
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var current = QraControl.AdvanceAudio(worldKey, now, inCockpit);
        if (_qraPlayback != 0 && (_qraPlayback != current?.Id || current?.Phase == QraAudioPhase.SecondarySkipped))
            CloseQra();
        if (current is not { } activation)
            return false;

        bool safety = _playing >= Cue.InsufficientLift || pending >= Cue.InsufficientLift;
        if (_qraPlayback == activation.Id)
        {
            if (_qraPaused)
            {
                if (safety) return false;
                StopLegacy();
                uint error = Mci($"resume {QraAlias}");
                if (error != 0) return QraError(activation.Id, $"resuming voice ({error})");
                _qraPaused = false;
                QraControl.AudioEvent(activation.Id, "QRA voice resumed");
                return true;
            }

            var mode = new StringBuilder(32);
            uint status = Mci($"status {QraAlias} mode", mode);
            if (status != 0) return QraError(activation.Id, $"reading playback status ({status})");
            if (mode.ToString() == "stopped")
            {
                CloseQra();
                QraControl.AudioCompleted(activation.Id, now);
                return false;
            }
            if (mode.ToString() != "playing")
                return QraError(activation.Id, $"unexpected playback mode {mode}");
            if (!safety) return true;

            uint pause = Mci($"pause {QraAlias}");
            if (pause != 0) return QraError(activation.Id, $"pausing for safety voice ({pause})");
            _qraPaused = true;
            QraControl.AudioEvent(activation.Id, "QRA voice paused for a flight safety warning");
            return false;
        }

        if (safety || !activation.OutputsReady ||
            activation.Phase is not (QraAudioPhase.ScramblePending or QraAudioPhase.SecondaryPending))
            return false;
        var cue = activation.Phase == QraAudioPhase.ScramblePending ? Cue.QraScramble : Cue.QraInterrogate;
        string path = PathFor(cue);
        double duration = HasClip(cue) ? Duration(path) : 0;
        if (duration <= 0) return QraError(activation.Id, $"{cue} WAV unavailable or invalid");
        StopLegacy();
        uint open = Mci($"open \"{path}\" type waveaudio alias {QraAlias}");
        if (open != 0) return QraError(activation.Id, $"opening {cue} ({open})");
        _qraPlayback = activation.Id;
        uint play = Mci($"play {QraAlias}");
        if (play != 0) return QraError(activation.Id, $"starting {cue} ({play})");
        QraControl.AudioStarted(activation.Id, duration);
        return true;
    }

    private static bool QraError(long id, string reason)
    {
        CloseQra();
        QraControl.AudioFailed(id, reason);
        return false;
    }

    private static void CloseQra()
    {
        if (_qraPlayback == 0) return;
        uint error = Mci($"close {QraAlias}");
        if (error != 0)
        {
            Mci($"stop {QraAlias}");
            Log.Write($"QRA · Audio device close failed ({error})");
        }
        _qraPlayback = 0;
        _qraPaused = false;
    }

    private static uint Mci(string command, StringBuilder? output = null) =>
        MciSendString(command, output, (uint)(output?.Capacity ?? 0), IntPtr.Zero);

    private static double Duration(string path)
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadUInt32() != 0x46464952)
                return 0;
            reader.ReadUInt32();
            if (reader.ReadUInt32() != 0x45564157)
                return 0;
            uint byteRate = 0;
            while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
            {
                uint type = reader.ReadUInt32();
                uint size = reader.ReadUInt32();
                long start = reader.BaseStream.Position;
                if (size > reader.BaseStream.Length - start)
                    return 0;
                if (type == 0x20746d66 && size >= 16)
                {
                    if (reader.ReadUInt16() != 1)
                        return 0;
                    reader.ReadUInt16();
                    reader.ReadUInt32();
                    byteRate = reader.ReadUInt32();
                }
                if (type == 0x61746164 && byteRate > 0)
                    return (double)size / byteRate;
                reader.BaseStream.Position = start + size + (size & 1);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return 0;
    }

    private static int Bit(Cue cue) => cue == Cue.None ? 0 : 1 << (int)cue;
    private static string PathFor(Cue cue) => Path.Combine(DirectoryPath, $"{cue}.wav");

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(string? sound, IntPtr module, uint flags);

    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode)]
    private static extern uint MciSendString(string command, StringBuilder? output, uint outputLength, IntPtr callback);
}
