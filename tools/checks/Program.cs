using System.Reflection;
using System.Runtime.Loader;
using SE2TARIAN;
using SE2TARIAN.Game;

if (args is ["--compat", var plugin, var game])
{
    var pluginPath = Path.GetFullPath(plugin);
    var gamePath = Path.GetFullPath(game);
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        foreach (string directory in new[] { gamePath, Path.GetDirectoryName(pluginPath)! })
        {
            string dll = Path.Combine(directory, $"{name.Name}.dll");
            if (File.Exists(dll))
                return context.LoadFromAssemblyPath(dll);
        }
        return null;
    };
    AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gamePath, "VRage.Core.dll"));
    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(pluginPath);
    var compat = assembly.GetType("SE2Core.Compat", throwOnError: true)!;
    string report = (string)compat.GetMethod("RunOffline")!.Invoke(null, null)!;
    Console.Write(report);
    return report.Split('\n').Any(line => line.StartsWith("OFF|") || line.StartsWith("NOFEATURES|")) ? 1 : 0;
}

Expect(TrafficPrediction.Conflict(new(0, 5, -200), new(0, 0, 40), new(0, 0, -1), new(0, 1, 0), 30)
    is { Seconds: 5, Height: 5 }, "TCAS detects closing traffic ahead");
Expect(TrafficPrediction.Conflict(new(0, 0, 200), new(0, 0, -40), new(0, 0, -1), new(0, 1, 0), 30) is null &&
    TrafficPrediction.Conflict(new(0, 50, -200), new(0, 0, 40), new(0, 0, -1), new(0, 1, 0), 30) is null,
    "TCAS ignores traffic behind and safe passes");
Expect(TrafficPrediction.Conflict(new(0, 0, -500), new(0, 0, 60), new(0, 0, -1), new(0, 1, 0), 30) is not null &&
    TrafficPrediction.Conflict(new(0, 0, -501), new(0, 0, 60), new(0, 0, -1), new(0, 1, 0), 30) is null,
    "TCAS includes the 500 m boundary and ignores contacts beyond it");
Expect(EngineeringAssessment.TerrainClosureSeconds(12, 6, 9) == 2 &&
    double.IsPositiveInfinity(EngineeringAssessment.TerrainClosureSeconds(12, -2, 9)) &&
    double.IsPositiveInfinity(EngineeringAssessment.TerrainClosureSeconds(12, 6, -9)),
    "GPWS pitch ray distinguishes closing terrain from receding terrain and reverse flight");
var attitude = EngineeringAssessment.Attitude(.5, -.5, Math.Sqrt(.5), 0, 1, 20, -2, 20, -1, true);
Expect(Math.Abs(attitude.Pitch - 30) < .000001 && attitude.Yaw == 90 && attitude.Roll > 0 && attitude.AngleOfAttack > 0 &&
    EngineeringAssessment.Attitude(1, 0, 0, 0, 0, 0, 0, 0, 0, true) is { Yaw: null, Roll: null, AngleOfAttack: null },
    "Flight display angle conventions and unavailable angles");
Expect(EngineeringAssessment.SpeedLimitCorrection(5, 8, 7, .5) == 1 &&
    EngineeringAssessment.SpeedLimitCorrection(10, 11, 7, .5) == 1.5 &&
    EngineeringAssessment.SpeedLimitCorrection(10, 9, 7, .5) == 0,
    "Flight limiter trims new acceleration, brakes existing overspeed gradually, and preserves stronger native braking");
var speedSettings = new FlightSpeedSettings();
Expect(speedSettings.For(FlightPhase.Takeoff) == 150 && speedSettings.For(FlightPhase.Approach) == 20 &&
    speedSettings.For(FlightPhase.Cruise) == 750 && speedSettings.For(FlightPhase.Battle) == 1000, "Flight phase default caps");
var speedsPath = Path.Combine(Path.GetTempPath(), $"tarian-flight-speeds-test-{Guid.NewGuid():N}.json");
try
{
    (speedSettings with { Takeoff = 125, Battle = 875 }).Save(speedsPath);
    Expect(FlightSpeedSettings.Load(speedsPath) is { Takeoff: 125, Battle: 875, Approach: 20 },
        "Pilot flight caps survive save and reload");
}
finally { File.Delete(speedsPath); }
Expect(Math.Abs(OperationsMath.RecipeInput(35, 3) - 31.85) < 0.000001, "Production Efficiency III");
Expect(Math.Abs(OperationsMath.RecipeInput(100, 8) - 85) < 0.000001, "Production level capped");
Expect(OperationsMath.GasGeneratorThroughput(100, 0) == 100 &&
    OperationsMath.GasGeneratorThroughput(100, 1) == 105 &&
    OperationsMath.GasGeneratorThroughput(100, 5) == 125, "Gas generator throughput by level");
var oldIndustry = System.Text.Json.JsonSerializer.Deserialize<IndustryState>("""{"Revision":1,"Factories":[]}""");
Expect(oldIndustry is { Revision: 1, Shipyards: null }, "Older worlds load without shipyards");
var shipyards = new ShipyardRecord[] { new(1, 100, "North"), new(2, 200, "South") };
var yardSave = System.Text.Json.JsonSerializer.Serialize(new IndustryState(2, [], [.. shipyards]));
Expect(System.Text.Json.JsonSerializer.Deserialize<IndustryState>(yardSave)?.Shipyards?.SequenceEqual(shipyards) == true,
    "Both assigned shipyards survive save and reload");
var registered = new ShipRegistration(17, 341, 100, "Barn Hauler 017", "Barn Hauler", 42, 9);
var registrySave = System.Text.Json.JsonSerializer.Serialize(new IndustryState(3, [], [.. shipyards], [registered]));
var reloadedRegistry = System.Text.Json.JsonSerializer.Deserialize<IndustryState>(registrySave)?.Ships?.Single();
Expect(reloadedRegistry == registered && reloadedRegistry.RegistryId == "TAR-0017" && oldIndustry?.Ships is null,
    "Ship registry keeps grid, owner, class and serial across reload and reads older saves");
