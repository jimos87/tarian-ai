using System.Diagnostics;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.BlockOctrees;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Signals;
using Keen.VRage.Multiplayer.Replications.InProcess;
using SE2Core;

namespace SE2TARIAN.Game;

internal readonly record struct GridMassReading(double? TotalKg, double? CargoKg, bool ScanLimited);

internal static class EngineeringGrid
{
    private const string ClientReplicationType =
        "Keen.VRage.Multiplayer.Replications.InProcess.LegacyClientSessionComponent";
    private const int CargoBlockLimit = 4096;
    private static Type? _replicationType;
    private static PropertyInfo? _replayContextProperty;

    public static void Declare(Feature feature)
    {
        _replicationType = feature.NeedType(ClientReplicationType);
        _replayContextProperty = feature.NeedProperty(_replicationType, "ReplayContext");
    }

    // The stock client registers (authoritative entity, replica) in this context.
    // Use only the replica's own scene thread and hand the opaque result to the server.
    public static Entity? Pair(Session client, Entity clientGrid)
    {
        if (!client.Scene.IsCurrentThreadDCS() || _replicationType is null || _replayContextProperty is null)
            return null;

        foreach (var component in client.SessionComponents.Components)
        {
            if (!_replicationType.IsInstanceOfType(component))
                continue;

            var context = _replayContextProperty.GetValue(component) as ReplayContext;
            if (context is null || !context.HasPairingLocal(clientGrid))
                return null;

#pragma warning disable CS0618 // The stock in-process client also uses this reverse lookup.
            return context.TranslateLocalToRemote(clientGrid) as Entity;
#pragma warning restore CS0618
        }

        return null;
    }

    public static Entity? Validate(Session server, Entity? pairedGrid)
    {
        if (!server.Scene.IsCurrentThreadDCS() || pairedGrid is null ||
            !ReferenceEquals(pairedGrid.Scene, server.Scene) || !EntityInternalSignalsApi.Constructed(pairedGrid))
        {
            return null;
        }

        return pairedGrid.TryGet<CubeGridComponent>() is null ? null : pairedGrid;
    }

    public static GridMassReading ReadMass(Entity serverGrid)
    {
        var massComputer = serverGrid.Components.OfType<GridMassComputerComponent>().FirstOrDefault();
        double? total = PositiveMass(massComputer?.ComputedMass);
        var storage = serverGrid.Components.OfType<BlockOctreeComponent>().FirstOrDefault();
        if (storage is null)
            return new GridMassReading(total, null, false);

        var blocks = storage.GetAllCubeBlocks();
        if (blocks.Length > CargoBlockLimit)
            return new GridMassReading(total, null, true);

        long started = Stopwatch.GetTimestamp();
        double cargo = 0;
        foreach (var block in blocks)
        {
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 2)
                return new GridMassReading(total, null, true);
            if (block is null)
                continue;

            // Block compositions can carry multiple inventory components with distinct tags.
            foreach (var component in block.Entity.Components)
            {
                if (component is InventoryComponent inventory)
                    cargo += inventory.DynamicMass;
            }
        }

        return new GridMassReading(total, double.IsFinite(cargo) && cargo >= 0 ? cargo : null, false);
    }

    private static double? PositiveMass(float? mass) =>
        mass is float amount && float.IsFinite(amount) && amount > 0 ? amount : null;
}
