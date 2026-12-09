using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2TARIAN.Game;

internal static class MemoryIdentity
{
    // Called from the engine pump. Use only the authoritative local save container.
    public static string? Read(Session? server)
    {
        if (server is null || Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is not GameCoreScene core)
            return null;

        var primary = core.GameServer?.TryGet<WorldSessionComponent>();
        if (ReferenceEquals(primary?.OwnedSession, server))
            return primary?.SaveContainerId?.ToString();

        foreach (var entity in core.Entities)
        {
            var world = entity.TryGet<WorldSessionComponent>();
            if (ReferenceEquals(world?.OwnedSession, server))
                return world?.SaveContainerId?.ToString();
        }
        return null;
    }

    private static readonly string SavesDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "AppData", "SaveGames");

    // Both the stock autosave loader and the main save loader return the parent container ID.
    public static string? Compose(string? container) => MemoryJournal.SlotIdentity(SavesDirectory, container);
}
