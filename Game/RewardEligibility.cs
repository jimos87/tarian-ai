using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;

namespace SE2TARIAN.Game;

internal sealed record RewardEligibility(IdentityId Player, HashSet<int> Colony)
{
    public static RewardEligibility Capture(Session server, string key)
    {
        var identity = server.SessionComponents.Components.OfType<IdentitiesSessionComponent>()
            .FirstOrDefault()?.LocalIdentity ?? default;
        return new RewardEligibility(identity, ResearchMonitor.Registered(key).Select(asset => asset.GridKey).ToHashSet());
    }

    public bool Includes(Entity block)
    {
        var grid = block.GetTopLevelParent();
        if (Colony.Count > 0 && Colony.Contains(GridHelper.GetGridId(grid.Data)))
            return true;
        if ((long)Player == 0)
            return false;
        var owner = block.TryGet<OwnershipComponent>()?.Owner ?? grid.TryGet<OwnershipComponent>()?.Owner;
        return owner is { } identity && (long)identity == (long)Player;
    }
}