var yardMaterials = YardMaterialValue.From([(new Guid("292eba9e-e5f8-4951-8038-e476a677b584"), 10), (Guid.Empty, 1)]);
var yardPrice = ShipyardPricing.Estimate(1000, 5, yardMaterials);
Expect(yardMaterials == new YardMaterialValue(10_850m, 5425m, true) &&
    yardPrice == new ShipyardPricing(1085, 39) &&
    ShipyardPricing.Estimate(2000, 10, default) == new ShipyardPricing(75, 48) &&
    yardPrice.ForPayment(YardPayment.Economy) == new ShipyardPricing(597, 78) &&
    yardPrice.ForPayment(YardPayment.Loan) == new ShipyardPricing(0, 39) && yardPrice.LoanTotal == 3798,
    "Yard service fees derive from priced components and payment plans preserve the quoted scope");
var stock = new StockBalance(100, 26, 7);
Expect(stock.Missing(133) == 7 && stock.NotYetQueued(133) == 0, "Storage, output, and scheduled stock");
var staged = new StockBalance(126, 0, 7);
Expect(staged == new StockBalance(126, 0, 7) && staged.Missing(133) == stock.Missing(133), "Staging preserves total stock");
Expect(OperationsMath.LiftStatus(.999) == "TOO HEAVY", "Below hover threshold");
Expect(Math.Abs(EngineeringAssessment.ExcessLiftImpulse(400, 1000, 9.8, -9.8, 1d / 60) - 155) < 1e-8 &&
    Math.Abs(EngineeringAssessment.ExcessLiftImpulse(200, 1000, 9.8, 0, 1d / 60) -
        (200 - 4900d / 60)) < 1e-8 &&
    EngineeringAssessment.ExcessLiftImpulse(200, 1000, 0, 0, 1d / 60) == 0,
    "Lift cap accounts for native gravity compensation and stays off in zero gravity");
Expect(FlightReadiness.GetHolds(false, false, false, true, 1.5, 1.5, .2, true, .15, 0, true).Length == 0,
    "Flight readiness at the reserve thresholds");
var departureHolds = FlightReadiness.GetHolds(false, true, true, true, 1.1, 1.5, .1, true, .07, 2, true);
Expect(departureHolds.Length == 5 && departureHolds[0] == "Unlock the connector",
    "Flight readiness exposes dock, lift, reserve and unfinished-block holds");
Expect(FlightReadiness.GetHolds(false, false, false, false, null, 1.5, null, false, null, 0, true).Length == 0,
    "Space departure does not require a planetary lift ratio");
Expect(Math.Abs(EngineeringAssessment.CargoBeforeLiftTarget(15000, 2)!.Value - 5000) < 1e-6 &&
    EngineeringAssessment.CargoBeforeLiftTarget(15000, 1.4) == 0 &&
    EngineeringAssessment.CargoBeforeLiftTarget(15000, null) is null,
    "Mining payload room uses the 1.50 TWR target");
Expect(EngineeringAssessment.VerticalStoppingDistance(10, 2) == 25 &&
    EngineeringAssessment.VerticalStoppingDistance(10, 0) is null &&
    EngineeringAssessment.VerticalStoppingDistance(-2, 0) == 0,
    "Landing braking distance uses net upward acceleration");
var ore = new ShipCargoPlanning.Cargo(Guid.NewGuid(), "Ore", 1, 1, true, true);
var part = new ShipCargoPlanning.Cargo(Guid.NewGuid(), "Part", 5, 2, true, false);
var tool = new ShipCargoPlanning.Cargo(Guid.NewGuid(), "Tool", 2, 4, false, false);
Expect(ShipCargoPlanning.TryMeasure(part, 500, out double plateKg) && plateKg == 2500 &&
    !ShipCargoPlanning.TryMeasure(part, 0.5, out _) &&
    ShipCargoPlanning.TryMeasure(ore, 0.5, out double oreKg) && oreKg == 0.5,
    "Cargo quantities use definition mass and respect indivisible items");
var largeHold = new ShipCargoPlanning.Hold(40_000, null, 7, []);
var smallHold = new ShipCargoPlanning.Hold(20_000, null, 7, []);
ShipCargoPlanning.Load[] freight = [new(ore, 55_000), new(part, 25_000)];
Expect(ShipCargoPlanning.Additional(largeHold, [smallHold], freight) == 2 &&
    ShipCargoPlanning.Additional(smallHold, [smallHold], freight) == 3, "Mixed freight credits existing cargo capacity");
var slotsLimited = new ShipCargoPlanning.Container(Guid.NewGuid(), "Limited", 100, new(1_000, 10, 7, []));
var limiting = ShipCargoPlanning.WorstCase(slotsLimited, [], [ore, tool], 80);
Expect(limiting.Count == 4 && limiting.Basis == "Tool" && limiting.AddedKg == 400,
    "Worst cargo by stack limit and refit mass");
Expect(ShipCargoPlanning.Additional(largeHold with { Whitelist = [ore.Id] }, [], freight) is null,
    "Mixed freight respects cargo filters");
Expect(OperationsMath.LiftStatus(1) == "LOW LIFT RESERVE", "Hover threshold");
Expect(OperationsMath.LiftStatus(1.25) == "LIFT OK", "Reserve threshold");
Expect(OperationsMath.LiftStatus(null) == "LIFT READING UNAVAILABLE", "Missing telemetry");
var beforeBackground = SkillTree.Enqueue(TrainingState.Empty(), "solar");
var afterBackground = SkillTree.ApplyBackground(beforeBackground, "Outpost Technician");
Expect(afterBackground.Levels["solar"] == 1 && afterBackground.Levels["battery"] == 1 &&
    afterBackground.Queue.Count == 0 && beforeBackground.Queue.Count == 1 &&
    ReferenceEquals(afterBackground, SkillTree.ApplyBackground(afterBackground, "Yard Apprentice")),
    "Starter ranks reconcile training queue and apply once");
