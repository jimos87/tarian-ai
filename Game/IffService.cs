using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.Factions;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Relations;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics.Data;
using SE2Core;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal static class IffService
{
    private sealed record SavedWorld(IffVessel[] Vessels, IffFaction[] Factions, IffSettings Settings, IffEvent[] History,
        int[]? ManualHostileGrids = null);
    private sealed record Published(string Key, IffView View);
    private sealed record Preferences(double Range, string Filter, bool ShowStaticGrids = false);
    private static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarian AI", "IFF");
    private static readonly ConcurrentQueue<(string Key, Request Request)> Commands = new();
    private static readonly ConcurrentQueue<(string Key, string Contact, string Message)> Notices = new();
    private static readonly Dictionary<string, IffContact> Contacts = new(StringComparer.Ordinal);
    private static readonly Dictionary<Guid, IffVessel> Vessels = [];
    private static readonly Dictionary<int, IffFaction> Factions = [];
    private static readonly List<IffEvent> History = [];
    private static IffSettings _settings = new();
    private static Published? _published;
    private static string? _key;
    private static int _scanOffset;
    private static int _simulationId;
    private static long _nextSave;
    private static bool _dirty;
    private static readonly HashSet<string> ScrambleBand = new(StringComparer.Ordinal);
    private static readonly HashSet<int> ManualHostileGrids = [];
    private static readonly HashSet<string> ManualHostileSession = new(StringComparer.Ordinal);
    private static int _defconLevel = 5;

    internal static IffView? Read(string key) => Volatile.Read(ref _published) is { } result && result.Key == key ? result.View : null;
    internal static void Record(string key, string contact, string message) => Notices.Enqueue((key, contact, message));

    internal static DepartureView IdentifyDeparture(Entity grid, DepartureView departure)
    {
        int id = GridHelper.GetGridId(grid.Data);
        var data = Volatile.Read(ref _published)?.View;
        var contact = id < 0 ? null : data?.Contacts.FirstOrDefault(value => !value.Simulated && value.GridId == id);
        var vessel = id < 0 ? null : data?.Vessels.FirstOrDefault(value => value.GridId == id);
        string? squawk = vessel?.Emergency ?? IffCatalog.ShipSquawk(departure.Ship) ?? vessel?.TransmittedSquawk;
        string? identity = vessel is null ? null :
            string.Join(" ", new[] { vessel.Military ? "Military" : "Civilian",
                string.IsNullOrWhiteSpace(vessel.Callsign) ? vessel.Name : vessel.Callsign, vessel.Flight }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (contact is { Verification: "Conflict" }) identity = "Identity conflict · Confirm registration";
        return departure with { IffIdentity = identity, IffSquawk = squawk };
    }

    internal static string Submit(string key, Request request)
    {
        if (request.Action == "IffSaveVessel" && (request.Vessel is not { } vessel ||
            string.IsNullOrWhiteSpace(vessel.Name) || IffCatalog.Build(vessel.Type, vessel.Size, vessel.Faction) is null ||
            vessel.GridId is < 0 || !string.IsNullOrWhiteSpace(vessel.Declared) && !IffCatalog.TryDecode(vessel.Declared, out _, out _, out _) ||
            !string.IsNullOrWhiteSpace(vessel.Emergency) && !IffCatalog.Emergencies.ContainsKey(vessel.Emergency)))
            return "Enter a vessel name and valid classification. Set emergency squawks using the emergency field.";
        if (request.Action == "IffSaveFaction" && (request.Faction is not { } faction ||
            !IffCatalog.ValidFaction(faction.Id) || string.IsNullOrWhiteSpace(faction.Name) ||
            !IffCatalog.Relationships.Contains(faction.Relationship, StringComparer.OrdinalIgnoreCase)))
            return "Enter an allocatable faction ID, name and diplomatic relationship.";
        if (request.Action == "IffSettings" && (request.IffSettings is not { } settings || !double.IsFinite(settings.Range)))
            return "Enter valid IFF settings.";
        if (request.Action is "IffMarkHostile" or "IffClearHostile" &&
            Read(key)?.Contacts.Any(contact => contact.Id == request.Value && !contact.Simulated &&
                (request.Action == "IffClearHostile" ? contact.ManualHostile : contact.State == "Active" && contact.Distance is > .01)) != true)
            return "Select an eligible live contact.";
        Commands.Enqueue((key, request));
        return "IFF request queued. Check the updated registry or event history.";
    }

    private static readonly ConcurrentQueue<(string World, Entity Grid, string Name, string Code)> ShipSquawks = new();

    internal static string SetShipSquawk(string key, string? name, string code)
    {
        if (!IffCatalog.TryDecode(code, out _, out _, out _))
            return "Generate a valid squawk first.";
        if (EngineeringTelemetry.ReadControlledGrid(Sessions.Client) is not { } grid)
            return "Sit in the cockpit of a ship you own.";
        string label = new string((name ?? "").Where(character => !char.IsControl(character)).Take(100).ToArray()).Trim();
        ShipSquawks.Enqueue((key, grid, label, code));
        return "Squawk queued for the current ship. Check the grid name after the next scan.";
    }

    internal static void Tick(Session server, string key, Entity? observer)
    {
        if (_key != key)
        {
            SaveDirty();
            Open(key);
        }
        var now = DateTimeOffset.UtcNow;
        bool persist = false;
        while (Commands.TryDequeue(out var command))
            if (command.Key == key) persist |= Apply(command.Request, now);
        while (Notices.TryDequeue(out var notice))
            if (notice.Key == key)
            {
                AddEvent(now, notice.Contact, notice.Message);
                persist = true;
            }

        var player = server.TryGet<IdentitiesSessionComponent>()?.LocalIdentity ?? default;
        while (ShipSquawks.TryDequeue(out var squawk))
        {
            if (squawk.World != key || !ReferenceEquals(squawk.Grid, observer) || (long)player == 0 ||
                squawk.Grid.TryGet<CubeGridComponent>() is not { } ship || ShipyardRegistry.Owner(ship) != player)
                continue;
            string current = ship.DisplayName.EvaluateText() ?? "";
            string label = squawk.Name.Length == 0 ? current : IffLookup.PreserveGridTags(squawk.Name, current);
            ship.DisplayName = IffLookup.GridName(label, squawk.Code);
            AddEvent(now, label, $"Applied squawk {squawk.Code}");
            persist = true;
        }
        observer ??= server.GetEntitiesOfType<CharacterComponent>()
            .FirstOrDefault(entity => entity.TryGet<OwnershipComponent>()?.Owner == player && (long)player != 0);
        if (observer is not null)
            Scan(server, observer, player, now);

        foreach (var contact in Contacts.Values.ToArray())
        {
            if (contact.Simulated) continue;
            string state = IffCatalog.TrackState(now - contact.Seen);
            if (state != contact.State)
            {
                Contacts[contact.Id] = contact with { State = state, Distance = null, Relative = null, RelativeVelocity = null };
                AddEvent(now, contact.Name, $"Contact {state.ToLowerInvariant()}");
            }
            if (now - contact.Seen > TimeSpan.FromMinutes(5)) Contacts.Remove(contact.Id);
        }

        var threats = Contacts.Values.Select(contact => (Contact: contact, Assessment: DefconAssessment.Assess(contact)))
            .Where(item => item.Assessment.Track is not null)
            .OrderBy(item => item.Assessment.Level).ThenBy(item => item.Assessment.Distance).ToArray();
        var defcon = threats.FirstOrDefault().Assessment ?? DefconStatus.Normal;
        if (defcon.Level != _defconLevel)
        {
            _defconLevel = defcon.Level;
            string message = defcon.Track is { } track ? $"DEFCON {defcon.Level} · {track} · {defcon.Distance:N0} m" :
                $"DEFCON {defcon.Level} · no qualifying hostile tracks";
            AddEvent(now, "DEFCON", message);
            Log.Write(message);
        }
        var scramble = threats.FirstOrDefault(item => item.Assessment.Level <= 3 && !ScrambleBand.Contains(item.Contact.Id));
        bool canScramble = _settings.DefconScrambleEnabled && QraControl.PilotInShip;
        if (canScramble && scramble.Contact is { } hostileContact)
        {
            string reason = $"DEFCON {scramble.Assessment.Level} · hostile {hostileContact.Name} at {scramble.Assessment.Distance:N0} m";
            var departure = EngineeringTelemetry.Read(Sessions.Client)?.Departure;
            if (departure is { ConnectorLocked: true, Secured: true, Turnaround.Id: not null })
                FlightDeparture.SubmitQra(departure, reason, defconTriggered: true);
            else
                QraControl.RequestActivation(key, reason, defconTriggered: true);
        }
        ScrambleBand.Clear();
        if (canScramble)
            ScrambleBand.UnionWith(threats.Where(item => item.Assessment.Level <= 3).Select(item => item.Contact.Id));
        var view = new IffView(Contacts.Values.OrderBy(contact => contact.Distance ?? double.MaxValue).ToArray(),
            Vessels.Values.OrderBy(vessel => vessel.Name).ToArray(), Factions.Values.OrderBy(faction => faction.Id).ToArray(),
            _settings, History.ToArray(), defcon);
        Volatile.Write(ref _published, new Published(key, view));
        if (persist || _dirty && Environment.TickCount64 >= _nextSave) Flush();
    }

    private static void Scan(Session server, Entity observer, IdentityId player, DateTimeOffset now)
    {
        var factions = server.TryGet<FactionsSessionComponent>();
        var relations = server.TryGet<RelationsSessionComponent>();
        var origin = observer.Data.GetWorldTransform().Position;
        IffVector? observerVelocity = ReadVelocity(observer);
        var registered = Vessels.Values.Where(vessel => vessel.GridId.HasValue).ToDictionary(vessel => vessel.GridId!.Value);
        long started = Stopwatch.GetTimestamp();
        IffFaction[]? knownFactions = null;
        int index = 0, scanned = 0;
        bool capped = false;
        foreach (var entity in server.GetEntitiesOfType<CubeGridComponent>())
        {
            if (index++ < _scanOffset) continue;
            if (++scanned > 512 || (scanned % 16 == 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds > 3))
            {
                _scanOffset = index - 1;
                capped = true;
                break;
            }
            if (entity.TryGet<CubeGridComponent>() is not { } grid) continue;
            var rawPosition = entity.Data.GetWorldTransform().Position;
            var offset = rawPosition - origin;
            double distance = offset.Length();
            if (!double.IsFinite(distance) || distance > _settings.Range) continue;
            int id = GridHelper.GetGridId(entity.Data);
            var vessel = registered.GetValueOrDefault(id);
            var owner = ShipyardRegistry.Owner(grid);
            long ownerId = (long)owner;
            var gameFaction = ownerId == 0 ? null : factions?.TryGetFactionOf(owner);
            long? factionId = gameFaction is null ? null : (long)gameFaction.Identity;
            var faction = factionId.HasValue ? Factions.Values.FirstOrDefault(value => value.Registered && value.GameId == factionId) : null;
            var vesselFaction = vessel is not null ? Factions.GetValueOrDefault(vessel.Faction) : null;
            string name = grid.DisplayName.EvaluateText() ?? "Unnamed grid";
            if (owner == player && ownerId != 0 && name.Contains('[') && IffCatalog.ShipSquawk(name) is null &&
                IffLookup.ConvertGridDescription(name, knownFactions ??= Factions.Values.ToArray(), faction?.Id ?? 1) is { } converted)
            {
                string previousName = name;
                grid.DisplayName = name = converted.Name;
                AddEvent(now, name, $"Applied squawk {converted.Code} from grid name");
                Log.Write($"Squawk converted · {previousName} → {name}");
            }
            string? declaration = IffCatalog.ShipSquawk(name) ?? vessel?.Declared;
            string? squawk = vessel?.Emergency ?? declaration ?? vessel?.AssignedSquawk;
            bool emergency = squawk is not null && IffCatalog.Emergencies.ContainsKey(squawk);
            bool valid = IffCatalog.TryDecode(squawk, out int type, out _, out _);
            bool claimedWrong = vessel is not null && declaration is not null &&
                declaration != vessel.AssignedSquawk && !IffCatalog.Emergencies.ContainsKey(declaration);
            bool invalid = squawk is not null && !valid && !emergency;
            bool factionConflict = vesselFaction is { Registered: true, GameId: { } expected } &&
                factionId.HasValue && expected != factionId;
            bool ownerConflict = vessel?.OwnerId is long recorded && ownerId != 0 && recorded != ownerId;
            bool conflict = invalid || claimedWrong || factionConflict || ownerConflict;
            bool verified = !conflict && vessel is not null && ownerId != 0 &&
                (vessel.OwnerId == ownerId || vesselFaction is { Registered: true, GameId: { } enrolled } && enrolled == factionId);
            bool friendly = ownerId != 0 && (owner == player || factions?.InSameFaction(player, owner) == true);
            bool hostile = !friendly && ownerId != 0 && (long)player != 0 &&
                relations?.GetRelationFromOwners(player, owner) == RelationState.Hostile;
            string contactId = id >= 0 ? $"Grid {id}" : $"Live {entity.DEntity}";
            bool manualHostile = (id >= 0 && ManualHostileGrids.Contains(id)) || ManualHostileSession.Contains(contactId);
            string iff = manualHostile ? "Hostile" : IffCatalog.Classify(friendly, hostile, faction?.Relationship, hasOwner: ownerId != 0);
            string verification = conflict ? "Conflict" : verified ? "Verified" : vessel is not null ? "Registered, unverified" :
                declaration is not null ? "Declared, unverified" : "Unidentified";
            string? advisory = conflict ? "Security warning · Investigate conflicting or invalid transponder" :
                emergency ? IffCatalog.Emergencies[squawk!] : manualHostile ? "Military alert · Manually designated hostile" :
                iff == "Hostile" ? "Military alert · Confirmed ownership or faction relation" :
                iff == "Unknown" ? "Identification requested" : null;
            var position = new IffVector(rawPosition.X, rawPosition.Y, rawPosition.Z);
            var relative = new IffVector(offset.X, offset.Y, offset.Z);
            IffVector? velocity = ReadVelocity(entity);
            IffVector? relativeVelocity = velocity is not null && observerVelocity is not null ? velocity - observerVelocity : null;
            double? heading = velocity is { Length: > .1 } ? (Math.Atan2(velocity.X, -velocity.Z) * 180 / Math.PI + 360) % 360 : null;
            bool military = vessel?.Military ?? (valid && (type is >= 40 and <= 59 or 74 or 83 or 85));
            string? condition = entity.TryGet<GridPhysicsComponent>()?.GridMotionType.ToString();
            var contact = new IffContact(contactId, name, id >= 0 ? id : null, "Active", iff, verification, squawk,
                emergency, military, false, position, velocity, relative, relativeVelocity, heading, distance,
                faction?.Name ?? factionId?.ToString(), condition, now, vessel?.Id.ToString(), advisory, vessel?.Callsign,
                vessel?.Flight, factionId, ownerId != 0 ? ownerId : null, manualHostile);
            if (!Contacts.TryGetValue(contactId, out var previous) || previous.State != "Active" ||
                previous.Iff != iff || previous.Squawk != squawk || previous.Advisory != advisory)
                AddEvent(now, name, advisory ?? $"{iff} contact detected");
            Contacts[contactId] = contact;
            if (vessel is not null)
            {
                Vessels[vessel.Id] = vessel with { Position = position, Velocity = velocity, Seen = now,
                    Verification = verification, Iff = iff, ObservedName = name };
                _dirty = true;
            }
        }
        if (!capped) _scanOffset = 0;
    }

    private static IffVector? ReadVelocity(Entity entity) =>
        entity.Data.TryGet<RigidBodyData>(out var body) && float.IsFinite(body.LinearVelocity.X) &&
        float.IsFinite(body.LinearVelocity.Y) && float.IsFinite(body.LinearVelocity.Z)
            ? new(body.LinearVelocity.X, body.LinearVelocity.Y, body.LinearVelocity.Z) : null;

    private static bool Apply(Request request, DateTimeOffset now)
    {
        switch (request.Action)
        {
            case "IffSaveVessel" when request.Vessel is { } vessel:
            {
                var id = vessel.Id == Guid.Empty ? Guid.NewGuid() : vessel.Id;
                if (vessel.GridId is int grid && Vessels.Values.Any(other => other.GridId == grid && other.Id != id))
                {
                    AddEvent(now, vessel.Name, $"Registration refused. Grid {grid} is already registered.");
                    return true;
                }
                var old = Vessels.GetValueOrDefault(id);
                var observed = vessel.GridId is int gridId ? Contacts.GetValueOrDefault($"Grid {gridId}") : null;
                if (observed is { State: not "Active" }) observed = null;
                bool sameGrid = old?.GridId == vessel.GridId;
                Vessels[id] = vessel with { Id = id, Name = vessel.Name.Trim(), Registered = old?.Registered ?? now,
                    Declared = string.IsNullOrWhiteSpace(vessel.Declared) ? null : vessel.Declared,
                    Emergency = string.IsNullOrWhiteSpace(vessel.Emergency) ? null : vessel.Emergency,
                    OwnerId = sameGrid ? old?.OwnerId ?? observed?.OwnerId : observed?.OwnerId,
                    Position = observed?.Position ?? (sameGrid ? old?.Position : null),
                    Velocity = observed?.Velocity ?? (sameGrid ? old?.Velocity : null),
                    Seen = observed?.Seen ?? (sameGrid ? old?.Seen : null), Verification = null, Iff = null,
                    ObservedName = observed?.Name ?? (sameGrid ? old?.ObservedName : null) };
                AddEvent(now, vessel.Name, "Registration saved");
                return true;
            }
            case "IffRemoveVessel" when Guid.TryParse(request.Value, out var id) && Vessels.Remove(id, out var vessel):
                AddEvent(now, vessel.Name, "Registration removed");
                return true;
            case "IffSaveFaction" when request.Faction is { } faction:
                if (faction.GameId.HasValue && Factions.Values.Any(other => other.Id != faction.Id && other.GameId == faction.GameId))
                    AddEvent(now, faction.Name, "Faction registry update refused. In-game faction ID is already assigned.");
                else
                {
                    Factions[faction.Id] = faction with { Relationship = IffCatalog.Relationships.First(value =>
                        value.Equals(faction.Relationship, StringComparison.OrdinalIgnoreCase)) };
                    AddEvent(now, faction.Name, "Faction registry updated");
                }
                return true;
            case "IffRemoveFaction" when int.TryParse(request.Value, out int code) && Factions.Remove(code, out var faction):
                AddEvent(now, faction.Name, "Faction registry entry removed");
                return true;
            case "IffSettings" when request.IffSettings is { } settings:
                _settings = settings with { Range = Math.Clamp(settings.Range, 250, 20000),
                    LightGroups = settings.LightGroups?.Where(group => !string.IsNullOrWhiteSpace(group))
                        .Select(group => group.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToArray() };
                return true;
            case "IffMarkHostile" or "IffClearHostile" when request.Value is { } contactId &&
                Contacts.TryGetValue(contactId, out var contact) && !contact.Simulated:
                bool mark = request.Action == "IffMarkHostile";
                if (mark && (contact.State != "Active" || contact.Distance is not > .01)) return false;
                if (contact.GridId is int targetGrid)
                {
                    if (mark) ManualHostileGrids.Add(targetGrid);
                    else ManualHostileGrids.Remove(targetGrid);
                }
                else
                {
                    if (mark) ManualHostileSession.Add(contactId);
                    else ManualHostileSession.Remove(contactId);
                }
                if (!mark && contact.State != "Active")
                    Contacts[contactId] = contact with { ManualHostile = false, Iff = contact.OwnerId is null ? "Neutral" : "Unknown", Advisory = null };
                AddEvent(now, contact.Name, mark ? "Manual hostile designation set" : "Manual hostile designation cleared");
                return true;
            case "IffTestContact":
                if (string.Equals(request.Value, "clear", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var key in Contacts.Where(entry => entry.Value.Simulated).Select(entry => entry.Key).ToArray())
                        Contacts.Remove(key);
                }
                else
                {
                    if (Contacts.Values.Count(contact => contact.Simulated) >= 64) return false;
                    var iff = IffCatalog.Relationships.FirstOrDefault(value => value.Equals(request.Value, StringComparison.OrdinalIgnoreCase)) ?? "Unknown";
                    string key = $"SIM-{++_simulationId}";
                    double fraction = _simulationId % 7 / 10d + .15;
                    var relative = new IffVector(_settings.Range * fraction, 0, -_settings.Range * .25);
                    bool emergency = string.Equals(request.Value, "Emergency", StringComparison.OrdinalIgnoreCase);
                    Contacts[key] = new(key, $"SIMULATED {iff} {key}", null, "Active", iff, "Simulated",
                        emergency ? "77000" : null, emergency, iff == "Hostile", true, null, null, relative,
                        null, null, relative.Length, null, null, now, null, emergency ? "Simulated general emergency" : "Simulated contact");
                }
                return false;
        }
        return false;
    }

    private static void AddEvent(DateTimeOffset time, string contact, string message)
    {
        History.Insert(0, new(time, contact, message));
        if (History.Count > 200) History.RemoveAt(History.Count - 1);
        _dirty = true;
    }

    private static void Open(string key)
    {
        _key = key;
        _dirty = false;
        _scanOffset = 0;
        ScrambleBand.Clear();
        ManualHostileGrids.Clear();
        ManualHostileSession.Clear();
        _defconLevel = 5;
        Contacts.Clear();
        Vessels.Clear();
        Factions.Clear();
        History.Clear();
        _settings = new();
        Factions[1] = new(1, "Republic of Halwyn", "RH", null, "Friendly", true, "");
        try
        {
            string path = PathFor(key);
            if (File.Exists(path) && JsonSerializer.Deserialize<SavedWorld>(File.ReadAllText(path)) is { } saved)
            {
                Factions.Clear();
                var mappedFactions = new HashSet<long>();
                foreach (var faction in saved.Factions ?? [])
                    if (faction is not null && IffCatalog.ValidFaction(faction.Id) &&
                        IffCatalog.Relationships.Contains(faction.Relationship) &&
                        (faction.GameId is not long gameId || mappedFactions.Add(gameId))) Factions[faction.Id] = faction;
                var assigned = new HashSet<int>();
                foreach (var vessel in saved.Vessels ?? [])
                    if (vessel is not null && vessel.Id != Guid.Empty && vessel.AssignedSquawk is not null &&
                        (vessel.GridId is not int grid || assigned.Add(grid))) Vessels[vessel.Id] = vessel;
                History.AddRange((saved.History ?? []).OfType<IffEvent>().Take(200));
                ManualHostileGrids.UnionWith((saved.ManualHostileGrids ?? []).Where(id => id >= 0));
                if (saved.Settings is { } worldSettings)
                    _settings = _settings with { AutoQra = worldSettings.AutoQra, LightGroups = worldSettings.LightGroups,
                        DefconAutoQra = worldSettings.DefconAutoQra };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"IFF registry could not be loaded · {ex.GetType().Name}");
        }
        try
        {
            string path = Path.Combine(DirectoryPath, "preferences.json");
            if (File.Exists(path) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) is { } preferences &&
                double.IsFinite(preferences.Range))
                _settings = _settings with { Range = Math.Clamp(preferences.Range, 250, 20000), Filter = preferences.Filter ?? "All",
                    ShowStaticGrids = preferences.ShowStaticGrids };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"IFF preferences could not be loaded · {ex.GetType().Name}");
        }
    }

    internal static void Flush()
    {
        while (Notices.TryDequeue(out var notice))
            if (notice.Key == _key)
                AddEvent(DateTimeOffset.UtcNow, notice.Contact, notice.Message);
        SaveDirty();
    }

    private static void SaveDirty()
    {
        if (!_dirty || _key is null) return;
        _nextSave = Environment.TickCount64 + 20000;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var data = new SavedWorld(Vessels.Values.ToArray(), Factions.Values.ToArray(),
                new IffSettings(AutoQra: _settings.AutoQra, LightGroups: _settings.LightGroups,
                    DefconAutoQra: _settings.DefconAutoQra), History.ToArray(), ManualHostileGrids.Order().ToArray());
            Save(PathFor(_key), data);
            Save(Path.Combine(DirectoryPath, "preferences.json"), new Preferences(_settings.Range, _settings.Filter, _settings.ShowStaticGrids));
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"IFF registry could not be saved · {ex.GetType().Name}");
        }
    }

    private static void Save<T>(string path, T data)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data));
        File.Move(temporary, path, overwrite: true);
    }

    private static string PathFor(string key) => Path.Combine(DirectoryPath,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
}
