using Keen.Game2.Simulation.GameSystems.Missions;
using Keen.VRage.Core.Game.Systems;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class VanillaJourney
{
    private sealed record Snapshot(string Key, JourneyView View);
    private static Snapshot? _latest;
    private static Feature _feature = null!;

    internal static void Declare() => _feature = Feature.Define("Tarian Vanilla Journey", _ => { });

    internal static JourneyView? Read(string? key) =>
        key is not null && Volatile.Read(ref _latest) is { } latest && latest.Key == key ? latest.View : null;

    internal static void Tick(Session session, string key)
    {

        _feature.Run(() =>
        {
            var mission = session.SessionComponents.Components.OfType<MissionSessionComponent>().FirstOrDefault();
            if (mission is null || mission.Objectives.Count == 0)
            {
                Volatile.Write(ref _latest, null);
                return;
            }

            var active = mission.Objectives
                .Where(objective => objective.IsVisible != false && objective.State.ToString() == "Active")
                .Select(objective => objective.Id).ToArray();
            bool survival = mission.TryGetObjective("CrashSite") is not null &&
                mission.TryGetObjective("ClearCrashSiteObj") is not null;
            bool Active(string id) => mission.TryGetObjective(id)?.State.ToString() == "Active";
            var (phase, guidance) = survival switch
            {
                true when Active("ClearCrashSiteObj") => ("Crash site",
                    "Follow Keen’s crash-site objective. Once it is complete, inspect the starter ship and log what needs repair."),
                true when Active("CrashSite") => ("Find the crash site",
                    "Follow Keen’s marker. The starter ship will give you a reason to use Tarian’s flight checks once you reach it."),
                true when Active("Civilisation") || Active("CivilisationA") => ("Recovery and onward travel",
                    "Repair and power the starter ship as Keen directs. Use Mission & Port or the cockpit flight readout to check lift and battery before leaving. If Keen has already directed you onward, use its marker for the next leg."),
                true when Active("Start") || Active("CaveIn") || Active("ExitCave") => ("First steps",
                    "Follow Keen’s tutorial prompts. You can set up your character and faction whenever you reach a safe spot."),
                _ => ("Vanilla objectives",
                    "Follow the objective shown in Keen’s HUD. For an established farm, tag a finished ore processor [Smelter] and cargo containers [Ore] and [Ingots].")
            };
            var view = new JourneyView(phase, guidance, active);
            var prior = Volatile.Read(ref _latest);
            if (prior?.Key == key && prior.View.Phase == phase && prior.View.ActiveObjectives.SequenceEqual(active))
                return;

            Volatile.Write(ref _latest, new Snapshot(key, view));
            Log.Write($"Vanilla Journey · {phase} · active objectives: {string.Join(", ", active)}");
        });
    }
}