var rankNine = TrainingState.Empty();
rankNine.Levels["solar"] = 9;
rankNine = SkillTree.Enqueue(rankNine, "solar");
var rankTen = SkillTree.Advance(rankNine, SkillTree.Seconds(SkillTree.Find("solar")!, 10));
Expect(SkillTree.Catalog.All(skill => SkillTree.Seconds(skill, 1) == 600 &&
    SkillTree.Seconds(skill, 2) == 1200 && SkillTree.Seconds(skill, 3) == 2400),
    "Every skill shares the 10, 20 and 40 minute training times for its first three ranks");
var existingBulkTraining = TrainingState.Empty() with
{
    Levels = new() { ["production"] = 3 },
    Progress = new() { ["bulk:1"] = 900 },
    Queue = [new("bulk", 1)]
};
Expect(SkillTree.Level(SkillTree.Advance(existingBulkTraining, 1), "bulk") == 1 &&
    SkillTree.Level(SkillTree.Advance(existingBulkTraining with { Levels = new() }, 1), "bulk") == 0,
    "Saved training time counts toward the new duration while prerequisites still apply");
Expect(rankTen.Levels["solar"] == 10 && SkillTree.Enqueue(rankTen, "solar").Queue.Count == 0 &&
    SkillTree.RenewableOutputPercent(10) > SkillTree.RenewableOutputPercent(5),
    "Rank ten trains, rewards output, and caps the queue");
var support = TrainingState.Empty();
support.Levels["grid-power"] = 4;
Expect(SkillTree.TrainingBonus(support, SkillTree.Find("solar")!) == 4 &&
    SkillTree.TrainingBonus(support, SkillTree.Find("grid-power")!) == 0,
    "Support ranks boost related training without boosting themselves");
var colony = ColonyEconomy.Measure(2, 1, 1, 1, 1, 1, 1, 1);
Expect(colony == new ColonyCapacity(10, 10, 10, 15, 5, 5), "Starter facilities match the colony capacity design");
var upgradedColony = ColonyEconomy.Measure(2, 1, 1, 1, 10, 10, 10, 10);
Expect(upgradedColony.Residents == 16 && upgradedColony.Customers == 16 && upgradedColony.Modules == 5,
    "Colony training raises service capacity without additional modules");
var ledger = ColonyEconomy.ClosePeriod(new ColonyLedger(Seconds: 600), 8000, 55);
var incomeLedger = ColonyEconomy.AccrueEngineeringIncome(new ColonyLedger(Treasury: 133, Market: 206), 1.25);
incomeLedger = ColonyEconomy.AccrueEngineeringIncome(incomeLedger, 1.25);
var cappedIncome = ColonyEconomy.AccrueEngineeringIncome(incomeLedger with { Treasury = ColonyEconomy.TreasuryCap }, 4);
var savedIncome = LivingColonyEconomy.PostPeriod(incomeLedger, ColonyEconomy.ClosePeriod(incomeLedger, 0, 0),
    new LivingColony(0, 70, Periods: 1));
Expect(incomeLedger is { Treasury: 134, Market: 206, EngineeringIncomeThisPeriod: 1 } &&
    cappedIncome is { Treasury: ColonyEconomy.TreasuryCap, EngineeringIncomeThisPeriod: 1 } &&
    savedIncome is { Treasury: 134, EngineeringIncomeThisPeriod: 0 } &&
    savedIncome.Journal?.First().Postings.Sum(posting => posting.Credits) == 0 &&
    ColonyEconomy.AccrueEngineeringIncome(incomeLedger, 12) == incomeLedger,
    "Engineering income accrues across ticks, honors the cap, closes cleanly and skips paused gaps");
Expect(ledger.Treasury == 240 && ledger.Market == 505 && ledger.Wages == 55 && ledger.Seconds == 0,
    "Wages share the capped converted credits with the market and treasury");
Console.WriteLine("PASS: colony capacities, capped revenue, and job wages.");
Console.WriteLine("PASS: character backgrounds, rank ten, and research support.");
Console.WriteLine("PASS: production discounts, stock planning, lift thresholds, gas output, and shipyard saves.");

var qra = new QraAudioSequence();
Expect(qra.Begin() && !qra.Begin() && !qra.Advance(100, inCockpit: true), "QRA starts one scramble and waits for clip completion");
Expect(qra.Complete(31.25) && qra.SecondaryDue == 41.25 && !qra.Complete(32), "QRA delay starts on actual completion");
Expect(!qra.Advance(41.249, inCockpit: true) && qra.Advance(41.25, inCockpit: true) && !qra.Advance(42, inCockpit: true), "QRA secondary queues after exactly ten seconds");
Expect(qra.Begin() && !qra.Begin() && qra.Complete(49) && !qra.Advance(200, inCockpit: true), "QRA secondary plays once");
var onFoot = new QraAudioSequence();
Expect(onFoot.Begin() && onFoot.Complete(5) && !onFoot.Advance(14.99, inCockpit: false) &&
    onFoot.Advance(15, inCockpit: false) && onFoot.Phase == QraAudioPhase.SecondarySkipped &&
    !onFoot.Advance(16, inCockpit: true) && !onFoot.Begin(), "QRA skips the secondary when on foot at the deadline");
var leftCockpit = new QraAudioSequence();
Expect(leftCockpit.Begin() && leftCockpit.Complete(5) && leftCockpit.Advance(15, inCockpit: true) &&
    leftCockpit.Begin() && leftCockpit.Advance(16, inCockpit: false) &&
    leftCockpit.Phase == QraAudioPhase.SecondarySkipped, "QRA stops the secondary when the pilot exits");
