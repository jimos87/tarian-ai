using System.Collections.Concurrent;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class BerthSignals
{
    private sealed record Signal(string Title, string Detail, string Lamp);
    private sealed record Original(ColorLinear Color, float Brightness);
    private static readonly ConcurrentDictionary<LightComponent, Original> OriginalLights = new();

    internal static string? Tag(string? name, string prefix)
    {
        if (name is null) return null;
        int start = name.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += prefix.Length;
        int end = name.IndexOf(']', start);
        if (end <= start) return null;
        string code = name[start..end].Trim();
        return code.Length is > 0 and <= 24 ? code : null;
    }

    internal static bool IsSignalLight(string? name) =>
        Tag(name, "[Berth Red:") is not null || Tag(name, "[Berth Amber:") is not null || Tag(name, "[Berth Green:") is not null;

    internal sealed class Sample(DepartureView? pilotShip, DepartureView[] dockedShips)
    {
        private readonly HashSet<LightComponent> _seen = new();
        private readonly Dictionary<CubeGridComponent, FunctionalBlockComponent[]> _blocks = new();
        private readonly Dictionary<(CubeGridComponent, string), Signal> _states = new();

        internal InstrumentPanel Page(CubeGridComponent grid, string code)
        {
            var key = (grid, code.ToUpperInvariant());
            if (!_states.TryGetValue(key, out var state))
            {
                state = Read(grid, code);
                _states.Add(key, state);
                ApplyLights(grid, code, state.Lamp);
            }
            return new("BERTH", code, state.Title, [], Berth: new(state.Lamp, state.Detail));
        }

        private FunctionalBlockComponent[] Blocks(CubeGridComponent grid)
        {
            if (!_blocks.TryGetValue(grid, out var blocks))
                _blocks[grid] = blocks = grid.CubeBlockStorage.GetAllCubeBlocks().ToArray().OfType<FunctionalBlockComponent>().ToArray();
            return blocks;
        }

        private Signal Read(CubeGridComponent grid, string code)
        {
            if (grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
                return new("UNAVAILABLE", "Station grid required", "red");

            var connectors = Blocks(grid).Where(block => string.Equals(
                Tag(block.DisplayName.EvaluateText(), "[Berth:") ?? LegacyCode(block.DisplayName.EvaluateText()),
                code, StringComparison.OrdinalIgnoreCase))
                .Where(block => block.EffectiveBuildProgress >= BlueprintProduction.FinishedIntegrity &&
                    (block is not PowerableBlockComponent power || power.Enabled && power.Functional))
                .Select(block => block.Entity.TryGet<ConnectorComponent>()).OfType<ConnectorComponent>().Take(2).ToArray();
            if (connectors.Length != 1) return new("UNAVAILABLE", connectors.Length == 0 ? "Connector not found" : "Duplicate berth code", "red");
            var connector = connectors[0];
            if (!connector.IsConnected) return new("AVAILABLE", "", "green");

            var occupiedGrid = connector.ConnectedEntity?.TryGet<CubeBlockComponent>()?.Grid;
            if (occupiedGrid is null)
                return new("HOLD AT BERTH", "Berth occupied", "red");
            string berthId = $"{grid.Entity.DEntity}/{occupiedGrid.Entity.DEntity}";
            string connectorId = connector.Entity.DEntity.ToString();
            var ship = Matches(pilotShip) ? pilotShip : dockedShips.FirstOrDefault(Matches);
            if (ship?.Turnaround is not { } dock)
                return new("HOLD AT BERTH", "Berth occupied", "red");

            bool Matches(DepartureView? candidate) => candidate?.Turnaround is { } turnaround &&
                turnaround.Id == berthId && turnaround.BerthConnectorId == connectorId;

            var stage = dock.Stage;
            return stage?.Name switch
            {
                "QRA SCRAMBLE" => new("QRA SCRAMBLE", "", "red"),
                "HOLD" or "RECOVERY HOLD" or "EXTENDED DOCKING" => new("HOLD AT BERTH", stage.Hold ?? "", "red"),
                "PREFLIGHT" or "STARTUP CHECK" => new("PREFLIGHT", "", "amber"),
                _ when dock.Phase == "Ended" && dock.ClearedForTakeoff => new("CLEARED FOR TAKEOFF", "", "green"),
                _ when dock.Phase == "Cleared" => new("TURNAROUND CLEARED", "Disconnect manually when ready", "amber"),
                _ when dock.Phase == "Active" => new("SERVICING", "", "amber"),
                _ => new("HOLD AT BERTH", ship.Holds.FirstOrDefault() ?? "", "red")
            };
        }

        private void ApplyLights(CubeGridComponent grid, string code, string active)
        {
            foreach (var block in Blocks(grid))
            {
                if (block.EffectiveBuildProgress < BlueprintProduction.FinishedIntegrity) continue;
                string? name = block.DisplayName.EvaluateText();
                string? lamp = Matches("Red") ? "red" : Matches("Amber") ? "amber" : Matches("Green") ? "green" : null;
                if (lamp is null) continue;
                foreach (var component in block.Entity.Components)
                {
                    if (component is not LightComponent light || !_seen.Add(light)) continue;
                    var original = OriginalLights.GetOrAdd(light, current => new(current.LightColor, current.LightBrightness));
                    var color = LampColor(lamp);
                    float brightness = lamp == active ? Math.Max(1f, original.Brightness) : 0;
                    if (!light.LightColor.Equals(color)) light.LightColor = color;
                    if (light.LightBrightness != brightness) light.LightBrightness = brightness;
                }

                bool Matches(string role) => string.Equals(Tag(name, $"[Berth {role}:"), code, StringComparison.OrdinalIgnoreCase);
            }
        }

        internal void Finish()
        {
            foreach (var light in OriginalLights.Keys.Where(light => !_seen.Contains(light)).ToArray())
            {
                if (!OriginalLights.TryRemove(light, out var original)) continue;
                if (Keen.VRage.DCS.Signals.EntityInternalSignalsApi.Constructed(light.Entity))
                {
                    light.LightColor = original.Color;
                    light.LightBrightness = original.Brightness;
                }

            }
        }

        private static string? LegacyCode(string? name)
        {
            int start = name?.IndexOf("[Berth]", StringComparison.OrdinalIgnoreCase) ?? -1;
            return start < 0 ? null : name![(start + 7)..].Trim();
        }
    }

    internal static bool TryReadOriginal(LightComponent light, out ColorLinear color, out float brightness)
    {
        if (OriginalLights.TryGetValue(light, out var original))
        {
            color = original.Color;
            brightness = original.Brightness;
            return true;
        }
        color = default;
        brightness = 0;
        return false;
    }

    private static ColorLinear LampColor(string lamp) => lamp switch
    {
        "green" => new(.09f, .86f, .19f),
        "amber" => new(.95f, .49f, .027f),
        _ => new(.9f, .035f, .035f)
    };
}

