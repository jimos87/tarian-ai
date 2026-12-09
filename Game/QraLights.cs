using System.Collections.Concurrent;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class QraLights
{
    private sealed record NormalLight(ColorLinear Color, float Brightness, ColorLinear Applied)
    {
        internal float EmergencyBrightness => Math.Max(1f, Brightness);
    }

    private static readonly ColorLinear Red = new(.694f, .070f, .070f);
    private static readonly ColorLinear Orange = new(.90f, .29f, .035f);
    private static readonly ColorLinear Amber = new(.90f, .58f, .045f);
    private static readonly ConcurrentDictionary<LightComponent, NormalLight> Active = new();
    private static Session? _session;
    private static CubeGridComponent[] _automaticGrids = [];
    private static int _reportedCount = -1;
    private static int _reportedLevel = 5;
    private static bool _reportedQra;

    internal static bool Owns(LightComponent light) => Active.ContainsKey(light);

    internal static ColorLinear NormalColor(LightComponent light) =>
        Active.TryGetValue(light, out var original) ? original.Color : light.LightColor;

    internal static void RestoreNormalWhenReleased(LightComponent light, ColorLinear color, float? brightness)
    {
        if (Active.TryGetValue(light, out var original))
            Active[light] = original with { Color = color, Brightness = brightness ?? original.Brightness };
    }

    internal static void Tick(Session server, string key, double now)
    {
        if (!ReferenceEquals(_session, server))
        {
            Release();
            _session = server;
        }

        int level = IffService.Read(key)?.Defcon?.Level ?? 5;
        bool qra = QraControl.EmergencyLightsActive(key, level);
        if (!qra && level == 5)
        {
            if (!Active.IsEmpty || _reportedCount >= 0)
                Release();
            QraControl.RegisterOutputs(key, lights: 0);
            return;
        }

        if (_automaticGrids.Length == 0)
        {
            _automaticGrids = FindAutomaticGrids(server, RewardEligibility.Capture(server, key));
            if (_automaticGrids.Length > 0)
                Log.Write($"Alert lighting · automatic scope · {string.Join(", ", _automaticGrids.Select(grid => grid.DisplayName.EvaluateText()))}");
        }
        var color = qra || level <= 2 ? Red : level == 3 ? Orange : Amber;
        var designated = new HashSet<LightComponent>();

        foreach (var grid in _automaticGrids)
        {
            if (!EntityInternalSignalsApi.Constructed(grid.Entity)) continue;
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block is null || block is FunctionalBlockComponent functional && BerthSignals.IsSignalLight(functional.DisplayName.EvaluateText())) continue;
                Apply(block.Entity);
            }
        }
        foreach (var light in Active.Keys)
            if (!designated.Contains(light))
                Restore(light);
        QraControl.RegisterOutputs(key, lights: qra ? designated.Count : 0);
        if (_reportedCount != designated.Count || _reportedLevel != level || _reportedQra != qra)
        {
            _reportedCount = designated.Count;
            _reportedLevel = level;
            _reportedQra = qra;
            Log.Write($"Alert lighting · DEFCON {level}{(qra ? " · QRA active" : "")} · {designated.Count} light components");
        }

        void Apply(Entity entity)
        {
            foreach (var component in entity.Components)
            {
                if (component is not LightComponent light || !designated.Add(light)) continue;
                var original = Active.GetOrAdd(light, lamp => new(lamp.LightColor, lamp.LightBrightness, color));
                if (!original.Applied.Equals(color)) Active[light] = original with { Applied = color };
                if (!light.LightColor.Equals(color)) light.LightColor = color;
                if (light.LightBrightness != original.EmergencyBrightness) light.LightBrightness = original.EmergencyBrightness;
            }
        }
    }

    private static CubeGridComponent[] FindAutomaticGrids(Session server, RewardEligibility eligibility)
    {
        if ((long)eligibility.Player == 0) return [];
        var controlled = EngineeringTelemetry.ReadControlledGrid(Sessions.Client)?.TryGet<CubeGridComponent>();
        if (controlled is not null)
        {
            var grids = new HashSet<CubeGridComponent>();
            if (Owned(controlled)) grids.Add(controlled);
            foreach (var block in controlled.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block?.Entity.TryGet<ConnectorComponent>() is not { IsConnected: true } connector ||
                    connector.ConnectedEntity?.TryGet<CubeBlockComponent>()?.Grid is not { } berth ||
                    !IsFixed(berth) || !Owned(berth)) continue;
                grids.Add(berth);
            }
            return grids.ToArray();
        }

        var character = server.GetEntitiesOfType<CharacterComponent>()
            .FirstOrDefault(entity => entity.TryGet<OwnershipComponent>()?.Owner == eligibility.Player);
        if (character is null) return [];
        var position = character.Data.GetWorldTransform().Position;
        CubeGridComponent? nearest = null;
        double nearestSquared = 500 * 500;
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (entity.TryGet<CubeGridComponent>() is not { } grid || !IsFixed(grid)) continue;
            double squared = (entity.Data.GetWorldTransform().Position - position).LengthSquared();
            if (!double.IsFinite(squared) || squared >= nearestSquared || !Owned(grid)) continue;
            nearest = grid;
            nearestSquared = squared;
        }
        return nearest is null ? [] : [nearest];

        bool Owned(CubeGridComponent grid) =>
            eligibility.Includes(grid.Entity) || ShipyardRegistry.Owner(grid) == eligibility.Player;

        static bool IsFixed(CubeGridComponent grid) =>
            grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType == BodyArgs.Motion.Static;
    }

    internal static void Preserve(LightComponent light, LightObjectBuilder builder)
    {
        if (!Active.TryGetValue(light, out var normal)) return;
        if (builder.LightColor.Equals(normal.Applied)) builder.LightColor = normal.Color;
        if (builder.LightBrightness == normal.EmergencyBrightness) builder.LightBrightness = normal.Brightness;
    }

    internal static void Release(Scene? scene = null)
    {
        if (scene is not null && !ReferenceEquals(scene, _session?.Scene)) return;
        int count = Active.Count;
        foreach (var light in Active.Keys)
            Restore(light);
        _automaticGrids = [];
        _reportedCount = -1;
        _reportedLevel = 5;
        _reportedQra = false;
        if (count > 0) Log.Write($"Alert lighting · restored {count} light components");
    }

    private static void Restore(LightComponent light)
    {
        if (!Active.TryRemove(light, out var normal) || !EntityInternalSignalsApi.Constructed(light.Entity))
            return;
        light.LightColor = normal.Color;
        light.LightBrightness = normal.Brightness;
    }
}