var standDownDuringScramble = new QraAudioSequence();
Expect(standDownDuringScramble.Begin(), "Stand-down fixture starts its scramble");
standDownDuringScramble.Cancel();
Expect(!standDownDuringScramble.Complete(14) && !standDownDuringScramble.Advance(100, inCockpit: true), "QRA stand-down ignores late completion");
var standDownDuringCountdown = new QraAudioSequence();
Expect(standDownDuringCountdown.Begin() && standDownDuringCountdown.Complete(23), "Fresh QRA activation restarts audio");
standDownDuringCountdown.Cancel();
Expect(!standDownDuringCountdown.Advance(33, inCockpit: true) && !standDownDuringCountdown.Begin(), "QRA stand-down cancels the countdown");
var unavailableAudio = new QraAudioSequence();
unavailableAudio.Fail();
Expect(!unavailableAudio.Begin() && !unavailableAudio.Advance(100, inCockpit: true), "QRA failure cannot queue follow-up audio");
Console.WriteLine("PASS: QRA playback completion, ten-second countdown, cancellation, failure and repeat activation.");
Expect(Tarian.Companion.IffCatalog.Build(1, 2, 1) == "01201", "IFF preserves leading zeroes");
Expect(Tarian.Companion.IffCatalog.TryDecode("21301", out var vesselType, out var vesselSize, out var factionCode) &&
    (vesselType, vesselSize, factionCode) == (21, 3, 1), "IFF reverses the vessel classification");
Expect(!Tarian.Companion.IffCatalog.TryDecode("１２３４５", out _, out _, out _) &&
    !Tarian.Companion.IffCatalog.TryDecode("2130", out _, out _, out _) &&
    Tarian.Companion.IffCatalog.Build(21, 8, 1) is null && Tarian.Companion.IffCatalog.Build(21, 3, 80) is null,
    "IFF rejects invalid codes and reserved classifications");
Expect(Tarian.Companion.IffCatalog.Build(70, 0, 0) is null &&
    Tarian.Companion.IffCatalog.Decode("70000") == "Emergency assistance requested", "IFF reserves emergency codes");
Expect(Tarian.Companion.IffCatalog.ShipSquawk("Hauler [IFF 01201]") == "01201" &&
    Tarian.Companion.IffCatalog.ShipSquawk("[01201] Wayfarer") == "01201" &&
    Tarian.Companion.IffCatalog.ShipSquawk("Hauler 21301") == "21301" &&
    Tarian.Companion.IffCatalog.ShipSquawk("Hauler [IFF BAD]") == "BAD", "IFF captures explicit tags, bare suffixes and invalid declarations");
Expect(Tarian.Companion.IffCatalog.Digits("21301") == "two one three zero one", "ATC speaks squawks digit by digit");
var registeredVessel = new Tarian.Companion.IffVessel(Guid.NewGuid(), "Miner", 21, 3, 1, 42,
    "046", "Prospector", false, null, "77000", DateTimeOffset.UtcNow, "");
var vesselCopy = System.Text.Json.JsonSerializer.Deserialize<Tarian.Companion.IffVessel>(
    System.Text.Json.JsonSerializer.Serialize(registeredVessel))!;
Expect(vesselCopy.AssignedSquawk == "21301" && vesselCopy.TransmittedSquawk == "77000" &&
    (vesselCopy with { Emergency = null }).TransmittedSquawk == "21301", "Emergency override persists without changing registration");
Expect((vesselCopy with { Id = Guid.NewGuid(), GridId = 43 }).AssignedSquawk == vesselCopy.AssignedSquawk,
    "Different vessels can share a classification squawk");
Expect(Tarian.Companion.IffCatalog.Classify(false, false, null) == "Unknown" &&
    Tarian.Companion.IffCatalog.Classify(false, false, "allied") == "Allied" &&
    Tarian.Companion.IffCatalog.Classify(false, false, "neutral") == "Neutral" &&
    Tarian.Companion.IffCatalog.Classify(false, false, null, hasOwner: false) == "Neutral" &&
    Tarian.Companion.IffCatalog.Classify(false, true, null) == "Hostile",
    "IFF uses native relations and registry diplomacy while leaving unidentified contacts unknown");
Expect(Tarian.Companion.IffCatalog.TrackState(TimeSpan.FromSeconds(5.9)) == "Active" &&
    Tarian.Companion.IffCatalog.TrackState(TimeSpan.FromSeconds(6)) == "Stale" &&
    Tarian.Companion.IffCatalog.TrackState(TimeSpan.FromSeconds(30)) == "Lost", "IFF ages contacts without inventing a new position");
Console.WriteLine("PASS: IFF encoding, ship-name declarations, reserved codes, spoken digits and registration round-trip.");
Expect(Tarian.Companion.IffLookup.Search("Miner Small Halwyn", []).Single().Code == "21101" &&
    Tarian.Companion.IffLookup.GridName("Wayfarer [OPS] [21199]", "21101") == "Wayfarer [OPS] [21101]",
    "Plain-language squawk assigns the bracketed code and replaces a previous code");
Expect(Tarian.Companion.IffLookup.Search("miner small same faction", []).Single().Code == "21101" &&
    Tarian.Companion.IffLookup.Search("miner unknown small", []).Single().Code == "21199" &&
    Tarian.Companion.IffLookup.Search("miner small own faction", [], 12).Single().Code == "21112",
    "Natural-language lookup combines vessel, size and faction in any order");
var cloud = new Tarian.Companion.IffFaction(17, "Cloud League", "CL", null, "Allied", true, "");
Expect(Tarian.Companion.IffLookup.Search("Cloud League heavy scientific research vessel", [cloud]).Single().Code == "06317" &&
    Tarian.Companion.IffLookup.Search("general purpose drone unknown size unregistered", []).Single().Code == "70900" &&
    Tarian.Companion.IffLookup.Search("general-purpose drone unclassified size unregistered faction", []).Length == 0,
    "Lookup honors multiword classifications and does not generate reserved emergency squawks");
Expect(Tarian.Companion.IffLookup.Search("Shuttle Small Hawlyn", []).Single().Code == "03101" &&
    Tarian.Companion.IffLookup.ConvertGridDescription("Grasshopper [Civilian] [Shuttle Small Hawlyn]", [], 1)
        == ("Grasshopper [Civilian] [03101]", "03101"),
    "Shuttle Small Hawlyn works in the preview and ship-name declaration");
