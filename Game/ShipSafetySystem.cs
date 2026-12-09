using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Keen.Game2.Simulation;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ShipSafetySystem
{
    private const float CruiseAcceleration = 3f;
    private const float SpeedUnits = 3.6f;

    private sealed record PilotGrid(Scene Scene, DEntity Grid, Vector3 GlobalGravity);
    private readonly record struct Frame(PilotGrid Target, Vector3 Gravity);
    internal readonly record struct Reading(bool Enabled, bool Limiting, double? AppliedRatio, bool Available,
        bool LiftShortfall = false);
    private sealed record Sample(PilotGrid Target, bool Limiting, double? AppliedRatio, bool LiftShortfall, long Time);
    private static PilotGrid? _pilot;
    private static PilotGrid? _cruisePilot;
    private static Sample? _last;
    private static Feature _feature = null!;
    private static FieldInfo _scene = null!;
    private static volatile bool _enabled = true;
    internal static volatile bool SpeedLimitEnabled;
    private static readonly string SpeedSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "TARIAN", "flight-speeds.json");
    private static FlightSpeedSettings _speeds = new();
    private static volatile FlightPhase _pilotMode;
    private static long _lastLimitTrace;
    internal static FlightSpeedSettings Speeds => Volatile.Read(ref _speeds);
    internal static bool QuietLowLevelAlerts => _pilotMode is FlightPhase.Approach or FlightPhase.Mining;
    internal static string SpeedModeLabel => _pilotMode.ToString();
    internal static float SpeedLimitKph => Speeds.For(_pilotMode);
    private static float CruiseKph => Speeds.Cruise;
    internal static float EffectiveCruiseKph => SpeedLimitEnabled ? Math.Min(CruiseKph, SpeedLimitKph) : CruiseKph;
    internal static bool CruiseEnabled => Volatile.Read(ref _cruisePilot) is not null;
    internal static void CancelCruise() => Volatile.Write(ref _cruisePilot, null);

    internal static bool SaveSpeeds(FlightSpeedSettings speeds)
    {
        try
        {
            speeds.Save(SpeedSettingsPath);
            Volatile.Write(ref _speeds, speeds);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"Flight speed settings could not be saved · {ex.Message}");
            return false;
        }
    }

    internal static void Declare()
    {
        try { Volatile.Write(ref _speeds, FlightSpeedSettings.Load(SpeedSettingsPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Log.Write($"Flight speed settings could not be loaded · {ex.Message}");
        }
        _feature = Feature.Define("TARIAN Ship Safety System", feature =>
        {
            _scene = feature.NeedField(typeof(EntityData<ActiveThrustData>), "_scene")!;
            feature.Prefix(typeof(ThrustComponent), "ComputeThrust", typeof(ShipSafetySystem), nameof(BeforeThrust));
            feature.Postfix(typeof(ThrustComponent), "ComputeThrust", typeof(ShipSafetySystem), nameof(AfterThrust));
        });
    }

    internal static void Toggle()
    {
        _enabled = !_enabled;
        Volatile.Write(ref _last, null);
        Log.Write($"Ship Safety System · {(_enabled ? "ON · 1.50 TWR" : "OFF")}");
    }

    internal static void ToggleSpeedLimit()
    {
        SpeedLimitEnabled = !SpeedLimitEnabled;
        Log.Write($"Flight controls · speed limiter {(SpeedLimitEnabled ? $"{SpeedModeLabel} · {SpeedLimitKph:0.#} km/h" : "off")}");
    }

    internal static void CycleFlightMode()
    {
        if (Volatile.Read(ref _pilot) is null)
            return;
        _pilotMode = _pilotMode == FlightPhase.Battle ? FlightPhase.Transit : _pilotMode + 1;
        SpeedLimitEnabled = true;
        Log.Write($"Flight controls · selected {SpeedModeLabel} · cap {SpeedLimitKph:0.#} km/h");
    }

    internal static void ToggleCruise()
    {
        var pilot = Volatile.Read(ref _pilot);
        Volatile.Write(ref _cruisePilot, CruiseEnabled ? null : pilot);
        Log.Write($"Flight controls · cruise {(CruiseEnabled ? $"{EffectiveCruiseKph:0.#} km/h" : "off")}");
    }

    internal static void SetPilot(Scene? scene, DEntity grid, Vector3 globalGravity)
    {
        var previous = Volatile.Read(ref _pilot);
        if (scene is null)
        {
            Volatile.Write(ref _pilot, null);
            Volatile.Write(ref _cruisePilot, null);
            Volatile.Write(ref _last, null);
        }
        else if (previous?.Scene != scene || !previous.Grid.Equals(grid))
        {
            Volatile.Write(ref _cruisePilot, null);
            Volatile.Write(ref _pilot, new PilotGrid(scene, grid, globalGravity));
            Volatile.Write(ref _last, null);
        }
        else if (previous.GlobalGravity != globalGravity)
        {
            var updated = previous with { GlobalGravity = globalGravity };
            Volatile.Write(ref _pilot, updated);
            Interlocked.CompareExchange(ref _cruisePilot, updated, previous);
        }
    }

    internal static Reading Read()
    {
        var last = Volatile.Read(ref _last);
        if (!_enabled || last is null || !ReferenceEquals(last.Target, Volatile.Read(ref _pilot)) ||
            Stopwatch.GetElapsedTime(last.Time).TotalSeconds > 2)
            return new(_enabled, false, null, _feature.On);
        return new(_enabled, last.Limiting, last.AppliedRatio, _feature.On, last.LiftShortfall);
    }

    private static void BeforeThrust(DEntity entity, EntityData<ActiveThrustData> activeThrustData,
        Optional<CustomGravity> gravityData, out Frame? __state)
    {
        __state = null;
        var target = Volatile.Read(ref _pilot);
        if (target is null || (!_enabled && !SpeedLimitEnabled && !CruiseEnabled) ||
            !target.Grid.Equals(entity) || !ReferenceEquals(target.Scene, _scene.GetValue(activeThrustData)))
            return;
        Vector3 gravity = gravityData.HasValue ? gravityData.Value.Value : target.GlobalGravity;
        if (float.IsFinite(gravity.LengthSquared()))
            __state = new Frame(target, gravity);
    }

    private static void AfterThrust(DEntity entity, EntityData<ActiveThrustData> activeThrustData,
        in WorldTransform worldTransform, in RigidBodyMassProperties massData, in MaxThrustData thrustData,
        in RigidBodyData rigidBodyData, in ControlData controlData, Optional<SoftSpeedLimitData> speedLimit,
        Optional<CustomGravity> gravityData, Frame? __state)
    {
        if (__state is not { } frame || !ReferenceEquals(frame.Target, Volatile.Read(ref _pilot)) ||
            !float.IsFinite(massData.Mass) || massData.Mass <= 0 || massData.InvMass <= 0)
            return;

        ref readonly var active = ref activeThrustData.TryGetReadPtr(entity);
        bool hasActive = !Unsafe.IsNullRef(in active);
        var original = hasActive ? active.ComputedThrustPerFrame : Vector3.Zero;
        float dt = (float)UpdateTime.TIME_PER_FRAME.TotalSeconds;
        float massStep = massData.Mass * dt;
        var appliedGravity = gravityData.HasValue ? gravityData.Value.Value : frame.Gravity;
        var gravityOffset = WorldTransform.TransformDirectionInv(appliedGravity - frame.Gravity, worldTransform) * massStep;
        var localGravity = WorldTransform.TransformDirectionInv(frame.Gravity, worldTransform);
        var velocity = WorldTransform.TransformDirectionInv(rigidBodyData.LinearVelocity, worldTransform);
        if (!float.IsFinite((original + gravityOffset).LengthSquared()) || !float.IsFinite(velocity.LengthSquared()))
            return;

        var positive = thrustData.Regular.Positive * dt;
        var negative = thrustData.Regular.Negative * dt;
        var impulse = original + gravityOffset;
        float gravity = localGravity.Length();
        bool limitEnabled = SpeedLimitEnabled;
        float configuredLimit = SpeedLimitKph / SpeedUnits;
        bool cruise = ReferenceEquals(frame.Target, Volatile.Read(ref _cruisePilot));
        if (cruise && controlData.Movement.LengthSquared() > .01f)
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _cruisePilot, null, frame.Target), frame.Target))
                Log.Write("Flight controls · cruise cancelled by manual movement");
            cruise = false;
        }
        if (cruise)
        {
            float target = Math.Min(CruiseKph / SpeedUnits, limitEnabled ? configuredLimit : float.PositiveInfinity);
            if (speedLimit.HasValue)
            {
                // Reserve room for existing lateral and vertical velocity inside the vanilla cap.
                float nativeSpeed = speedLimit.Value.Speed;
                target = Math.Min(target, MathF.Sqrt(Math.Max(0,
                    nativeSpeed * nativeSpeed - velocity.X * velocity.X - velocity.Y * velocity.Y)));
            }
            float wantedZ = Math.Clamp((-target - velocity.Z) * .8f, -CruiseAcceleration, CruiseAcceleration);
            impulse.Z = AdjustAxis(impulse.Z, (wantedZ - localGravity.Z) * massStep, positive.Z, negative.Z);
        }

        bool safety = _enabled;
        var up = gravity >= .05f ? -localGravity / gravity : Vector3.Up;
        if (safety)
        {
            var fore = Vector3.Forward - up * Vector3.Dot(Vector3.Forward, up);
            float length = fore.Length();
            if (length > .05f)
            {
                fore /= length;
                float along = Vector3.Dot(impulse, fore);
                float max = .5f * (gravity >= .05f ? gravity : 9.80665f) * massStep;
                impulse = Correct(impulse, fore, Math.Clamp(along, -max, max) - along, positive, negative);
            }
        }

        bool limiting = false;
        bool lifting = false;
        bool shortfall = false;
        double? ratio = null;
        if (safety && gravity >= .05f)
        {
            float lift = Vector3.Dot(impulse, up);
            float target = (float)EngineeringAssessment.SafetyLiftRatio * gravity * massStep;
            lifting = Vector3.Dot(controlData.Movement, up) > .1f;
            if (lift > target || lifting)
            {
                impulse = Correct(impulse, up, target - lift, positive, negative);
                limiting = lift > target;
            }
            ratio = Math.Max(0, Vector3.Dot(impulse, up) / (gravity * massStep));
            shortfall = lifting && ratio < EngineeringAssessment.SafetyLiftRatio - .001;
        }

        long now = Stopwatch.GetTimestamp();
        if (limitEnabled)
        {
            // Apply the cap to the final ship-local X/Z thrust. Pitch can put gravity and
            // the lift adjustment into this plane. Leave local Y thrust and speed alone.
            var horizontal = new Vector3(velocity.X, 0, velocity.Z);
            var gravityStep = new Vector3(localGravity.X, 0, localGravity.Z) * dt;
            var predicted = horizontal + new Vector3(impulse.X, 0, impulse.Z) * massData.InvMass + gravityStep;
            float planarSpeed = horizontal.Length();
            float predictedSpeed = predicted.Length();
            float correction = (float)EngineeringAssessment.SpeedLimitCorrection(planarSpeed, predictedSpeed,
                configuredLimit, CruiseAcceleration * dt) * massData.Mass;
            if (correction > 0)
                impulse = Correct(impulse, predicted / predictedSpeed, -correction, positive, negative);
            if (ratio.HasValue)
            {
                ratio = Math.Max(0, Vector3.Dot(impulse, up) / (gravity * massStep));
                shortfall = lifting && ratio < EngineeringAssessment.SafetyLiftRatio - .001;
            }

            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastLimitTrace), now).TotalSeconds >= 5)
            {
                Interlocked.Exchange(ref _lastLimitTrace, now);
                var expected = horizontal + new Vector3(impulse.X, 0, impulse.Z) * massData.InvMass + gravityStep;
                Log.Write($"Flight limiter · {SpeedModeLabel} · grid {entity} · forward/side {planarSpeed * SpeedUnits:0.0} km/h · " +
                    $"cap {configuredLimit * SpeedUnits:0.0} km/h · up/down {velocity.Y * SpeedUnits:+0.0;-0.0;0.0} km/h · " +
                    $"next step {expected.Length() * SpeedUnits:0.0} km/h · {(correction > 0 ? "limiting" : "clear")}");
            }
        }

        var result = impulse - gravityOffset;
        if ((result - original).LengthSquared() > 1e-10f)
            activeThrustData[entity].ComputedThrustPerFrame = result;

        var previous = Volatile.Read(ref _last);
        if (safety && (previous is null || previous.Limiting != limiting || previous.LiftShortfall != shortfall ||
            Stopwatch.GetElapsedTime(previous.Time, now).TotalSeconds >= .2))
            Volatile.Write(ref _last, new Sample(frame.Target, limiting, ratio, shortfall, now));
    }

    // Preserve native impulses already beyond the regular budget, while bounding additional thrust.
    private static float AdjustAxis(float current, float desired, float positive, float negative) =>
        Math.Clamp(desired, Math.Min(current, -negative), Math.Max(current, positive));

    private static Vector3 Correct(Vector3 impulse, Vector3 axis, float change, Vector3 positive, Vector3 negative)
    {
        var delta = axis * change;
        return new Vector3(
            AdjustAxis(impulse.X, impulse.X + delta.X, positive.X, negative.X),
            AdjustAxis(impulse.Y, impulse.Y + delta.Y, positive.Y, negative.Y),
            AdjustAxis(impulse.Z, impulse.Z + delta.Z, positive.Z, negative.Z));
    }
}
