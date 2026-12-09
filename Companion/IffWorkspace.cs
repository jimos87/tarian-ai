namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private static readonly Color IffNavy = Color.FromArgb(11, 25, 34);
    private static readonly Color IffGold = Color.FromArgb(216, 183, 76);
    private static readonly Color IffGreen = Color.FromArgb(138, 203, 160);
    private static readonly Color IffText = Color.FromArgb(224, 231, 235);
    private static readonly Color IffAmber = Color.FromArgb(240, 164, 60);
    private static readonly Color IffRed = Color.FromArgb(217, 75, 75);
    private readonly DataGridView _iffContacts = DataTable("Contact", "IFF", "Track", "Squawk", "Distance", "Advisory");
    private readonly DataGridView _iffVessels = DataTable("Vessel", "Callsign", "Squawk", "Grid", "Service");
    private readonly DataGridView _iffFactions = DataTable("Code", "Faction", "Abbreviation", "Relationship", "Registered");
    private readonly DataGridView _iffEvents = DataTable("Time", "Contact", "Event");
    private readonly DataGridView _iffReference = DataTable("Identifier", "Code", "Meaning");
    private readonly TextBox _iffReferenceSearch = new() { Width = 285, MaxLength = 160, PlaceholderText = "e.g. miner small same faction", AccessibleName = "Search squawk reference" };
    private readonly TextBox _iffContactDetails = Output();
    private readonly TextBox _iffSearch = new() { Width = 215, PlaceholderText = "Name, squawk or faction", AccessibleName = "Search IFF contacts" };
    private readonly TextBox _iffSquawk = new() { Width = 92, MaxLength = 5, PlaceholderText = "00000", AccessibleName = "Squawk code" };
    private readonly TextBox _iffReason = new() { Width = 205, MaxLength = 120, PlaceholderText = "Activation reason", AccessibleName = "QRA activation reason" };
    private readonly ComboBox _iffFilter = IffPicker(["All", "Civilian", "Military", "Simulated"], 95);
    private readonly ComboBox _iffTestState = IffPicker(["Unknown", "Friendly", "Allied", "Neutral", "Hostile"], 100);
    private readonly NumericUpDown _iffRange = new() { Minimum = 250, Maximum = 20000, Increment = 250, Value = 2000, ThousandsSeparator = true, Width = 98, AccessibleName = "Radar display range in metres" };
    private readonly CheckBox _iffAuto = new() { AutoSize = true, Text = "Auto QRA at DEFCON 3" };
    private readonly CheckBox _iffShowStatic = new() { AutoSize = true, Text = "Show static grids" };
    private readonly Label _iffQra = new() { Dock = DockStyle.Top, Height = 39, Padding = new Padding(10, 0, 8, 0), TextAlign = ContentAlignment.MiddleLeft, BackColor = IffNavy, ForeColor = IffText, Font = new Font("Segoe UI Semibold", 15) };
    private readonly Label _iffDiagnostics = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 7, 8, 10), ForeColor = IffText };
    private readonly IffRadar _iffRadar = new() { Dock = DockStyle.Fill, AccessibleName = "Tactical contact plot" };
    private string? _iffSelection;
    private IffContact[] _iffVisible = [];
    private IffFaction[] _iffReferenceFactions = [];
    private int _iffHomeFaction = 1;
    private string? _iffSettingsWorld;
    private bool _iffRefreshing;

    private void AddIffWorkspace()
    {
        var page = Workspace("IFF & Traffic",
            Row(_iffReason, Button("Activate QRA", () => SendIff("QraActivate", _iffReason.Text.Trim())),
                Button("Stand down", () => SendIff("QraStandDown")),
                _iffAuto, Button("Save preferences", SaveIffPreferences)),
            Row(_iffSearch, Caption("Traffic"), _iffFilter, _iffShowStatic, Caption("Plot range (m)"), _iffRange, _iffTestState,
                Button("Add test track", () => SendIff("IffTestContact", _iffTestState.Text)),
                Button("Clear test tracks", () => SendIff("IffTestContact", "clear"))));

        var panels = new WorkspaceTabs { Dock = DockStyle.Fill };
        var traffic = new TabPage("Traffic");
        var contactPanel = new Panel { Dock = DockStyle.Fill };
        var plot = SplitCards(TableCard("TACTICAL PLOT", _iffRadar),
            SplitCards(TableCard("TRACK REGISTER", _iffContacts), TableCard("SELECTED CONTACT", _iffContactDetails), 70), 29);
        var copyTag = Button("Copy grid-name tag", () => CopyIffTag(_iffSquawk.Text));
        var tagHelp = new ToolTip();
        tagHelp.SetToolTip(copyTag, "Add [21301] to the ship’s grid display name.");
        tagHelp.SetToolTip(_iffSquawk, "Enter a five-digit code to decode it or copy its grid-name tag.");
        FormClosed += (_, _) => tagHelp.Dispose();
        contactPanel.Controls.AddRange([plot, Row(_iffSquawk,
            Button("Decode", DecodeIffSquawk), copyTag, Button("Register selected track", () => EditIffVessel(true, true)),
            Button("Mark hostile", () => DesignateHostile(true)), Button("Clear designation", () => DesignateHostile(false)))]);
        traffic.Controls.Add(contactPanel);

        var vessels = new TabPage("Vessel register");
        vessels.Controls.AddRange([TableCard("VESSEL REGISTRATIONS", _iffVessels),
            Row(Button("New registration", () => EditIffVessel(true, false)),
                Button("Edit registration", () => EditIffVessel(false, false)),
                Button("Remove registration", RemoveIffVessel))]);
        var factions = new TabPage("Factions");
        factions.Controls.AddRange([TableCard("FACTION REGISTRY", _iffFactions),
            Row(Button("New faction", () => EditIffFaction(true)), Button("Edit faction", () => EditIffFaction(false)),
                Button("Remove faction", RemoveIffFaction))]);
        var history = new TabPage("History");
        history.Controls.Add(TableCard("CONTACT AND ALERT EVENTS", _iffEvents));
        var reference = new TabPage("Squawk Reference");
        _iffReference.Columns[0].FillWeight = 25;
        _iffReference.Columns[1].FillWeight = 14;
        _iffReference.Columns[2].FillWeight = 61;
        reference.Controls.AddRange([TableCard("SQUAWK CODES AND IDENTIFIERS", _iffReference),
            Row(_iffReferenceSearch, Button("Copy selected squawk", () =>
                CopyIffTag(_iffReference.SelectedRows.Cast<DataGridViewRow>().FirstOrDefault()?.Tag as string)),
                Caption("TTSFF   ·   Type / Size / Faction   ·   Example [21301]"))]);
        var plain = new TextBox { Width = 215, PlaceholderText = "Miner Small Halwyn" };
        var shipName = new TextBox { Width = 175, PlaceholderText = "Ship name (optional)" };
        var result = new TextBox { Width = 220, ReadOnly = true, PlaceholderText = "Generated grid name" };
        reference.Controls.Add(Row(plain, shipName, Button("Generate", () =>
        {
            var matches = IffLookup.Search(plain.Text, _iffReferenceFactions, _iffHomeFaction);
            result.Text = matches.Length == 1 ? IffLookup.GridName(shipName.Text, matches[0].Code) : "";
            _feedback.Text = matches.Length switch
            {
                1 => matches[0].Meaning,
                > 1 => "Multiple matches. Use the full vessel type, size and faction name.",
                _ => "Enter one ship type, one size and one faction."
            };
            return Task.CompletedTask;
        }), result, Button("Copy grid name", () =>
        {
            if (result.TextLength > 0)
            {
                try { Clipboard.SetText(result.Text); _feedback.Text = "Grid name copied."; }
                catch (System.Runtime.InteropServices.ExternalException) { _feedback.Text = "Clipboard busy. Select and copy the grid name manually."; }
            }
            return Task.CompletedTask;
        })));
        plain.TextChanged += (_, _) => result.Clear();
        shipName.TextChanged += (_, _) => result.Clear();
        _iffReferenceSearch.TextChanged += (_, _) => UpdateSquawkReference();
        UpdateSquawkReference();
        panels.TabPages.AddRange([traffic, vessels, factions, reference, history]);
        panels.SelectedIndex = 0;
        var destinations = new FlowLayoutPanel { Dock = DockStyle.Top, BackColor = InstrumentBack, AutoSize = true };
        foreach (TabPage destination in panels.TabPages)
        {
            var tab = NavigationButton(destination.Text, 173, () => panels.SelectedTab = destination);
            tab.Font = new Font("Segoe UI", 9);
            SelectButton(tab, destination == panels.SelectedTab);
            panels.SelectedIndexChanged += (_, _) => SelectButton(tab, destination == panels.SelectedTab);
            destinations.Controls.Add(tab);
        }
        var body = new Panel { Dock = DockStyle.Fill, BackColor = IffNavy };
        body.Controls.AddRange([panels, destinations, _iffDiagnostics, _iffQra]);
        AddWorkspaceBody(page, body);

        _iffContacts.SelectionChanged += (_, _) =>
        {
            if (_iffRefreshing || SelectedIffKey(_iffContacts) is not { } key) return;
            _iffSelection = key;
            ShowIffContact();
        };
        _iffRadar.Selected += id =>
        {
            _iffSelection = id;
            SelectReportRow(_iffContacts, id);
            ShowIffContact();
        };
        _iffSearch.TextChanged += (_, _) => FilterIffContacts();
        _iffFilter.SelectedIndexChanged += (_, _) => FilterIffContacts();
        _iffShowStatic.CheckedChanged += (_, _) => FilterIffContacts();
        _iffRange.ValueChanged += (_, _) => FilterIffContacts();
        UpdateIffWorkspace();
    }

    private void UpdateIffWorkspace()
    {
        var view = _status?.Iff;
        if (view is null)
        {
            _iffSettingsWorld = null;
            _iffSelection = null;
        }
        else if (_iffSettingsWorld != _status?.World)
        {
            _iffSettingsWorld = _status?.World;
            _iffSelection = null;
            _iffRange.Value = (decimal)Math.Clamp(view.Settings.Range, (double)_iffRange.Minimum, (double)_iffRange.Maximum);
            _iffFilter.SelectedIndex = Math.Max(0, _iffFilter.FindStringExact(view.Settings.Filter));
            _iffAuto.Checked = view.Settings.DefconScrambleEnabled;
            _iffShowStatic.Checked = view.Settings.ShowStaticGrids;
        }

        var qra = _status?.Qra;
        var defcon = view?.Defcon ?? DefconStatus.Normal;
        var alertColor = qra?.Active == true || defcon.Level <= 2 ? IffRed : defcon.Level <= 4 ? IffAmber : IffNavy;
        _iffQra.Text = $"DEFCON {defcon.Level}   ·   {(qra?.Active == true ? "QRA ACTIVE" : "QRA STANDING BY")}";
        _iffQra.BackColor = alertColor;
        _iffQra.ForeColor = defcon.Level < 5 || qra?.Active == true ? IffNavy : IffText;
        _connection.ForeColor = alertColor == IffNavy ? Cyan : alertColor;
        if (qra?.Active == true) _connection.Text = "QRA ACTIVE  ·  MILITARY ALERT";
        _iffDiagnostics.Text = qra is null ? "Waiting for IFF and QRA telemetry." :
            (qra.Active ? $"SCRAMBLE ORDER ISSUED  ·  ALL DESIGNATED FLIGHT CREWS REPORT IMMEDIATELY\n{qra.Reason}   |   {qra.Since?.ToLocalTime():HH:mm:ss}\n" : "") +
            $"Audio: {qra.Audio}   |   Emergency lights: {qra.Lights}   |   Displays: {qra.Displays}" +
            (defcon.Track is { } track ? $"\nHostile track: {track} · {defcon.Distance:N0} m · " +
                (defcon.ClosingSpeed is double closing ? $"{closing:+0.0;-0.0;0.0} m/s closing" : "closing rate unavailable") : "");

        KeepIffSelection(_iffVessels, view?.Vessels.Select(v => new ReportRow(v.Id.ToString(), v.Name, v.Callsign,
            v.TransmittedSquawk ?? "—", v.GridId?.ToString() ?? "—", v.Military ? "Military" : "Civilian")) ?? []);
        KeepIffSelection(_iffFactions, view?.Factions.Select(f => new ReportRow(f.Id.ToString(), f.Id.ToString("D2"), f.Name,
            f.Abbreviation, f.Relationship, f.Registered ? "Yes" : "No")) ?? []);
        var referenceFactions = view?.Factions ?? [];
        var ownTrack = view?.Contacts.FirstOrDefault(contact => !contact.Simulated && contact.Distance is <= .01 &&
            contact.Verification == "Verified" && contact.Name == _status?.Departure?.Ship);
        int homeFaction = ownTrack?.GridId is int ownGrid
            ? view?.Vessels.FirstOrDefault(vessel => vessel.GridId == ownGrid)?.Faction ?? 1 : 1;
        if (_iffHomeFaction != homeFaction || !_iffReferenceFactions.SequenceEqual(referenceFactions))
        {
            _iffHomeFaction = homeFaction;
            _iffReferenceFactions = referenceFactions;
            UpdateSquawkReference();
        }
        SetRows(_iffEvents, view?.History.OrderByDescending(e => e.Time).Select(e => new ReportRow(null,
            e.Time.ToLocalTime().ToString("MM-dd HH:mm:ss"), e.Contact, e.Message)) ?? []);
        FilterIffContacts();
    }

    private void UpdateSquawkReference()
    {
        SetRows(_iffReference, IffLookup.Reference(_iffReferenceSearch.Text, _iffReferenceFactions, _iffHomeFaction)
            .Select(row => new ReportRow(row.Kind is "Grid squawk" or "Emergency override" ? row.Code : null,
                row.Kind, row.Code, row.Meaning)));
    }

    private void FilterIffContacts()
    {
        string query = _iffSearch.Text.Trim();
        _iffVisible = (_status?.Iff?.Contacts ?? []).Where(c => (_iffShowStatic.Checked || !c.IsStatic) && MatchesFilter(c) &&
            (query.Length == 0 || new[] { c.Name, c.Squawk, c.Faction, c.Registration, c.Iff }
                .Any(value => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))).ToArray();
        _iffRefreshing = true;
        try
        {
            SetRows(_iffContacts, _iffVisible.Select(c => new ReportRow(c.Id, c.Name, c.Iff.ToUpperInvariant(),
                c.Simulated ? $"TEST · {c.State}" : c.State, c.Squawk ?? "—", c.Distance is double d ? $"{d:N0} m" : "—",
                c.Emergency ? $"EMERGENCY · {c.Advisory}" : c.Advisory ?? "—")));
            if (_iffSelection is not null) SelectReportRow(_iffContacts, _iffSelection);
            foreach (DataGridViewRow row in _iffContacts.Rows)
                if (row.Cells.Count > 1 && row.Cells[1].Value is string state)
                    row.Cells[1].Style.ForeColor = IffColor(state);
        }
        finally { _iffRefreshing = false; }
        ShowIffContact();

        bool MatchesFilter(IffContact c) => _iffFilter.Text switch
        {
            "Military" => c.Military,
            "Civilian" => !c.Military,
            "Simulated" => c.Simulated,
            _ => true
        };
    }

    private void ShowIffContact()
    {
        var contact = _iffVisible.FirstOrDefault(c => c.Id == _iffSelection);
        if (contact is null)
            Set(_iffContactDetails, "Select a contact in the list or on the plot.");
        else
        {
            var vessel = _status?.Iff?.Vessels.FirstOrDefault(v => v.GridId == contact.GridId && contact.GridId is not null);
            Set(_iffContactDetails, string.Join(Environment.NewLine,
                $"{contact.Name}  ·  {(contact.Simulated ? "SIMULATED TEST TRACK" : contact.State)}",
                $"IFF: {contact.Iff}   |   Identity: {contact.Verification}",
                $"Squawk: {contact.Squawk ?? "unavailable"}  {Decode(contact.Squawk)}",
                $"Registration: {contact.Registration ?? "unavailable"}   |   Grid: {contact.GridId?.ToString() ?? "unavailable"}",
                $"Callsign: {Missing(contact.Callsign ?? vessel?.Callsign)}   |   Flight: {Missing(contact.Flight ?? vessel?.Flight)}",
                $"Faction: {contact.Faction ?? "unavailable"}   |   Game faction ID: {contact.GameFactionId?.ToString() ?? "unavailable"}",
                $"Owner ID: {contact.OwnerId?.ToString() ?? "unavailable"}   |   Condition: {contact.Condition ?? "unavailable"}",
                $"Position: {Vector(contact.Position, "m")}   |   Offset: {Vector(contact.Relative, "m")}",
                $"Velocity: {Vector(contact.Velocity, "m/s")}   |   Relative: {Vector(contact.RelativeVelocity, "m/s")}",
                $"Heading: {(contact.Heading is double heading ? $"{heading:0}°" : "unavailable")}   |   Last seen: {contact.Seen.ToLocalTime():HH:mm:ss}",
                contact.Emergency ? $"EMERGENCY · {contact.Advisory}" : contact.Advisory ?? ""));
        }
        _iffRadar.UpdateTracks(_iffVisible, (double)_iffRange.Value, _iffSelection,
            _status?.Iff?.Vessels.Where(v => v.GridId is not null && !string.IsNullOrWhiteSpace(v.Callsign))
                .GroupBy(v => v.GridId!.Value).ToDictionary(v => v.Key, v => v.First().Callsign) ?? []);

        static string Missing(string? value) => string.IsNullOrWhiteSpace(value) ? "unavailable" : value;
        static string Decode(string? code) => code is null ? "" : IffCatalog.Decode(code);
        static string Vector(IffVector? value, string unit) => value is null ? "unavailable" : $"{value.X:N0}, {value.Y:N0}, {value.Z:N0} {unit}";
    }

    private Task DecodeIffSquawk()
    {
        string code = _iffSquawk.Text.Trim();
        _feedback.Text = ValidIffTag(code)
            ? $"{IffCatalog.Decode(code)}   |   Spoken: {IffCatalog.Digits(code)}"
            : IffCatalog.Decode(code);
        return Task.CompletedTask;
    }

    private Task CopyIffTag(string? value)
    {
        string code = value?.Trim() ?? "";
        if (!ValidIffTag(code))
        {
            _feedback.Text = "Enter a valid five-digit squawk.";
            return Task.CompletedTask;
        }
        string tag = $"[{code}]";
        try
        {
            Clipboard.SetText(tag);
            _feedback.Text = $"Copied {tag}. Add it to the ship’s grid name.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _feedback.Text = $"Clipboard unavailable. Use {tag} in the ship’s grid name.";
        }
        return Task.CompletedTask;
    }

    private static bool ValidIffTag(string code) =>
        IffCatalog.TryDecode(code, out _, out _, out _) || IffCatalog.Emergencies.ContainsKey(code);

    private Task SaveIffPreferences() => SendIff("IffSettings", settings:
        (_status?.Iff?.Settings ?? new()) with
        { DefconAutoQra = _iffAuto.Checked, Filter = _iffFilter.Text, Range = (double)_iffRange.Value, ShowStaticGrids = _iffShowStatic.Checked });

    private Task DesignateHostile(bool mark)
    {
        string? id = SelectedIffKey(_iffContacts) ?? _iffSelection;
        var contact = _iffVisible.FirstOrDefault(item => item.Id == id);
        if (contact is null || contact.Simulated || (mark ? contact.State != "Active" || contact.Distance is not > .01 : !contact.ManualHostile))
        {
            _feedback.Text = mark ? "Select an active live contact other than your own grid." : "Select a manually designated hostile contact.";
            return Task.CompletedTask;
        }
        return SendIff(mark ? "IffMarkHostile" : "IffClearHostile", contact.Id);
    }

    private async Task SendIff(string action, string? value = null, IffVessel? vessel = null,
        IffFaction? faction = null, IffSettings? settings = null)
    {
        if (_commandPending) { _feedback.Text = "Waiting for the previous command."; return; }
        if (_status?.World is not { } world) { _feedback.Text = "Connect to a saved game first."; return; }
        _commandPending = true;
        try { await SendRequest(new(action, world, Value: value, Vessel: vessel, Faction: faction, IffSettings: settings)); }
        finally { _commandPending = false; }
    }

    private static string? SelectedIffKey(DataGridView table) => table.SelectedRows.Count == 1 ? table.SelectedRows[0].Tag as string : null;
    private static void KeepIffSelection(DataGridView table, IEnumerable<ReportRow> rows)
    {
        string? selected = SelectedIffKey(table);
        SetRows(table, rows);
        if (selected is not null) SelectReportRow(table, selected);
    }

    private static ComboBox IffPicker(IEnumerable<string> items, int width = 230)
    {
        var picker = new ComboBox { Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
        picker.Items.AddRange(items.Cast<object>().ToArray());
        if (picker.Items.Count > 0) picker.SelectedIndex = 0;
        return picker;
    }

    private static Color IffColor(string state) => state.ToUpperInvariant() switch
    {
        "FRIENDLY" => IffGreen,
        "ALLIED" => Color.FromArgb(100, 169, 245),
        "NEUTRAL" => IffText,
        "HOSTILE" => IffRed,
        _ => IffAmber
    };

    private async Task EditIffVessel(bool create, bool useContact)
    {
        if (_status?.Iff is not { } iff) { _feedback.Text = "Waiting for the vessel registry service."; return; }
        var selected = _iffVisible.FirstOrDefault(c => c.Id == _iffSelection);
        if (useContact && selected is not { GridId: not null, Simulated: false })
        {
            _feedback.Text = "Select a detected track with a persistent grid ID.";
            return;
        }
        var existing = useContact ? iff.Vessels.FirstOrDefault(v => v.GridId == selected!.GridId) :
            create ? null : iff.Vessels.FirstOrDefault(v => v.Id.ToString() == SelectedIffKey(_iffVessels));
        if (!create && existing is null) { _feedback.Text = "Select a registration to edit."; return; }
        var record = existing ?? new IffVessel(Guid.NewGuid(), useContact ? selected!.Name : "", 0, 0, 0,
            useContact ? selected!.GridId : null, "", "", false, null, null, DateTimeOffset.UtcNow, "");
        var name = IffField(record.Name, 88);
        var type = IffChoices(IffCatalog.Types.Select(entry => (entry.Key, entry.Value)), record.Type);
        var size = IffChoices(IffCatalog.Sizes.Where(entry => entry.Key != 8).Select(entry => (entry.Key, entry.Value)), record.Size);
        var faction = IffChoices(Enumerable.Range(0, 100).Where(id => id is < 80 or 99 || id == record.Faction)
            .Select(id => (id, iff.Factions.FirstOrDefault(f => f.Id == id)?.Name ??
                (id switch { 0 => "Unregistered", 99 => "Unknown", _ => "Unassigned" }))), record.Faction);
        var grid = IffField(record.GridId?.ToString(), 10);
        var flight = IffField(record.Flight, 32);
        var callsign = IffField(record.Callsign, 48);
        var military = new CheckBox { Text = "Military designation", Checked = record.Military, AutoSize = true };
        var declared = IffField(record.Declared, 5);
        var emergency = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        emergency.Items.Add(new Choice("", "None"));
        foreach (var entry in IffCatalog.Emergencies.OrderBy(e => e.Key))
            emergency.Items.Add(new Choice(entry.Key, $"{entry.Key} · {entry.Value}"));
        emergency.SelectedIndex = 0;
        if (record.Emergency is { } emergencyCode) Pick(emergency, emergencyCode);
        var notes = IffField(record.Notes, 400);
        var squawk = new Label { AutoSize = true, ForeColor = IffGold };
        var generated = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        generated.Controls.AddRange([squawk, Button("Copy tag", () => CopyIffTag(IffCatalog.Build(Code(type), Code(size), Code(faction))))]);
        type.SelectedIndexChanged += (_, _) => Preview();
        size.SelectedIndexChanged += (_, _) => Preview();
        faction.SelectedIndexChanged += (_, _) => Preview();
        emergency.SelectedIndexChanged += (_, _) => Preview();
        declared.TextChanged += (_, _) => Preview();
        Preview();

        IffVessel? result = null;
        bool accepted = IffEditor(existing is null ? "Register vessel" : "Edit vessel registration",
            [("Vessel name", name), ("Grid ID (optional)", grid), ("Type", type), ("Size", size), ("Faction code", faction),
             ("Assigned / active squawk", generated), ("Flight number", flight), ("Operational callsign", callsign),
             ("Declared squawk (optional)", declared), ("Service", military), ("Emergency override", emergency), ("Operational notes", notes)], () =>
            {
                if (string.IsNullOrWhiteSpace(name.Text)) return "Enter the vessel name.";
                int? gridNumber = null;
                if (!string.IsNullOrWhiteSpace(grid.Text))
                {
                    if (!int.TryParse(grid.Text, out int parsed) || parsed < 0) return "Enter a valid persistent grid ID.";
                    gridNumber = parsed;
                }
                int t = Code(type), s = Code(size), f = Code(faction);
                if (IffCatalog.Build(t, s, f) is null) return "This classification is invalid or reserved for an emergency.";
                if (Optional(declared.Text) is { } declaredCode && !IffCatalog.TryDecode(declaredCode, out _, out _, out _))
                    return "The declared squawk must be a valid non-emergency five-digit code.";
                result = record with { Name = name.Text.Trim(), GridId = gridNumber, Type = t, Size = s, Faction = f,
                    Flight = flight.Text.Trim(), Callsign = callsign.Text.Trim(), Military = military.Checked,
                    Declared = Optional(declared.Text), Emergency = Optional((emergency.SelectedItem as Choice)?.Id), Notes = notes.Text.Trim() };
                return null;
            });
        if (accepted && result is not null) await SendIff("IffSaveVessel", vessel: result);

        void Preview()
        {
            string? normal = IffCatalog.Build(Code(type), Code(size), Code(faction));
            string? transmitted = Optional((emergency.SelectedItem as Choice)?.Id) ?? Optional(declared.Text) ?? normal;
            squawk.Text = normal is null ? "Invalid or emergency-reserved combination" :
                $"{normal}  /  {transmitted}";
        }
    }

    private async Task EditIffFaction(bool create)
    {
        if (_status?.Iff is not { } iff) { _feedback.Text = "Waiting for the faction registry service."; return; }
        var existing = create ? null : iff.Factions.FirstOrDefault(f => f.Id.ToString() == SelectedIffKey(_iffFactions));
        if (!create && existing is null) { _feedback.Text = "Select a faction to edit."; return; }
        int next = Enumerable.Range(2, 78).FirstOrDefault(id => iff.Factions.All(f => f.Id != id), 2);
        var record = existing ?? new IffFaction(next, "", "", null, "Neutral", true, "");
        var id = IffField(record.Id.ToString("D2"), 2);
        id.ReadOnly = existing is not null;
        var name = IffField(record.Name, 88);
        var abbreviation = IffField(record.Abbreviation, 12);
        var game = IffField(record.GameId?.ToString(), 20);
        var relationship = IffPicker(["Friendly", "Allied", "Neutral", "Unknown", "Hostile"]);
        relationship.SelectedIndex = Math.Max(0, relationship.FindStringExact(record.Relationship));
        var registered = new CheckBox { Text = "Registered", Checked = record.Registered, AutoSize = true };
        var notes = IffField(record.Notes, 400);
        IffFaction? result = null;
        bool accepted = IffEditor(existing is null ? "Register faction" : "Edit faction",
            [("Faction code", id), ("Name", name), ("Abbreviation", abbreviation), ("In-game faction ID", game),
             ("Diplomatic relationship", relationship), ("Status", registered), ("Notes", notes)], () =>
            {
                if (!int.TryParse(id.Text, out int number) || number < 1 || number > 79)
                    return "Faction codes 01–79 are registrable.";
                if (create && iff.Factions.Any(f => f.Id == number)) return "This code is already registered.";
                if (string.IsNullOrWhiteSpace(name.Text)) return "Enter the faction name.";
                long? gameId = null;
                if (!string.IsNullOrWhiteSpace(game.Text))
                {
                    if (!long.TryParse(game.Text, out long parsed) || parsed == 0) return "Enter a valid in-game faction ID.";
                    gameId = parsed;
                }
                result = record with { Id = number, Name = name.Text.Trim(), Abbreviation = abbreviation.Text.Trim(),
                    GameId = gameId, Relationship = relationship.Text, Registered = registered.Checked, Notes = notes.Text.Trim() };
                return null;
            });
        if (accepted && result is not null) await SendIff("IffSaveFaction", faction: result);
    }

    private async Task RemoveIffVessel()
    {
        if (SelectedIffKey(_iffVessels) is not { } id) { _feedback.Text = "Select a registration to remove."; return; }
        if (MessageBox.Show(this, "Remove this vessel registration?", "Vessel register", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK) await SendIff("IffRemoveVessel", id);
    }

    private async Task RemoveIffFaction()
    {
        if (SelectedIffKey(_iffFactions) is not { } id) { _feedback.Text = "Select a faction to remove."; return; }
        if (MessageBox.Show(this, "Remove this faction registry entry?", "Faction registry", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK) await SendIff("IffRemoveFaction", id);
    }

    private bool IffEditor(string title, (string Label, Control Input)[] fields, Func<string?> validate)
    {
        using var dialog = new Form
        {
            Text = title, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(640, fields.Length * 39 + 103), MinimizeBox = false, MaximizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font
        };
        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12) };
        var form = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 239));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < fields.Length; i++)
        {
            var (label, input) = fields[i];
            form.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            form.Controls.Add(new Label { Text = label, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, i);
            input.AccessibleName = label;
            input.Dock = DockStyle.Fill;
            form.Controls.Add(input, 1, i);
        }
        var status = new Label { Dock = DockStyle.Bottom, Height = 28, ForeColor = IffAmber, Padding = new Padding(10, 0, 0, 0) };
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            if (validate() is { } issue) { status.Text = issue; return; }
            dialog.DialogResult = DialogResult.OK;
        };
        var buttons = Row(save, cancel);
        buttons.Dock = DockStyle.Bottom;
        buttons.Padding = new Padding(10, 4, 0, 6);
        body.Controls.Add(form);
        dialog.Controls.AddRange([body, status, buttons]);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        ApplyTheme(dialog);
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    private static ComboBox IffChoices(IEnumerable<(int Code, string Label)> values, int selected)
    {
        var picker = IffPicker([]);
        foreach (var (code, label) in values.OrderBy(v => v.Code)) picker.Items.Add(new Choice(code.ToString(), $"{code:D2} · {label}"));
        if (picker.Items.Count > 0) picker.SelectedIndex = 0;
        Pick(picker, selected.ToString());
        return picker;
    }

    private static int Code(ComboBox picker) => int.TryParse((picker.SelectedItem as Choice)?.Id, out int code) ? code : -1;
    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static TextBox IffField(string? value, int length) => new() { Text = value ?? "", MaxLength = length };

    private sealed class IffRadar : Control
    {
        private IffContact[] _contacts = [];
        private Dictionary<int, string> _callsigns = [];
        private string? _selected;
        private double _range = 2000;
        private readonly List<(string Id, PointF Point)> _markers = [];
        public event Action<string>? Selected;

        public IffRadar()
        {
            DoubleBuffered = true;
            BackColor = InstrumentBack;
            ResizeRedraw = true;
        }

        public void UpdateTracks(IffContact[] contacts, double range, string? selected, Dictionary<int, string> callsigns)
        {
            _contacts = contacts;
            _range = range;
            _selected = selected;
            _callsigns = callsigns;
            _markers.Clear();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            _markers.Clear();
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float radius = Math.Min(Width - 32, Height - 68) / 2f;
            if (radius < 24) return;
            var center = new PointF(Width / 2f, (Height + 6) / 2f);
            using var grid = new Pen(BrassEdge);
            using var labels = new SolidBrush(IffText);
            for (int i = 1; i <= 3; i++)
            {
                float ring = radius * i / 3;
                g.DrawEllipse(grid, center.X - ring, center.Y - ring, ring * 2, ring * 2);
            }
            for (int i = 0; i < 24; i++)
            {
                double angle = Math.PI * i / 12;
                float inner = radius - (i % 6 == 0 ? 9 : 4);
                g.DrawLine(grid, center.X + (float)Math.Sin(angle) * inner, center.Y + (float)Math.Cos(angle) * inner,
                    center.X + (float)Math.Sin(angle) * radius, center.Y + (float)Math.Cos(angle) * radius);
            }
            using var axis = new Pen(BrassEdge) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            g.DrawLine(axis, center.X - radius, center.Y, center.X + radius, center.Y);
            g.DrawLine(axis, center.X, center.Y - radius, center.X, center.Y + radius);
            g.FillEllipse(labels, center.X - 3, center.Y - 3, 6, 6);
            g.DrawString($"Range {_range:N0} m · World X/Z", Font, labels, 5, Height - 26);

            foreach (var c in _contacts.Where(c => !c.State.Equals("Lost", StringComparison.OrdinalIgnoreCase) && c.Relative is not null)
                .OrderBy(c => c.Id == _selected))
            {
                var position = c.Relative!;
                double distance = c.Distance ?? Math.Sqrt(position.X * position.X + position.Y * position.Y + position.Z * position.Z);
                if (!double.IsFinite(distance) || distance > _range) continue;
                var point = new PointF(center.X + (float)(position.X * radius / _range), center.Y + (float)(position.Z * radius / _range));
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) continue;
                _markers.Add((c.Id, point));
                Color color = IffColor(c.Iff);
                using var pen = new Pen(color, 2);
                using var fill = new SolidBrush(c.State.Equals("Stale", StringComparison.OrdinalIgnoreCase) ? Color.FromArgb(140, color) : color);
                if (c.Simulated) g.DrawRectangle(pen, point.X - 5, point.Y - 5, 10, 10);
                else g.FillEllipse(fill, point.X - 4, point.Y - 4, 8, 8);
                if (c.Id == _selected || c.Emergency)
                {
                    using var ring = new Pen(c.Emergency ? IffRed : IffGold, 2);
                    g.DrawEllipse(ring, point.X - 9, point.Y - 9, 18, 18);
                }
                string name = c.GridId is int id ? _callsigns.GetValueOrDefault(id, c.Name) : c.Name;
                if (c.Simulated) name = $"TEST · {name}";
                if (c.Emergency) name = $"! {name}";
                int left = (int)Math.Clamp(point.X + 10, 0, Math.Max(0, Width - 50));
                TextRenderer.DrawText(g, name, Font, new Rectangle(left, (int)point.Y - 10, Width - left, 22), color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (_markers.Count == 0) g.DrawString("No positional tracks in view", Font, labels, 8, 8);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            string? closest = null;
            float bestDistanceSquared = 144;
            foreach (var (id, point) in _markers)
            {
                float dx = point.X - e.X, dy = point.Y - e.Y;
                float distanceSquared = dx * dx + dy * dy;
                if (distanceSquared > bestDistanceSquared) continue;
                closest = id;
                bestDistanceSquared = distanceSquared;
            }
            if (closest is not null) Selected?.Invoke(closest);
        }
    }
}