Expect(Tarian.Companion.IffLookup.Search("Shu Sma Haw", []).Single().Code == "03101" &&
    Tarian.Companion.IffLookup.Search("Min Lig Hal", []).Single().Code == "21101" &&
    Tarian.Companion.IffLookup.Search("Shu Sma Hal", [new(17, "Halcyon", "HC", null, "Allied", true, "")]).Length == 2 &&
    Tarian.Companion.IffLookup.Search("Sh Sm Ha", []).Length == 0,
    "Unique prefixes resolve, ambiguous prefixes remain selectable, and short initials do not guess");
Expect(Tarian.Companion.IffLookup.ConvertGridDescription("Grasshopper [Civilian] [Civilian Light Halwyn]", [], 1)
        == ("Grasshopper [Civilian] [04101]", "04101") &&
    Tarian.Companion.IffLookup.ConvertGridDescription("Miner [Mining] [Miner Light Halwyn] [Ops]", [], 1)
        == ("Miner [Mining] [21101] [Ops]", "21101") &&
    Tarian.Companion.IffLookup.ConvertGridDescription("Miner [77000] [Miner Light Halwyn]", [], 1) is null &&
    Tarian.Companion.IffLookup.ConvertGridDescription("Ship [Civilian Light Halwyn] [Miner Light Halwyn]", [], 1) is null,
    "Named squawk declarations preserve other tags and respect existing and ambiguous declarations");
Expect(Tarian.Companion.IffLookup.Reference("[03101]", []).Single().Meaning.Contains("Civilian shuttle") &&
    Tarian.Companion.IffLookup.Reference("77000", []).Single().Meaning == "General emergency" &&
    Tarian.Companion.IffLookup.Reference("Shu Sma Haw", []).Single().Code == "03101",
    "Squawk reference looks up wrapped codes, emergency codes and partial descriptions");
Console.WriteLine("PASS: Natural-language squawk lookup and bracketed grid declarations.");
Expect(Tarian.Companion.IffCatalog.CivilianAtcWindow(0, 9000) == (0, 0) &&
    Tarian.Companion.IffCatalog.CivilianAtcWindow(3, 9000) == (0, 3) &&
    Tarian.Companion.IffCatalog.CivilianAtcWindow(7, 9000) == (3, 4) &&
    Tarian.Companion.IffCatalog.CivilianAtcWindow(7, 12000) == (0, 4),
    "Civilian ATC scrolls to the last contact and wraps without dropping short lists");
var iffDefaults = new Tarian.Companion.IffSettings();
Expect(!iffDefaults.ShowStaticGrids &&
    System.Text.Json.JsonSerializer.Deserialize<Tarian.Companion.IffSettings>("{\"Range\":1000}")?.ShowStaticGrids == false,
    "Current and legacy IFF preferences hide static grids by default");
Console.WriteLine("PASS: Civilian ATC scrolling and static-grid visibility defaults.");
var defconTrack = new Tarian.Companion.IffContact("Grid 42", "Inbound", 42, "Active", "Hostile", "Verified", null,
    false, true, false, null, new(-20, 0, 0), new(1000, 0, 0), new(-25, 0, 0), null, 1000,
    null, "Dynamic", DateTimeOffset.UtcNow, null, null, ManualHostile: true);
Expect(Tarian.Companion.DefconAssessment.Assess(defconTrack).Level == 3 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack).ClosingSpeed == 25 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Distance = 1001 }).Level == 4 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Distance = 500 }).Level == 2 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Distance = 250 }).Level == 1 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Distance = 52, Velocity = null, RelativeVelocity = null }).Level == 1,
    "DEFCON uses the real closing rate and each inclusive range boundary");
Expect(Tarian.Companion.DefconAssessment.Assess(defconTrack with { Velocity = new(0, 0, 0) }).Level == 4 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { RelativeVelocity = new(20, 0, 0) }).Level == 4 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Distance = 2000 }).Level == 4 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Distance = 2001 }).Level == 5 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { Simulated = true }).Level == 5 &&
    Tarian.Companion.DefconAssessment.Assess(defconTrack with { State = "Stale" }).Level == 5 &&
    new Tarian.Companion.IffSettings().DefconScrambleEnabled &&
    !new Tarian.Companion.IffSettings(DefconAutoQra: false).DefconScrambleEnabled,
    "Stationary, receding, stale and simulated tracks cannot trigger automatic QRA");
Console.WriteLine("PASS: DEFCON range and closing bands, movement requirements and automatic QRA preferences.");
var settlementCapacity = new ColonyCapacity(0, 8, 10, 8, 4, 4);
var civic = new ColonyFacility("10/Housing", "Quarters", "Housing", 10, 1, 0, 0, 0, true, 100, 8, 2);
var livingServices = LivingColonyEconomy.Services(settlementCapacity, [civic]);
var immigration = LivingColonyEconomy.Advance(new LivingColony(0, 70), settlementCapacity, livingServices, 5);
var disrupted = LivingColonyEconomy.Advance(new LivingColony(4, 70), settlementCapacity with { Food = 0 },
    livingServices with { Water = 0, Condition = 20 }, 1);
Expect(immigration.Population == 1 && disrupted.Population == 3 && disrupted.Happiness < 70,
    "Living colony immigration and shortage response");
var growingTrade = LivingColonyEconomy.Advance(new LivingColony(1, 70), settlementCapacity, livingServices, 5,
    residentPurchases: 2, marketSales: 10_000m);
var fullHousing = LivingColonyEconomy.Advance(new LivingColony(7, 70), settlementCapacity,
    livingServices with { Employment = 20 }, 5, residentPurchases: 6, marketSales: 20_000m);
Expect(growingTrade is { Population: 3, Commerce: 4 } && fullHousing.Population == 8,
    "Real sales accelerate immigration only within habitable capacity");
var delayedFood = OperationalIncidents.RollColony(0, 20, food: true, power: false, market: false);
var rationing = LivingColonyEconomy.Advance(new LivingColony(2, 70, 19, Incident: delayedFood, NextIncidentPeriod: 25),
    settlementCapacity, livingServices, 5, residentPurchases: 5, marketSales: 20_000m);
