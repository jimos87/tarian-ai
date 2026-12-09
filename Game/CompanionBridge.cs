using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Tarian.Companion;
using SE2Core;

namespace SE2TARIAN.Game;

internal sealed class CompanionBridge(Func<string?> currentWorld) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ConditionalWeakTable<BlueprintProduction.WeldTarget, Choice> _targets = new();

    private readonly string _namingSession = Guid.NewGuid().ToString("N");
    private static long _lastRead;
    internal static bool IsActive => Environment.TickCount64 - Interlocked.Read(ref _lastRead) < 5000 && Interlocked.Read(ref _lastRead) != 0;

    internal void Start() => _ = Task.Run(Listen);
    public void Dispose() => _stop.Cancel();

    private async Task Listen()
    {
        var stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Protocol.Pipe, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                using var reader = new StreamReader(pipe);
                using var writer = new StreamWriter(pipe);
                var line = await reader.ReadLineAsync(deadline.Token);
                if (line is null || line.Length > 4096)
                    continue;
                var request = JsonSerializer.Deserialize<Request>(line);
                var response = request is null ? new Response(null, "Invalid request.") : Handle(request);
                await writer.WriteLineAsync(JsonSerializer.Serialize(response).AsMemory(), deadline.Token);
                await writer.FlushAsync(deadline.Token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or JsonException)
            {
                if (!stop.IsCancellationRequested && error is IOException)
                    await Task.Delay(300);
            }
            catch (Exception error)
            {
                Log.Write($"Companion bridge: {error.Message}");
                await Task.Delay(1000);
            }
        }
    }

    private Choice Identify(BlueprintProduction.WeldTarget target) =>
        _targets.GetValue(target, value => new Choice(Guid.NewGuid().ToString(), value.ToString(), BuildKey(value)));

    private static string? BuildKey(BlueprintProduction.WeldTarget target)
    {
        if (target.Grid is { } grid) return $"grid:{grid.Entity.DEntity}";
        if (target.Projections.Length == 0) return null;
        var projection = target.Projections[0];
        return $"projection:{projection.Source.Entity.DEntity}";
    }

    private static string BuildKey(string id)
    {
        // A free projection may contain several roots. The Shipyard target represents the whole projection.
        return id.StartsWith("projection:", StringComparison.Ordinal) ? id[..id.LastIndexOf(':')] : id;
    }

    private Response Handle(Request request)
    {
        string? key = currentWorld();
        var industry = key is null ? null : FactoryProduction.Read(key);
        var targets = industry?.Construction?.Build.WeldTargets ?? [];
        if (request.Action != "Read")
        {
            if (key is null || key != request.World)
                return new(null, "The world changed. Wait for the connection to refresh.");
            if (request.Action.StartsWith("Colony", StringComparison.Ordinal))
                return new(null, ColonyManagement.Submit(key, request.Action, request.Value, request.Quantity));
            if (request.Action is "IffSaveVessel" or "IffRemoveVessel" or "IffSaveFaction" or "IffRemoveFaction" or
                "IffSettings" or "IffTestContact" or "IffMarkHostile" or "IffClearHostile")
                return new(null, IffService.Submit(key, request));
            if (request.Action == "QraActivate")
                return new(null, QraControl.RequestActivation(key, request.Value is { Length: > 0 } reason
                    ? reason[..Math.Min(160, reason.Length)] : "Manual activation"));
            if (request.Action == "QraStandDown")
                return new(null, QraControl.StandDown(key));
            if (request.Action == "Refresh")
            {
                CargoCatalogue.RequestRefresh();
                FactoryProduction.RequestDiscovery();
                return new(null, "Refresh requested.");
            }
            if (request.Action == "Research" && request.Value is { } skill &&
                (skill is "pause" or "clear" || SkillTree.Catalog.Any(entry => entry.Id == skill) || SkillTree.Plans.ContainsKey(skill)))
            {
                SkillTrainingMonitor.Act(key, skill);
                return new(null, "Research request submitted.");
            }
            if (request.Action is "StartTurnaround" or "EndTurnaround" or "StartQra" or "StartRecovery" or "StartExtendedDocking" or "ResetTurnaround")
            {
                var departure = EngineeringTelemetry.ReadDeparture(Sessions.Client);
                if (request.Value is not { } berth || departure?.Turnaround?.Id != berth)
                    return new(null, "The docked ship changed. Select its current berth.");
                if (request.Action == "StartQra")
                    return new(null, FlightDeparture.SubmitQra(departure));
                return new(null, FlightDeparture.Submit(berth, request.Action, request.Manifest));
            }
            if (request.Action is "StartCargoLoad" or "StartCargoUnload" or "CancelCargoLoad")
                return new(null, CargoLoading.Submit(key, request));
            if (!Enum.TryParse<FactoryProduction.ActionKind>(request.Action, out var action) ||
                !Enum.IsDefined(action) || request.Quantity is < 0 or > 100)
                return new(null, "Unknown command or invalid quantity.");
            var target = targets.FirstOrDefault(candidate => Identify(candidate).Id == request.Value);
            if (action is FactoryProduction.ActionKind.QuoteConstruction or FactoryProduction.ActionKind.StartDelivery && target is null)
                return new(null, "Scan and select a current target.");
            if (action == FactoryProduction.ActionKind.StartDelivery &&
                (industry?.Quote is not { } quote || !ReferenceEquals(quote.Target, target) || request.Credits != quote.Pricing.Credits))
                return new(null, "The quote changed. Review the new charge.");
            if (action is FactoryProduction.ActionKind.StartDelivery or FactoryProduction.ActionKind.QueueConstruction or FactoryProduction.ActionKind.QuoteConstruction)
                Log.Write($"Companion shipyard request accepted · {action} · yard {request.Yard} · {target?.Name ?? "no target"}");
            FactoryProduction.Submit(key, new(action, request.Machine, request.Recipe, request.Quantity,
                target, request.Yard, request.Name));
            return new(null, "Request submitted. Check the live status for the result.");
        }

        if (key is null)
            return new(null, "Load a saved local world.");
        Interlocked.Exchange(ref _lastRead, Environment.TickCount64);
        var machines = industry?.Factories.Select(machine => new Machine(machine.Id, machine.Name,
            string.Join("\n", new[] { machine.Status }.Concat(machine.Orders).Concat(machine.Storage ?? [])),
            machine.Recipes.Select(recipe => new Recipe(recipe.Id, recipe.Name,
                $"{recipe.BatchOutput} · {recipe.BatchTime}\n{recipe.BatchInputs}\n{recipe.InStorage:N0} in storage · {recipe.Scheduled:N0} queued")).ToArray())).ToArray() ?? [];
        var cargo = CargoCatalogue.Read();
        var training = SkillTrainingMonitor.Read(key);
        string research = training is null ? "No active training." : string.Join("\n", training.Queue.Select(entry =>
            $"{SkillTree.Catalog.FirstOrDefault(skill => skill.Id == entry.Skill)?.Name ?? entry.Skill} · level {entry.Level}"));
        var skills = SkillTree.Catalog.Select(skill => new Choice(skill.Id,
            $"{skill.Name} · level {training?.Levels.GetValueOrDefault(skill.Id) ?? 0}/{SkillTree.MaxLevel}")).ToArray();
        string yardStatus = string.Join("\n", new[] { industry?.DeliveryStatus, industry?.Build?.Status }.OfType<string>());
        var selectedQuote = industry?.Quote;
        if (selectedQuote is not null)
            yardStatus += $"\n{selectedQuote.Target.Name} · {selectedQuote.DryKg / 1000:N2} t · {selectedQuote.Pricing.Credits:N0} CR · {TimeSpan.FromSeconds(selectedQuote.Pricing.Seconds):g}\n" +
                string.Join("\n", selectedQuote.Materials.Requirements.Concat(selectedQuote.Materials.Ingots ?? []).Concat(selectedQuote.Materials.Ore));
        return new(new(key, BaseDisplays.ReadMenu(key),
            string.Join("\n", (industry?.IffContacts ?? []).Concat(industry?.OreTargets ?? [])), yardStatus,
            research, machines, [], cargo, [], skills,
            industry?.Shipyards.Select(yard => new Choice(yard.Slot.ToString(), $"{yard.Name} · {(yard.Online ? "online" : "offline")}")).ToArray() ?? [],
            targets.Select(Identify).ToArray(), _namingSession, CargoLoading.Read(key), EngineeringTelemetry.ReadDeparture(Sessions.Client), CareerQualifications.Read(training), VanillaJourney.Read(key), ColonyManagement.Read(key),
            IffService.Read(key), QraControl.Read(key)), industry?.Notice ?? "Connected.")
        {
            QuoteCredits = selectedQuote?.Pricing.Credits,
            WalletCredits = industry?.WalletCredits,
            QuoteTarget = selectedQuote is null ? null : Identify(selectedQuote.Target).Id
        };
    }
}

