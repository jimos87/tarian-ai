using System.Diagnostics;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class QraControl
{
    private sealed record Activation(long Id, string Reason, DateTimeOffset Since, QraAudioSequence Audio,
        double OutputsBy, Action<long>? StandDown, bool DefconTriggered);
    private sealed record Command(string Key, string? Reason, bool DefconTriggered = false);
    private static readonly object Gate = new();
    private static readonly Queue<(string Key, string Message)> History = new();
    private static string? _key;
    private static Activation? _active;
    private static Command? _pending;
    private static long _lastId;
    private static int _lights, _displays;
    private static bool _lightsSampled, _displaysSampled;
    private static string _audio = "Standby";

    internal static QraView Read(string key)
    {
        lock (Gate)
        {
            if (key != _key)
                return new(false, null, null, "Standby", 0, 0);
            string audio = _active?.Audio is { Phase: QraAudioPhase.Countdown } countdown
                ? $"Secondary call in {Math.Max(0, Math.Ceiling(countdown.SecondaryDue - Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency))} s"
                : _audio;
            return new(_active is not null, _active?.Reason, _active?.Since, audio, _lights, _displays);
        }
    }

    internal static bool EmergencyLightsActive(string key, int defconLevel)
    {
        lock (Gate)
            return key == _key && _active is { } active && (!active.DefconTriggered || defconLevel < 5);
    }

    internal static long? ActivationId
    {
        get { lock (Gate) return _active?.Id; }
    }

    internal static bool PilotInShip => EngineeringTelemetry.ReadControlledGrid(Sessions.Client) is not null;

    internal static string RequestActivation(string key, string reason, bool defconTriggered = false)
    {
        lock (Gate)
        {
            if (!PilotInShip) return "Sit in a ship cockpit before requesting QRA.";
            if (_active is not null && key == _key || _pending is { Reason: not null } pending && pending.Key == key)
                return "QRA is already active or queued.";
            _pending = new(key, reason, defconTriggered);
            return "QRA activation queued.";
        }
    }

    internal static string StandDown(string key)
    {
        lock (Gate)
        {
            FlightDeparture.CancelPendingQra();
            _pending = new(key, null);
            return "QRA stand-down queued.";
        }
    }

    internal static bool Activate(string reason, Func<bool>? prepare = null, Action<long>? standDown = null, bool defconTriggered = false)
    {
        lock (Gate)
        {
            if (_key is null || !PilotInShip || _active is not null || _pending is { Reason: null } || prepare?.Invoke() == false)
                return false;
            _active = new(++_lastId, reason, DateTimeOffset.UtcNow, new QraAudioSequence(),
                Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency + 4, standDown, defconTriggered);
            _lightsSampled = _displaysSampled = false;
            _audio = "Initial scramble queued · applying emergency outputs";
            Record($"Activation {_active.Id} · {reason} · {_audio}");
            return true;
        }
    }

    internal static void Tick(string? key)
    {
        (string Key, string Message)[] entries;
        Activation? standingDown = null;
        lock (Gate)
        {
            if (_key != key)
            {
                Reset("World changed");
                _key = key;
                _lights = _displays = 0;
                _audio = "Standby";
            }
            if (_pending is { } command)
            {
                _pending = null;
                if (key is not null && key == command.Key)
                {
                    if (command.Reason is { } reason)
                        Activate(reason, defconTriggered: command.DefconTriggered);
                    else
                    {
                        standingDown = _active;
                        Reset("Manual stand-down");
                    }
                }
            }
            entries = History.ToArray();
            History.Clear();
        }
        if (standingDown is { } cancelled)
            cancelled.StandDown?.Invoke(cancelled.Id);
        foreach (var entry in entries)
            IffService.Record(entry.Key, "QRA", entry.Message);
    }

    internal static void RegisterOutputs(string key, int? lights = null, int? displays = null)
    {
        lock (Gate)
        {
            if (_key != key) return;
            _lights = lights ?? _lights;
            _displays = displays ?? _displays;
            if (_active is not null)
            {
                _lightsSampled |= lights.HasValue;
                _displaysSampled |= displays.HasValue;
            }
        }
    }

    internal static (long Id, QraAudioPhase Phase, bool OutputsReady)? AdvanceAudio(string? key, double now, bool inCockpit)
    {
        lock (Gate)
        {
            if (key is null || _key != key || _active is not { } active)
                return null;
            if (active.Audio.Advance(now, inCockpit))
                AudioEvent(active.Id, active.Audio.Phase == QraAudioPhase.SecondaryPending
                    ? "Secondary queued after 10-second countdown"
                    : "Secondary omitted · player is outside a cockpit");
            return (active.Id, active.Audio.Phase, _lightsSampled && _displaysSampled || now >= active.OutputsBy);
        }
    }

    internal static void AudioStarted(long id, double duration)
    {
        lock (Gate)
            if (_active is { } active && active.Id == id && active.Audio.Begin())
            {
                if (active.Audio.Phase == QraAudioPhase.ScramblePlaying && (!_lightsSampled || !_displaysSampled))
                    Record($"Activation {id} · output sampling deadline passed · lights sampled {_lightsSampled} · displays sampled {_displaysSampled}");
                AudioEvent(id, $"{(active.Audio.Phase == QraAudioPhase.ScramblePlaying ? "Scramble" : "Secondary")} playing · {duration:0.###} s");
            }
    }

    internal static void AudioCompleted(long id, double now)
    {
        lock (Gate)
            if (_active is { } active && active.Id == id && active.Audio.Complete(now))
                AudioEvent(id, active.Audio.Phase == QraAudioPhase.Countdown
                    ? $"Scramble playback completed · {QraAudioSequence.DelaySeconds}-second countdown started"
                    : "Secondary playback completed");
    }

    internal static void AudioFailed(long id, string reason)
    {
        lock (Gate)
            if (_active is { } active && active.Id == id)
            {
                active.Audio.Fail();
                AudioEvent(id, $"Audio failed · {reason}");
            }
    }

    internal static void AudioEvent(long id, string message)
    {
        lock (Gate)
            if (_active?.Id == id)
            {
                _audio = message;
                Record($"Activation {id} · {message}");
            }
    }

    private static void Reset(string reason)
    {
        if (_active is not { } active) return;
        Record($"Activation {active.Id} · {reason} · audio cancelled from {active.Audio.Phase}");
        active.Audio.Cancel();
        _active = null;
        _audio = "Standby";
    }

    private static void Record(string message)
    {
        Log.Write($"QRA · {message}");
        if (_key is not null) History.Enqueue((_key, message));
    }
}
