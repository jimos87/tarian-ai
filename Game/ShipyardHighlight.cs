using System.Reflection;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;
using Keen.VRage.UI.EngineComponents;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class ShipyardHighlight
{
    private sealed record Highlight(Session Server, string Name, Vector3D Min, Vector3D Max, bool Repair);
    private static Highlight? _highlight;
    private static Feature _feature = null!;
    private static FieldInfo _render = null!, _camera = null!, _definition = null!, _ui = null!;

    internal static void Declare() => _feature = Feature.Define("TARIAN Shipyard Target Highlight", feature =>
    {
        var renderer = typeof(GPSMarkerRenderSessionComponent);
        _render = feature.NeedField(renderer, "_renderContracts")!;
        _camera = feature.NeedField(renderer, "_cameraComponent")!;
        _definition = feature.NeedField(renderer, "_definition")!;
        _ui = feature.NeedField(renderer, "_uiEngineComponent")!;
        feature.Postfix(renderer, "DrawHUDMarkers", typeof(ShipyardHighlight), nameof(Draw));
    });

    internal static void Update(Session server, BlueprintProduction.WeldTarget? target)
    {
        if (target is null)
        {
            Volatile.Write(ref _highlight, null);
            return;
        }

        Vector3D min = new(double.PositiveInfinity);
        Vector3D max = new(double.NegativeInfinity);
        if (target.Grid is { } grid && EntityInternalSignalsApi.Constructed(grid.Entity))
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
                if (block is not null)
                    Add(block.Entity.Data.GetWorldTransform().Position);
        var registry = server.TryGet<GridProjectionsSessionComponent>();
        foreach (var projection in target.Projections)
            if (projection.Source.Entity is { } entity && EntityInternalSignalsApi.Constructed(entity))
                foreach (var (builder, _) in BlueprintProduction.LiveProjectedBlocks(projection.Source))
                    if (BlueprintProduction.TryProjectedPosition(registry, projection.Source, builder, out var position))
                        Add(position);
        Volatile.Write(ref _highlight, double.IsFinite(min.X)
            ? new Highlight(server, target.Name, min - new Vector3D(.75), max + new Vector3D(.75), target.Repair)
            : null);

        void Add(Vector3D position)
        {
            min = Vector3D.Min(min, position);
            max = Vector3D.Max(max, position);
        }
    }

    private static void Draw(GPSMarkerRenderSessionComponent __instance)
    {
        _feature.Run(() => DrawHighlights(__instance));
    }

    private static void DrawHighlights(GPSMarkerRenderSessionComponent renderer)
    {
        if (_ui.GetValue(renderer) is not UIEngineComponent ui || !ui.ScreenManager.UIVisible ||
            _camera.GetValue(renderer) is not CameraComponent camera ||
            _render.GetValue(renderer) is not RenderContracts render)
            return;
        GridScanner.UpdateView(camera.Data.GetWorldTransform());
        if (DrillRadiusOverlay.Read() is { } drills)
            DrawDrillRadii(renderer, camera, render, drills.Radii);
        if (Volatile.Read(ref _highlight) is { } yard && EngineeringTelemetry.IsCurrentServer(yard.Server))
            DrawTarget(renderer, camera, render, yard.Min, yard.Max,
                $"{(yard.Repair ? "REPAIR" : "CONSTRUCTION")} · {yard.Name}",
                yard.Repair ? new ColorSRGB(255, 190, 87) : new ColorSRGB(65, 222, 237));
        if (GridScanner.Read() is { } scan && EngineeringTelemetry.IsCurrentServer(scan.Server))
            DrawTarget(renderer, camera, render, scan.Min, scan.Max, scan.Caption,
                scan.Hostile ? new ColorSRGB(255, 112, 111) : new ColorSRGB(65, 222, 237));
        else if (GridScanner.ShowNoContact && _definition.GetValue(renderer) is GPSMarkersSessionComponentDefinition definition)
        {
            var system = render.GetUISystem();
            var font = system.GetFont(definition.Font.File);
            using var batch = system.CreateImmediateMainViewBatch(50);
            batch.DrawSubstring(font, new Vector2(camera.Resolution.X * .5f + 14, camera.Resolution.Y * .5f + 14),
                new ColorSRGB(216, 237, 255), "SCAN · NO GRID IN SIGHT".AsSpan(), 19 / font.EmSizePx, ignoreBounds: true);
        }
    }

    private static void DrawDrillRadii(GPSMarkerRenderSessionComponent renderer, CameraComponent camera,
        RenderContracts render, DrillRadiusOverlay.Radius[] radii)
    {
        var system = render.GetUISystem();
        using var batch = system.CreateImmediateMainViewBatch(50);
        var mining = new ColorSRGB(65, 222, 237);
        var cutting = new ColorSRGB(255, 190, 87);
        foreach (var radius in radii)
        {
            var color = radius.Primary ? mining : cutting;
            for (int plane = 0; plane < 3; plane++)
                for (int step = 0; step < 64; step++)
                {
                    float angle = MathF.Tau * (step + (radius.Primary ? 0f : .5f)) / 64;
                    float x = radius.Metres * MathF.Cos(angle), y = radius.Metres * MathF.Sin(angle);
                    var offset = plane switch { 0 => new Vector3(x, y, 0), 1 => new Vector3(x, 0, y), _ => new Vector3(0, x, y) };
                    var world = radius.Transform.Position + WorldTransform.TransformDirection(offset, radius.Transform);
                    var projected = camera.WorldToProjected(world);
                    if (!(projected.Z > 0)) continue;
                    var point = camera.NormalizedScreenToScreenPoint(camera.ProjectedToScreenPointNormalized(projected));
                    if (point.X >= 2 && point.Y >= 2 && point.X < camera.Resolution.X - 2 && point.Y < camera.Resolution.Y - 2)
                        InstrumentPanel.Rect(batch, point.X - 1, point.Y - 1, 3, 3, color);
                }
        }
        if (_definition.GetValue(renderer) is GPSMarkersSessionComponentDefinition definition)
        {
            var font = system.GetFont(definition.Font.File);
            float miningRadius = radii.Where(radius => radius.Primary).Select(radius => radius.Metres).DefaultIfEmpty().Max();
            float cuttingRadius = radii.Where(radius => !radius.Primary).Select(radius => radius.Metres).DefaultIfEmpty().Max();
            var origin = new Vector2(camera.Resolution.X * .5f + 24, camera.Resolution.Y * .5f + 42);
            if (radii.Length == 0) DrawLabel("DRILL RADIUS · NO SUPPORTED DRILLS", 0, mining);
            if (miningRadius > 0) DrawLabel($"MINING RADIUS · {miningRadius:0.##} m max", 0, mining);
            if (cuttingRadius > 0) DrawLabel($"CUTTING RADIUS · {cuttingRadius:0.##} m max", 23, cutting);

            void DrawLabel(string text, float offset, ColorSRGB color) =>
                batch.DrawSubstring(font, origin + new Vector2(0, offset), color, text.AsSpan(),
                    19 / font.EmSizePx, ignoreBounds: true);
        }
    }

    private static void DrawTarget(GPSMarkerRenderSessionComponent renderer, CameraComponent camera, RenderContracts render,
        Vector3D worldMin, Vector3D worldMax, string label, ColorSRGB color)
    {

        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int mask = 0; mask < 8; mask++)
        {
            var corner = new Vector3D((mask & 1) == 0 ? worldMin.X : worldMax.X,
                (mask & 2) == 0 ? worldMin.Y : worldMax.Y, (mask & 4) == 0 ? worldMin.Z : worldMax.Z);
            var projected = camera.WorldToProjected(corner);
            if (projected.Z <= 0)
                continue;
            var point = camera.NormalizedScreenToScreenPoint(camera.ProjectedToScreenPointNormalized(projected));
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        if (!float.IsFinite(min.X) || !float.IsFinite(max.X) ||
            !float.IsFinite(min.Y) || !float.IsFinite(max.Y) ||
            max.X < 0 || max.Y < 0 || min.X >= camera.Resolution.X || min.Y >= camera.Resolution.Y)
            return;

        min = Vector2.Max(min - new Vector2(7), new Vector2(10));
        max = Vector2.Min(max + new Vector2(7), new Vector2(camera.Resolution.X - 10, camera.Resolution.Y - 10));
        if (max.X - min.X < 8 || max.Y - min.Y < 8)
            return;
        var system = render.GetUISystem();
        using var batch = system.CreateImmediateMainViewBatch(50);
        float length = Math.Clamp(Math.Min(max.X - min.X, max.Y - min.Y) * .25f, 6, 24);
        for (int i = 0; i < 4; i++)
        {
            float x = (i & 1) == 0 ? min.X : max.X;
            float y = (i & 2) == 0 ? min.Y : max.Y;
            InstrumentPanel.Rect(batch, (i & 1) == 0 ? x : x - length, y, length, 2, color);
            InstrumentPanel.Rect(batch, x, (i & 2) == 0 ? y : y - length, 2, length, color);
        }
        if (_definition.GetValue(renderer) is GPSMarkersSessionComponentDefinition definition)
        {
            var font = system.GetFont(definition.Font.File);
            batch.DrawSubstring(font, new Vector2(min.X, Math.Max(10, min.Y - 26)), color, label.AsSpan(),
                19 / font.EmSizePx, ignoreBounds: true);
        }
    }
}
