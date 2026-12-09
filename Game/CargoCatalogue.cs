using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2TARIAN.Game;

internal static class CargoCatalogue
{
    private sealed record Snapshot(Session Session, ShipCargoPlanning.Cargo[] Items);
    private static Snapshot? _latest;
    private static Feature _feature = null!;
    private static int _refresh;

    internal static void Declare() => _feature = Feature.Define("TARIAN Cargo Catalogue", _ => { });
    internal static void RequestRefresh() => Interlocked.Exchange(ref _refresh, 1);

    internal static ShipCargoPlanning.Cargo[] Read() => Volatile.Read(ref _latest) is { } snapshot &&
        EngineeringTelemetry.IsCurrentServer(snapshot.Session) ? snapshot.Items : [];

    internal static void Tick(Session server)
    {
        bool refresh = Interlocked.Exchange(ref _refresh, 0) != 0;
        if (!refresh && ReferenceEquals(Volatile.Read(ref _latest)?.Session, server))
            return;
        _feature.Run(() =>
        {
            var items = Singleton<DefinitionManager>.Instance.GetDefinitionsOfTypeAndDescendants<ItemDefinition>()
                .Where(item => item.MassPerUnit > 0)
                .Select(item => new ShipCargoPlanning.Cargo(item.Guid, FactoryProduction.ItemLabel(item), (double)item.MassPerUnit,
                    (ulong)item.Type, item.IsStackable, item.IsDivisible, (item.Type & ItemTypes.Ore) != 0))
                .DistinctBy(item => item.Id).OrderBy(item => item.Name).ToArray();
            Volatile.Write(ref _latest, new Snapshot(server, items));
        });
    }
}
