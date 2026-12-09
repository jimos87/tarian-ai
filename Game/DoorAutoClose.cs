using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Doors;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class DoorAutoClose
{
    internal const string Tag = "[Auto Close]";
    private const int DelaySeconds = 5;
    private static readonly Dictionary<Entity, double> OpenSince = [];
    private static Session? _session;
    private static Feature _feature = null!;

    internal static void Declare() => _feature = Feature.Define("TARIAN Door Auto-close", _ => { });

    internal static void Tick(Session server, string key, double now) => _feature.Run(() =>
    {
        if (!ReferenceEquals(server, _session))
        {
            OpenSince.Clear();
            _session = server;
        }

        var open = new HashSet<Entity>();
        RewardEligibility? eligibility = null;
        foreach (var entity in server.GetEntitiesOfType<DoorServerComponent>())
        {
            if (entity.TryGet<DoorServerComponent>() is not { } door || !door.DoorOpeningData.IsOpen ||
                entity.TryGet<CubeBlockComponent>() is not FunctionalBlockComponent block)
                continue;

            var display = block.DisplayName;
            string name = display.EvaluateText() ?? display.RawText ?? "";
            if (!name.Contains(Tag, StringComparison.OrdinalIgnoreCase) ||
                !(eligibility ??= RewardEligibility.Capture(server, key)).Includes(entity))
                continue;

            open.Add(entity);
            if (OpenSince.TryAdd(entity, now) || now - OpenSince[entity] < DelaySeconds)
                continue;

            // Use the normal server command so vanilla obstruction detection remains active.
            door.ToggleOpenState(false);
            OpenSince[entity] = now;
        }

        foreach (var door in OpenSince.Keys.Where(door => !open.Contains(door)).ToArray())
            OpenSince.Remove(door);
    });
}