Expect(delayedFood is { Kind: ColonyIncidentKind.FoodDeliveryDelayed, ThroughPeriod: 21 } &&
    rationing is { Population: 2, NextIncidentPeriod: 25 } &&
    OperationalIncidents.RollColony(12, 20, food: true, power: true, market: true) is null &&
    OperationalIncidents.RollColony(3, 20, food: false, power: false, market: true)?.Kind == ColonyIncidentKind.MarketSurge &&
    OperationalIncidents.RollTurnaround(5, hasCargo: true)?.Seconds == 35 &&
    OperationalIncidents.RollTurnaround(5, hasCargo: false)?.Seconds == 25 &&
    OperationalIncidents.RollTurnaround(10, hasCargo: true) is null,
    "Operational incidents honor eligibility, timing and food recovery rules");
var firstBlackout = LivingColonyEconomy.Advance(new LivingColony(3, 70), settlementCapacity, livingServices, 5,
    residentPurchases: 6, marketSales: 20_000m, blackout: true);
var extendedBlackout = LivingColonyEconomy.Advance(firstBlackout, settlementCapacity, livingServices, 5, blackout: true);
Expect(OperationalIncidents.IsBlackout(1, 5, 0, 0) &&
    !OperationalIncidents.IsBlackout(2, 5, 0, 600) &&
    !OperationalIncidents.IsBlackout(1, 5, .1, 600) &&
    OperationalIncidents.IsBlackout(1, 5, .1, 1200) &&
    firstBlackout is { Population: 3, Commerce: 0, BlackoutPeriods: 1 } &&
    extendedBlackout is { Population: 2, BlackoutPeriods: 2 } &&
    LivingColonyEconomy.Advance(extendedBlackout, settlementCapacity, livingServices, 5).BlackoutPeriods == 0,
    "Generation and batteries prevent blackouts, prolonged outages slow growth, and normal service recovers");
var marketSite = civic with { Id = "10/Market", Name = "Market", Kind = "Market" };
var existingConnector = civic with { Id = "10/MarketBerth/existing", Kind = "Market Berth" };
var smelterSite = civic with { Id = "14/Refinery", Kind = "Refinery" };
var assemblerSite = civic with { Id = "14/Factory", Kind = "Factory" };
var foodSite = civic with { Id = "14/Farm", Kind = "Farm" };
var powerSite = civic with { Id = "14/Energy", Kind = "Energy" };
var defenseSite = civic with { Id = "14/Defense", Kind = "Defense" };
var shopSite = civic with { Id = "14/Shop", Kind = "Shop" };
ColonyFacility[] coreFacilities = [foodSite, powerSite, smelterSite, shopSite];
var tradingCapacity = settlementCapacity with { Residents = 3, Customers = 10 };
int regionalOrders = LivingColonyEconomy.RegionalOrders(
    LivingColonyEconomy.HasCoreInfrastructure(coreFacilities), tradingCapacity, 5);
var regionalTrading = LivingColonyEconomy.Advance(new LivingColony(3, 70), tradingCapacity, livingServices, 5,
    regionalOrders: regionalOrders);
var regionalRevenue = ColonyEconomy.ClosePeriod(new ColonyLedger(), 0, 0,
    regionalTradeCredits: regionalOrders * LivingColonyEconomy.CreditsPerRegionalOrder);
Expect(LivingColonyEconomy.Development(coreFacilities).Name == "Colony" &&
    !LivingColonyEconomy.HasCoreInfrastructure(coreFacilities[..^1]) &&
    LivingColonyEconomy.RegionalOrders(true, tradingCapacity, 2) == 0 &&
    regionalOrders == 3 && regionalTrading.Commerce == 3 &&
    regionalRevenue.Treasury + regionalRevenue.Market == 15,
    "Basic infrastructure starts regional trade without player sales and yields colony revenue");
var established = LivingColonyEconomy.RecordOutput(new LivingColony(3, 70), true, 1_000);
var metropolis = LivingColonyEconomy.RecordOutput(established, true, 4_000);
var suspendedOutput = LivingColonyEconomy.RecordOutput(metropolis, false, 500);
Expect(established is { Established: true, LifetimeGdp: 1000, LastPeriodGdp: 1000 } &&
    LivingColonyEconomy.Development(coreFacilities, established).Name == "Industrial Hub" &&
    LivingColonyEconomy.ProductionBonus(established) == 35 &&
    LivingColonyEconomy.FactoryReward(metropolis, 200) == 250 &&
    LivingColonyEconomy.Development(coreFacilities, metropolis).Name == "Metropolis" &&
    suspendedOutput is { Established: true, LifetimeGdp: 5000, LastPeriodGdp: 0 },
    "Colony rank and factory bonuses follow earned GDP and a service outage stops new output");
ColonyFacility[] milestones = [foodSite, powerSite, smelterSite, assemblerSite, defenseSite, marketSite, existingConnector];
string[] milestonesExpected = ["Farm", "Energy", "Refinery", "Factory", "Defense", "Market", "Market Berth", "Warehouse"];
for (int milestone = 0; milestone < milestonesExpected.Length; milestone++)
{
    var stageLedger = new ColonyLedger(Treasury: 500, Facilities: milestones[..milestone]);
    var stageOffer = LivingColonyContracts.View(stageLedger, settlementCapacity, 1).Offers.First();
    Expect(stageOffer.Kind == milestonesExpected[milestone], $"Colony construction stage {milestonesExpected[milestone]}");
}
var energyLedger = new ColonyLedger(Treasury: 500, Facilities: [foodSite]);
var shortTreasury = new ColonyLedger(Treasury: 133, Market: 206, Facilities: [foodSite, powerSite], Opened: true);
var fundedRefinery = LivingColonyContracts.Apply(shortTreasury, settlementCapacity, 1, "ColonyContractAccept", "build/Refinery").Ledger;
var cancelledRefinery = LivingColonyContracts.Apply(fundedRefinery, settlementCapacity, 1,
    "ColonyContractCancel", fundedRefinery.Contracts?.Active?.Id).Ledger;
