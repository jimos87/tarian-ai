using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels.TerrainBrushes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class DrillRadiusOverlay
{
    internal readonly record struct Radius(WorldTransform Transform, float Metres, bool Primary);
    internal sealed record Sample(Session Server, Entity Grid, long MeasuredAt, Radius[] Radii);
    private static MethodBase? _getShape;
    private static volatile bool _enabled;
    private static Sample? _sample;
    private static long _nextRead;

    internal static void Bind(Feature feature) =>
        _getShape = feature.NeedMethod(typeof(DrillComponent), "GetShapeArgs", args: [typeof(bool)]);

    internal static void Toggle() => _enabled = !_enabled;

    internal static Sample? Read() => _enabled && Volatile.Read(ref _sample) is { } sample &&
        Environment.TickCount64 - sample.MeasuredAt < 350 &&
        EngineeringTelemetry.IsCurrentServer(sample.Server) &&
        ReferenceEquals(EngineeringTelemetry.ReadControlledGrid(Sessions.Client), sample.Grid) ? sample : null;

    internal static void Update(Session server, Entity? grid)
    {
        if (!_enabled || grid?.TryGet<CubeGridComponent>() is not { } ship || _getShape is not { } getShape)
        {
            Volatile.Write(ref _sample, null);
            return;
        }
        long now = Environment.TickCount64;
        if (now < _nextRead && ReferenceEquals(Volatile.Read(ref _sample)?.Grid, grid))
            return;
        _nextRead = now + 100;
        var radii = new List<Radius>();
        foreach (var block in ship.CubeBlockStorage.GetAllCubeBlocks())
        {
            if (block is not FunctionalBlockComponent || block.EffectiveBuildProgress < BlueprintProduction.FinishedIntegrity ||
                block.Entity.TryGet<DrillComponent>() is not { } drill)
                continue;
            Add(drill, true);
            Add(drill, false);
        }
        Volatile.Write(ref _sample, new Sample(server, grid, now, radii.ToArray()));

        void Add(DrillComponent drill, bool primary)
        {
            if (getShape.Invoke(drill, [primary]) is ValueTuple<ShapeDefinition, WorldTransform> brush &&
                brush.Item1 is SphereShapeDefinition { Radius: > 0 } sphere && float.IsFinite(sphere.Radius))
                radii.Add(new Radius(brush.Item2, sphere.Radius, primary));
        }
    }
}