var completedRefinery = LivingColonyContracts.Verify(fundedRefinery with
    { Facilities = [foodSite, powerSite, smelterSite] }, 1).Ledger;
Expect(fundedRefinery is { Treasury: 200, Market: 206, Contracts.Active.InfrastructureGrant: 67 } &&
    LivingColonyContracts.AvailableTreasury(fundedRefinery) == 0 &&
    fundedRefinery.Journal?.Single().Postings.Sum(posting => posting.Credits) == 0 &&
    cancelledRefinery is { Treasury: 133, Market: 206, Contracts.Active: null } &&
    completedRefinery is { Treasury: 0, Contracts.Active: null } &&
    completedRefinery.Contracts?.FundedMilestones?.Single() == "Refinery" &&
    LivingColonyContracts.Apply(completedRefinery with { Facilities = shortTreasury.Facilities }, settlementCapacity,
        1, "ColonyContractAccept", "build/Refinery").Ledger.Contracts?.Active is null,
    "Regional construction aid covers only the shortfall, is returned on cancellation, and funds a milestone once");
var energyWork = LivingColonyContracts.Apply(energyLedger, settlementCapacity, 1, "ColonyContractAccept", "build/Energy").Ledger;
var linkedStation = energyWork with { Facilities = [foodSite, powerSite with { Grid = 16 }] };
Expect(LivingColonyContracts.Verify(linkedStation, 1).Ledger == linkedStation &&
    LivingColonyContracts.RecordGeneration(linkedStation, 1, 2, [(99, 12_000d)]) == linkedStation,
    "A working station needs measured generation on its own grid before payout");
var generated = LivingColonyContracts.RecordGeneration(linkedStation, 1, 3, [(16, 6_000d)]);
Expect(LivingColonyContracts.Verify(generated, 1).Ledger.Contracts?.History?.Single().Reward == 80,
    "A new owned station completes its contract after generating five kWh");
var berthLedger = new ColonyLedger(Treasury: 500, Facilities: milestones[..^1], MarketConnectorIds: [existingConnector.Id]);
var berthOffer = LivingColonyContracts.View(berthLedger, settlementCapacity, 1).Offers.Single(offer => offer.Kind == "Market Berth");
var berthAssignment = LivingColonyContracts.Apply(berthLedger, settlementCapacity, 1, "ColonyContractAccept", berthOffer.Id).Ledger;
var retaggedBerth = berthAssignment with { Facilities = milestones };
var completedBerth = LivingColonyContracts.Verify(retaggedBerth with
    { Facilities = [.. milestones[..^1], existingConnector with { Id = "10/MarketBerth/new" }] }, 1).Ledger;
Expect(LivingColonyContracts.Verify(retaggedBerth, 1).Ledger == retaggedBerth &&
    completedBerth.Contracts?.History?.Single().Reward == 120,
    "Market berth contract verifies new working construction and rejects retagging an existing connector");
Expect(LivingColonyEconomy.Development(Enumerable.Range(0, 50).Select(i => civic with { Id = i.ToString() })).Points == 12 &&
    LivingColonyEconomy.Development([civic, civic, civic with { Id = "inactive", Operational = false }]).Points == 2,
    "Facility registration deduplicates and caps development by role");
var opening = new ColonyLedger(Treasury: 4, Market: 5, Wages: 3, Living: new LivingColony(0, 70));
var posted = LivingColonyEconomy.PostPeriod(opening, ColonyEconomy.ClosePeriod(opening, 4000, 25), immigration);
var postings = posted.Journal!.Single().Postings;
Expect(postings.Sum(entry => entry.Credits) == 0 && postings[0].Credits == posted.Treasury - opening.Treasury &&
    LivingColonyEconomy.PostPeriod(posted, posted, immigration) == posted, "Colony accounting balances and suppresses duplicate periods");
var persistedColony = System.Text.Json.JsonSerializer.Deserialize<ColonyLedger>(System.Text.Json.JsonSerializer.Serialize(posted));
var legacyColony = System.Text.Json.JsonSerializer.Deserialize<ColonyLedger>("""{"Treasury":87,"Market":20}""");
Expect(persistedColony?.Living == immigration && persistedColony.Journal?.Length == 1 &&
    legacyColony is { Treasury: 87, Market: 20, Living: null }, "Living colony and legacy ledger migration round trip");
Console.WriteLine("PASS: Living Colonies simulation, infrastructure caps, ledger balance, duplicate suppression and persistence.");

var shortage = new ColonyCapacity(2, 2, 1, 10, 2, 2);
var contractLedger = new ColonyLedger(Treasury: 200, Facilities: [civic]);
var construction = LivingColonyContracts.View(contractLedger, shortage, 1).Offers.Single(offer => offer.Kind == "Housing");
var accepted = LivingColonyContracts.Apply(contractLedger, shortage, 1, "ColonyContractAccept", construction.Id).Ledger;
Expect(accepted.Contracts?.Active is not null &&
    LivingColonyContracts.AvailableTreasury(accepted) == 200 - construction.Reward &&
    LivingColonyContracts.Verify(accepted, 1).Ledger == accepted,
    "Construction reserves funds without counting a pre-existing site");
var newQuarters = civic with { Id = "11/Housing", Grid = 11 };
var otherEngineer = accepted with { Facilities = [civic, newQuarters with { Owner = 2 }] };
Expect(LivingColonyContracts.Verify(otherEngineer, 1).Ledger == otherEngineer,
    "An unrelated engineer's site cannot fulfill the contract");
var funded = accepted with { Facilities = [civic, newQuarters] };
var complete = LivingColonyContracts.Verify(funded, 1).Ledger;
var revived = System.Text.Json.JsonSerializer.Deserialize<ColonyLedger>(
    System.Text.Json.JsonSerializer.Serialize(complete))!;
var completedView = LivingColonyContracts.View(revived, shortage, 1);
Expect(complete.Treasury == 200 - construction.Reward && LivingColonyBusiness.View(complete, 1).PersonalBalance == construction.Reward &&
    complete.Business!.Journal!.Single().Postings.Sum(posting => posting.Credits) == 0 &&
    completedView.History.Single().Reward == construction.Reward && completedView.Reputation == 3 &&
    completedView.Active is null && LivingColonyContracts.Verify(revived, 1).Ledger == revived,
    "A registered upgrade releases a balanced, persistent payment exactly once");

var damaged = contractLedger with { Facilities = [civic with { Condition = 65, Operational = false }] };
var repair = LivingColonyContracts.View(damaged, settlementCapacity, 1).Offers.Single(offer => offer.Kind == "Housing");
var repairAccepted = LivingColonyContracts.Apply(damaged, settlementCapacity, 1, "ColonyContractAccept", repair.Id).Ledger;
var repairCancelled = LivingColonyContracts.Apply(repairAccepted, settlementCapacity, 1,
    "ColonyContractCancel", repairAccepted.Contracts?.Active?.Id).Ledger;
Expect(LivingColonyContracts.AvailableTreasury(repairCancelled) == damaged.Treasury &&
    LivingColonyContracts.Verify(repairCancelled with { Facilities = [civic] }, 1).Ledger.Wages == 0 &&
    LivingColonyContracts.Verify(repairAccepted with { Facilities = [newQuarters] }, 1).Ledger.Wages == 0 &&
    LivingColonyBusiness.View(LivingColonyContracts.Verify(repairAccepted with { Facilities = [civic] }, 1).Ledger, 1).PersonalBalance == repair.Reward,
    "Cancellation releases funding and a repair requires its original facility");
var repairedOnce = LivingColonyContracts.Verify(repairAccepted with { Facilities = [civic] }, 1).Ledger;
var damagedAgain = repairedOnce with { Facilities = damaged.Facilities };
Expect(LivingColonyContracts.View(damagedAgain, settlementCapacity, 1).Offers.All(offer => offer.Id != repair.Id) &&
    LivingColonyContracts.View(LivingColonyContracts.ReopenRepair(damagedAgain, civic.Id), settlementCapacity, 1)
        .Offers.Any(offer => offer.Id == repair.Id) &&
    !OperationalIncidents.IsBlackout(1, 5, 0, 0, failedGeneratorAlreadyExcluded: true),
    "New incident damage opens a fresh repair and counts the remaining generator as backup");
Console.WriteLine("PASS: Living Colonies contract reservations, repair and construction verification, career and one-time payment.");

var iron = new Guid("cb651320-76fb-413d-bdde-c46f35b7180d");
var plate = new Guid("292eba9e-e5f8-4951-8038-e476a677b584");
Expect(CommodityPricing.KeenStationPayout(27m) == 13.50m && CommodityPricing.KeenStationPayout(null) is null &&
    CommodityPricing.Market(iron, CommodityPricing.Kind.Ore, 1, 5, 0) == new CommodityPricing.Quote(25.65m, 18.90m, 18_900m) &&
    CommodityPricing.Market(iron, CommodityPricing.Kind.Ore, 1, 5, 100_000) == new CommodityPricing.Quote(22.95m, 14.85m, 14_850m) &&
    ColonyTrade.Demand(18.90m, 1, 0, 8000) == 423 &&
    ColonyTrade.Demand(14.85m, 1, 99_000, 20_000) == 1000 &&
    CommodityPricing.Market(iron, CommodityPricing.Kind.Ore, 1, 3, 100_000)?.Buyback > 13.50m &&
    CommodityPricing.Market(iron, CommodityPricing.Kind.Ore, 1, 2)?.Retail == 0,
    "Ore prices beat station prices across stock levels and respect funds and DEFCON");
Expect(CommodityPricing.KeenUnitPrice(plate) == 1085 &&
    CommodityPricing.Market(plate, CommodityPricing.Kind.Component, 20, 5) == new CommodityPricing.Quote(976.50m, 678.125m, null) &&
    CommodityPricing.Market(Guid.Empty, CommodityPricing.Kind.Ingot, 1, 5) == new CommodityPricing.Quote(0.135m, 0.081m, null) &&
    CommodityPricing.Market(Guid.Empty, CommodityPricing.Kind.Component, 1, 5) is null,
    "Market spreads and missing vanilla prices are handled by commodity type");
Console.WriteLine("PASS: Living Colonies stock-sensitive prices, affordability and DEFCON.");

var fundedMarket = ColonyEconomy.FundBulkMarket(new ColonyLedger(Market: 8000), 1);
var sale = new PendingShipPurchase(14, 15, 1, ShipyardPricing.BuybackOffer(10_001m), "Test hull");
var reservedSale = ColonyEconomy.ReserveShipPurchase(fundedMarket, sale);
var paidSale = ColonyEconomy.ResolveShipPurchase(reservedSale, removed: true);
Expect(sale.Credits == 6000 && reservedSale.Market == fundedMarket.Market - 6000 &&
    ColonyEconomy.ReserveShipPurchase(reservedSale, sale) == reservedSale &&
    ColonyEconomy.ResolveShipPurchase(reservedSale, removed: false).Market == fundedMarket.Market &&
    paidSale.PendingShipPurchase is null && paidSale.PurchasedShipGrids!.Single() == 14 &&
    ColonyEconomy.ReserveShipPurchase(paidSale, sale) == paidSale,
    "Ship sale reserves funds once, releases a failed removal, and records a completed purchase");
Expect(fundedMarket.Market == 1_250_000 &&
    ReferenceEquals(fundedMarket, ColonyEconomy.FundBulkMarket(fundedMarket, 2)) &&
    ColonyTrade.Demand(18.90m, 1, 0, fundedMarket.Market) == 66_137 &&
    ColonyEconomy.ClosePeriod(fundedMarket, 8000, 0, marketCustomers: 18).Market == 1_272_400 &&
    ColonyEconomy.ClosePeriod(fundedMarket, 8000, 0, marketCustomers: 2).Market == 1_254_480,
    "Bulk market opens once, can afford a multi-tonne lot, and replenishes while active");

return 0;

static void Expect(bool passed, string name)
{
    if (!passed)
        throw new InvalidOperationException($"Failed: {name}");
}

