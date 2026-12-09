using System.Text.Json;
using SE2TARIAN.Game;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private static readonly Color Ink = Color.FromArgb(7, 17, 22), PanelBlue = Color.FromArgb(20, 37, 45),
        Edge = Color.FromArgb(72, 87, 83), White = Color.FromArgb(224, 231, 235),
        Muted = Color.FromArgb(168, 184, 182), Cyan = Color.FromArgb(138, 203, 160), Amber = Color.FromArgb(255, 181, 71),
        Gold = Color.FromArgb(216, 183, 76), Chassis = Color.FromArgb(11, 25, 34);
    private readonly FlowLayoutPanel _nav = new() { Width = 183, Dock = DockStyle.Left, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly FlowLayoutPanel _sections = new() { Dock = DockStyle.Top, Height = 43, WrapContents = false };
    private readonly FlowLayoutPanel _terminalKeys = new() { Dock = DockStyle.Right, Width = 330, WrapContents = false };
    private readonly TerminalLamp _terminalConnection = new() { Dock = DockStyle.Left, Width = 18, ForeColor = Muted };
    private readonly Dictionary<Keys, Action> _terminalShortcuts = [];
    private readonly Label _shipTitle = new() { Dock = DockStyle.Bottom, Height = 36, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label[] _metrics = new Label[4];
    private readonly FlowLayoutPanel _draftFields = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false };
    private readonly TextBox _draftName = new() { Text = "Untitled ship", MaxLength = 64, Width = 175 };
    private readonly NumericUpDown _dryMass = new() { DecimalPlaces = 3, Minimum = 0, Maximum = 1000000, Width = 95 };
    private readonly NumericUpDown _gravity = new() { Value = 9.81m, DecimalPlaces = 2, Minimum = 0, Maximum = 100, Width = 70 };
    private readonly NumericUpDown _requestedLift = new() { Value = 1.5m, DecimalPlaces = 2, Minimum = 1, Maximum = 100, Width = 70 };
    private readonly NumericUpDown _requestedAcceleration = new() { Value = 2, DecimalPlaces = 1, Minimum = 0, Maximum = 100, Width = 70 };
    private readonly ListBox _partList = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _partSearch = new() { PlaceholderText = "Search parts, categories and stat names", Width = 330 };
    private readonly DataGridView _partDetails = DataTable("Definition", "Stat", "Value");
    private readonly Label _catalogStatus = new() { AutoSize = true, Padding = new Padding(8) };
    private readonly ComboBox _axis = Picker(), _containerSizes = Picker();
    private readonly Dictionary<(PartsCatalog.Part Part, string Direction), int> _draftParts = [];
    private readonly NumericUpDown _powerTarget = EquipmentInput(), _batteryMinutes = EquipmentInput(), _fuelLitres = EquipmentInput();
    private bool _showEquipment;
    private static NumericUpDown EquipmentInput() => new() { Maximum = 1000000000, Width = 93, ThousandsSeparator = true };
    private readonly ComboBox _sizingThruster = Picker();
    private readonly DataGridView _sizing = DataTable("Equipment or target", "Sizing result");
    private PartsCatalog? _catalog;
    private string? _content;
    private bool _draft, _scanning;

    private sealed class WorkspaceTabs : TabControl
    {
        public WorkspaceTabs()
        {
            Appearance = TabAppearance.FlatButtons;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(1, 1);
            Multiline = true;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x1328 && !DesignMode)
            {
                message.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref message);
        }
    }

    private void InitializeShell()
    {
        BackColor = Chassis;
        Padding = new Padding(7);
        _nav.Padding = new Padding(8, 8, 0, 0);
        _nav.Width = 218;
        _nav.BackColor = InstrumentBack;
        _sections.Padding = new Padding(3, 1, 0, 0);
        _sections.BackColor = InstrumentBack;
        var masthead = new InstrumentPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(11, 4, 11, 4), BackColor = InstrumentBack };
        var brand = new Label
        {
            Text = "REPUBLIC SYSTEMS", Dock = DockStyle.Left, Width = 323,
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Bahnschrift", 15, FontStyle.Bold), ForeColor = Gold,
            BackColor = Color.Transparent, UseCompatibleTextRendering = true
        };
        var footer = new InstrumentPanel { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(8, 4, 6, 4), BackColor = InstrumentBack };
        _terminalConnection.BackColor = InstrumentBack;
        _connection.Dock = DockStyle.Fill;
        _connection.TextAlign = ContentAlignment.MiddleLeft;
        _connection.AutoEllipsis = true;
        _connection.ForeColor = Muted;
        _connection.Font = new Font("Consolas", 10);
        _connection.BackColor = Color.Transparent;
        _feedback.ForeColor = Muted;
        _feedback.TextAlign = ContentAlignment.MiddleLeft;
        _feedback.Padding = new Padding(11, 0, 0, 0);
        _feedback.AutoEllipsis = true;
        var emblem = new PictureBox { Image = StartupBrand.LoadEmblem(), Dock = DockStyle.Left, Width = 50,
            SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Tarian RP emblem", BackColor = Color.Transparent };
        FormClosed += (_, _) => emblem.Image?.Dispose();
        var designation = new Label
        {
            Text = "TARIAN OPERATIONS TERMINAL", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Muted, Font = new Font("Consolas", 10), AutoEllipsis = true
        };
        masthead.Controls.AddRange([designation, brand, emblem]);
        footer.Controls.AddRange([_connection, _terminalConnection, _terminalKeys]);
        var enclosure = new InstrumentPanel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Ink };
        enclosure.Controls.AddRange([_tabs, _nav, _feedback, footer, _sections, masthead]);
        Controls.Add(enclosure);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_terminalShortcuts.TryGetValue(keyData, out Action? shortcut)) return base.ProcessCmdKey(ref msg, keyData);
        shortcut();
        return true;
    }

    private void UpdateNavigation()
    {
        string[] sectionOrder = ["STAT", "DATA", "MAP", "COLONY", "WALLET"];
        var pagesBySection = _tabs.TabPages.Cast<TabPage>().ToLookup(page => WorkspaceSection(page.Text));
        var sectionButtons = new Dictionary<string, Button>();
        var workspaceButtons = new Dictionary<TabPage, Button>();
        var lastPage = new Dictionary<string, TabPage>();
        for (int i = 0; i < sectionOrder.Length; i++)
        {
            string section = sectionOrder[i];
            if (!pagesBySection.Contains(section)) continue;
            Action activate = () => _tabs.SelectedTab = lastPage.GetValueOrDefault(section) ?? pagesBySection[section].First();
            var button = NavigationButton(section, 108, activate);
            button.Font = new Font("Consolas", 11, FontStyle.Bold);
            sectionButtons.Add(section, button);
            _sections.Controls.Add(button);
            string key = $"F{i + 1}";
            var switchKey = NavigationButton(key, 58, activate);
            switchKey.Height = 28;
            switchKey.AccessibleName = $"{key}: {section}";
            switchKey.Font = new Font("Consolas", 10, FontStyle.Bold);
            switchKey.ForeColor = Gold;
            switchKey.BackColor = Chassis;
            _terminalKeys.Controls.Add(switchKey);
            _terminalShortcuts.Add(Keys.F1 + i, activate);
        }
        foreach (TabPage page in _tabs.TabPages)
        {
            var button = NavigationButton(page.Text, 193, () => _tabs.SelectedTab = page);
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Padding = new Padding(10, 2, 5, 2);
            button.Font = new Font("Segoe UI", 9);
            button.UseMnemonic = false;
            workspaceButtons.Add(page, button);
            _nav.Controls.Add(button);
        }
        _tabs.SelectedIndexChanged += (_, _) => Highlight();
        Highlight();
        void Highlight()
        {
            if (_tabs.SelectedTab is not TabPage selected) return;
            string activeSection = WorkspaceSection(selected.Text);
            lastPage[activeSection] = selected;
            foreach (var item in sectionButtons)
                SelectButton(item.Value, item.Key == activeSection);
            _nav.SuspendLayout();
            foreach (var item in workspaceButtons)
            {
                item.Value.Visible = WorkspaceSection(item.Key.Text) == activeSection;
                SelectButton(item.Value, ReferenceEquals(item.Key, selected));
            }
            _nav.ResumeLayout();
        }
    }

    private static string WorkspaceSection(string page) => page switch
    {
        "Operations Desk" or "Faction & Character" or "Tarian Flight Ops" => "STAT",
        "IFF & Traffic" or "Base management" => "MAP",
        "Colony" => "COLONY",
        "Wallet" => "WALLET",
        _ => "DATA"
    };

    private static Button NavigationButton(string label, int width, Action activate)
    {
        var button = Button(label, () => { activate(); return Task.CompletedTask; });
        button.Size = new Size(width, 36);
        button.AutoSize = false;
        button.UseCompatibleTextRendering = true;
        ApplyTheme(button);
        return button;
    }

    private static void SelectButton(Button button, bool selected)
    {
        button.ForeColor = selected ? Ink : White;
        button.BackColor = selected ? Gold : InstrumentBack;
        button.FlatAppearance.MouseOverBackColor = selected ? Amber : PanelBlue;
        button.FlatAppearance.BorderColor = selected ? Gold : BrassEdge;
    }

    private void AddBuildPage(Button refresh, Control cargoInput)
    {
        var page = Workspace("Build Helper", Row(_ships, Button("Name target", () => RenameBuild(_ships)),
            Button("+ New ship", () => { StartDraft(); return Task.CompletedTask; }), refresh));
        page.Enter += (_, _) => UpdateBuild();
        _ships.SelectionChangeCommitted += (_, _) => UpdateBuild();
        _draftFields.Controls.AddRange([Caption("Design"), _draftName, Caption("Gravity m/s²"), _gravity,
            Caption("Lift TWR"), _requestedLift, Caption("Forward m/s²"), _requestedAcceleration, Caption("Dry mass (t)"), _dryMass,
            Button("Browse parts", () => { _tabs.SelectedTab = _tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Encyclopedia"); return Task.CompletedTask; })]);
        _draftFields.Controls.AddRange([Caption("Electrical load (kW)"), _powerTarget, Caption("Battery reserve (min)"),
            _batteryMinutes, Caption("Hydrogen reserve (L)"), _fuelLitres,
            Button("View live scan", () => { _draft = false; _draftFields.Visible = false; Apply(); return Task.CompletedTask; }),
            Button("Use scanned conditions", () => { LoadScannedConditions(showResult: true); return Task.CompletedTask; }),
            Button("Generate design", () => { _showEquipment = true; UpdateBuild(); return Task.CompletedTask; })]);
        foreach (var input in new[] { _powerTarget, _batteryMinutes, _fuelLitres })
            input.ValueChanged += (_, _) => UpdateBuild();
        _draftName.TextChanged += (_, _) => UpdateBuild();
        foreach (var input in new[] { _gravity, _requestedLift, _requestedAcceleration, _dryMass })
            input.ValueChanged += (_, _) => UpdateBuild();
        var metrics = new TableLayoutPanel { Dock = DockStyle.Top, Height = 125, ColumnCount = 4, RowCount = 1 };
        string[] labels = ["LOADED MASS", "LIFT", "FORWARD", "POWER RESERVE"];
        for (int i = 0; i < labels.Length; i++)
        {
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            var tile = Card(labels[i]);
            _metrics[i] = new Label { Text = "—", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI Semibold", 23), ForeColor = Cyan };
            tile.Controls.Add(_metrics[i]);
            _metrics[i].BringToFront();
            metrics.Controls.Add(tile, i, 0);
        }
        var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        var sizing = Card("THRUSTER SIZING");
        _sizingThruster.Dock = DockStyle.Top;
        _sizingThruster.SelectionChangeCommitted += (_, _) => UpdateBuild();
        sizing.Controls.Add(_sizingThruster);
        sizing.Controls.Add(_shipTitle);
        sizing.Controls.Add(_sizing);
        _sizing.BringToFront();
        var cargo = Card("CARGO MANIFEST");
        var cargoLayout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
        cargoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cargoLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 37));
        cargoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cargoLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 63));
        cargoLayout.Controls.Add(cargoInput);
        cargoLayout.Controls.Add(_cargo);
        cargoLayout.Controls.Add(Row(Caption("Container size"), _containerSizes));
        _containerSizes.SelectionChangeCommitted += (_, _) => UpdateBuild();
        cargoLayout.Controls.Add(_build);
        cargo.Controls.Add(cargoLayout);
        cargoLayout.BringToFront();
        columns.Controls.Add(sizing, 0, 0);
        columns.Controls.Add(cargo, 1, 0);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.AddRange([columns, metrics, _draftFields]);
        AddWorkspaceBody(page, body);
    }

    

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(4, 6, 4, 4) };

    private static Panel Card(string title)
    {
        var card = new InstrumentPanel { Dock = DockStyle.Fill, Padding = new Padding(11, 7, 11, 9), Margin = new Padding(4), BackColor = InstrumentBack };
        var heading = Caption(title);
        heading.Dock = DockStyle.Top;
        heading.ForeColor = Gold;
        heading.Font = new Font("Consolas", 10, FontStyle.Bold);
        card.Controls.Add(heading);
        return card;
    }

    private void UpdateMetrics(double? mass, double? ratio, double? speed, double? power)
    {
        if (_metrics[0] is null) return;
        _metrics[0].Text = mass is double kg ? $"{kg / 1000:N2} t" : "—";
        _metrics[1].Text = ratio is double twr ? $"{twr:N2} TWR" : "—";
        _metrics[2].Text = speed is double acceleration ? $"{acceleration:N2} m/s²" : "—";
        _metrics[3].Text = power is double spare ? $"{spare:N1} kW" : "—";
    }

    private void StartDraft()
    {
        if (_draftParts.Count > 0 && MessageBox.Show(this, "Replace the current draft?", "New ship",
            MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _draftParts.Clear();
        _showEquipment = false;
        _powerTarget.Value = _batteryMinutes.Value = _fuelLitres.Value = 0;
        _draft = true;
        _draftFields.Visible = true;
        _draftName.Text = "Untitled ship";
        _dryMass.Value = 0;
        _loads.Clear();
        LoadScannedConditions(showResult: false);
        UpdateCargo();
        Apply();
        _draftName.Focus();
        _draftName.SelectAll();
    }

    private ShipCargoPlanning.Cargo[] AvailableCargo()
    {
        var live = _status?.Cargo ?? [];
        var offline = _catalog?.Parts.Where(part => part.Root.Type == "ItemDefinition" && part.Mass is > 0 &&
                Guid.TryParse(part.Root.Id, out _))
            .Select(part => new ShipCargoPlanning.Cargo(Guid.Parse(part.Root.Id), part.Name, part.Mass!.Value,
                0, part.Root.Value("Flags").Contains("Stackable"), part.Root.Value("Flags").Contains("Divisible"),
                part.Root.Value("Type").Split(',', StringSplitOptions.TrimEntries).Contains("Ore", StringComparer.OrdinalIgnoreCase))) ?? [];
        return live.Concat(offline).DistinctBy(item => item.Id).OrderBy(item => item.Name).ToArray();
    }

    private string CargoSummary(double kg)
    {
        string mass = $"Cargo {kg / 1000:N3} t";
        if (_catalog is null || _loads.Count == 0) return mass;
        double cubicMetres = 0;
        foreach (var (item, units) in _loads.Values)
        {
            var authored = _catalog.Parts.FirstOrDefault(part => part.Root.Id == item.Id.ToString());
            if (authored?.Volume is not double volume) return mass;
            cubicMetres += volume * units;
        }
        return $"{mass} · Listed item volume {cubicMetres * 1000:N0} L";
    }

    private static (double Draw, double Generation)? ReadPower(string power)
    {
        const string format = @"Rated draw (.+?) kW\s+· generation (.+?) kW";
        var values = System.Text.RegularExpressions.Regex.Match(power, format);
        return values.Success && double.TryParse(values.Groups[1].Value, out double draw) &&
            double.TryParse(values.Groups[2].Value, out double generation) &&
            double.IsFinite(draw) && double.IsFinite(generation) ? (draw, generation) : null;
    }

    private static double? ReadPowerReserve(string power) =>
        ReadPower(power) is { } ratings ? ratings.Generation - ratings.Draw : null;

    private void LoadScannedConditions(bool showResult)
    {
        if (SelectedVessel() is not { } ship)
        {
            if (showResult) _feedback.Text = "Scan and select the source ship or hologram first.";
            return;
        }
        var imported = new List<string>();
        if (ship.DryKg > 0 && ship.DryKg / 1000 <= (double)_dryMass.Maximum)
        {
            _dryMass.Value = Math.Round((decimal)ship.DryKg / 1000, _dryMass.DecimalPlaces);
            imported.Add("dry mass");
        }
        double? gravity = ship.DetectedGravity;
        if (gravity is >= 0 && gravity <= (double)_gravity.Maximum)
        {
            _gravity.Value = Math.Round((decimal)gravity.Value, _gravity.DecimalPlaces);
            imported.Add("local gravity");
        }
        double? draw = ship.RatedDrawKw ?? ReadPower(ship.Power)?.Draw;
        if (draw is >= 0 && draw <= (double)_powerTarget.Maximum)
        {
            _powerTarget.Value = (decimal)Math.Ceiling(draw.Value);
            imported.Add("rated electrical load");
        }
        if (showResult)
            _feedback.Text = imported.Count == 0 ? "This scan has no usable readings." :
                $"Copied from {ship.Name} · {string.Join(", ", imported)}";
    }

    private void RenderDraft()
    {
        _shipTitle.Text = _draftName.Text;
        Bind(_containerSizes, []);
        double cargo = _loads.Values.Sum(load => load.Item.Kg * load.Units);
        var known = _draftParts.Where(entry => entry.Key.Part.Mass.HasValue).Sum(entry => entry.Key.Part.Mass!.Value * entry.Value);
        var missing = _draftParts.Where(entry => !entry.Key.Part.Mass.HasValue).Sum(entry => entry.Value);
        double lift = _draftParts.Where(entry => entry.Key.Direction == "Lift").Sum(entry => (entry.Key.Part.Thrust ?? 0) * entry.Value);
        double forward = _draftParts.Where(entry => entry.Key.Direction == "Forward").Sum(entry => (entry.Key.Part.Thrust ?? 0) * entry.Value);
        double gravity = (double)_gravity.Value;
        double dry = _dryMass.Value > 0 ? (double)_dryMass.Value * 1000 : known;
        double loaded = dry + cargo;
        bool rated = (_dryMass.Value > 0 || (_draftParts.Count > 0 && missing == 0)) && loaded > 0;
        UpdateSizing(rated ? loaded : null, gravity, (double)_requestedLift.Value, (double)_requestedAcceleration.Value);
        UpdateMetrics(rated ? loaded : null, rated && gravity > 0 ? lift / (loaded * gravity) : null,
            rated ? forward / loaded : null, null);
        var results = new List<string>
        {
            $"{CargoSummary(cargo)} · {(_dryMass.Value > 0 ? "Entered" : "Known")} dry mass {dry / 1000:N3} t",
            $"Rated lift {lift / 1000:N1} kN · Rated forward {forward / 1000:N1} kN"
        };
        if (rated)
        {
            results.Add($"Lift target {loaded * gravity * (double)_requestedLift.Value / 1000:N1} kN");
            results.Add($"Forward target {loaded * (double)_requestedAcceleration.Value / 1000:N1} kN");
        }
        if (missing > 0 && _dryMass.Value == 0)
            results.Add($"{missing} block(s) have no exposed dry mass. Enter total dry mass to calculate performance.");
        foreach (var part in _draftParts)
            results.Add($"{part.Value} × {part.Key.Part.Name} · {part.Key.Direction}");
        if (_catalog is not null && cargo > 0)
            foreach (var option in _catalog.Parts.Where(part => part.Cargo is > 0))
                results.Add($"{option.Name} · {Math.Ceiling(cargo / option.Cargo!.Value):N0} by mass capacity");
        if (cargo > 0) results.Add("Offline container estimates use rated mass capacity. Check inventory restrictions in the encyclopedia.");
        results.Add("Rated thrust uses authored values. Planetary and operating conditions affect actual thrust.");
        SetReport(_build, string.Join(Environment.NewLine, results));
    }

    private void UpdateSizing(double? mass, double gravity, double targetLift, double targetForward)
    {
        _sizingThruster.Visible = true;
        var choices = _catalog?.Parts.Where(part => part.Thrust is > 0 && part.Category == "Thrusters").ToArray() ?? [];
        Bind(_sizingThruster, choices.Select(part => new Choice(part.Root.Path, part.Name)));
        if (choices.FirstOrDefault(part => part.Root.Path == (_sizingThruster.SelectedItem as Choice)?.Id) is not { } thruster)
        {
            SetReport(_sizing, "Waiting for thruster definitions from the encyclopedia.");
            return;
        }
        double force = thruster.Thrust!.Value;
        var lines = new List<string> { $"{thruster.Name} · {force / 1000:N1} kN rated per thruster" };
        if (mass is double loaded)
        {
            double lift = loaded * gravity * targetLift;
            double forward = loaded * targetForward;
            lines.Add("");
            lines.Add($"Loaded mass: {loaded / 1000:N3} t");
            lines.Add(gravity > 0 ? $"Lift: {Math.Ceiling(lift / force):N0} thrusters facing up for {targetLift:N2} TWR ({lift / 1000:N1} kN required)"
                : "Lift TWR has no value at zero gravity.");
            lines.Add($"Forward: {Math.Ceiling(forward / force):N0} thrusters for {targetForward:N1} m/s² ({forward / 1000:N1} kN required)");
        }
        else
            lines.Add("Enter the ship’s total dry mass, including planned thrusters, to calculate counts.");
        lines.Add("");
        lines.Add("Counts use rated thrust. Atmospheric conditions, fuel and available power can reduce actual thrust.");
        if (_showEquipment)
        {
            lines.Add("");
            lines.AddRange(EquipmentSizing.Report(_catalog!, mass, gravity, targetLift, targetForward,
                (double)_powerTarget.Value, (double)_batteryMinutes.Value, (double)_fuelLitres.Value));
        }
        SetReport(_sizing, string.Join(Environment.NewLine, lines));
    }

    private void AddEncyclopedia()
    {
        _axis.Items.AddRange(["Lift", "Forward", "Other"]);
        _axis.SelectedIndex = 2;
        var count = new NumericUpDown { Minimum = 0, Maximum = 100000, Value = 1, Width = 82 };
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 67));
        split.Controls.Add(TableCard("PARTS", _partList), 0, 0);
        split.Controls.Add(TableCard("DEFINITION STATS", _partDetails), 1, 0);
        var toolbar = Row(_partSearch, Button("Scan game files", async () =>
        {
            using var picker = new FolderBrowserDialog { Description = "Choose the Space Engineers 2 installation folder" };
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                _content = PartsCatalog.ContentAt(picker.SelectedPath);
                if (_content is null) { _catalogStatus.Text = "Select the game folder containing GameData."; return; }
                await ScanCatalog();
            }
        }), _axis, count, Button("Set draft quantity", () =>
        {
            if (_partList.SelectedItem is not PartsCatalog.Part part || part.Root.Type == "ItemDefinition")
                return Task.CompletedTask;
            if (!_draft)
            {
                StartDraft();
                if (!_draft) return Task.CompletedTask;
            }
            var key = (part, part.Thrust.HasValue ? _axis.Text : "Other");
            if (count.Value == 0) _draftParts.Remove(key);
            else _draftParts[key] = (int)count.Value;
            _feedback.Text = $"{_draftName.Text} · {count.Value:N0} × {part.Name} ({key.Item2})";
            UpdateBuild();
            return Task.CompletedTask;
        }), Button("Back to design", () =>
        {
            _tabs.SelectedTab = _tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "Build Helper");
            return Task.CompletedTask;
        }));
        var page = Workspace("Encyclopedia", toolbar);
        _catalogStatus.Dock = DockStyle.Bottom;
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.AddRange([split, _catalogStatus]);
        AddWorkspaceBody(page, body);
        _partSearch.TextChanged += (_, _) => FilterParts();
        _partList.SelectedIndexChanged += (_, _) =>
        {
            if (_partList.SelectedItem is not PartsCatalog.Part part) return;
            var rows = new List<ReportRow> { new(null, part.Name, "Category", part.Category) };
            if (part.Mass is double kg) rows.Add(new(null, part.Name, "Mass", $"{kg:N3} kg"));
            if (part.Volume is double volume) rows.Add(new(null, part.Name, "Volume", $"{volume * 1000:N3} L per unit"));
            if (part.Thrust is double newtons) rows.Add(new(null, part.Name, "Rated thrust", $"{newtons / 1000:N3} kN"));
            foreach (var asset in part.Stats)
            {
                rows.Add(new(null, asset.Type, "Source", asset.Path));
                rows.AddRange(asset.Data.EnumerateObject().Select(field => new ReportRow(null,
                    asset.Type, field.Name, field.Value.ValueKind == JsonValueKind.String
                        ? field.Value.GetString() ?? "" : JsonSerializer.Serialize(field.Value))));
            }
            SetRows(_partDetails, rows);
        };
    }

    private async Task ScanCatalog()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var content = _content ?? PartsCatalog.FindContent();
            if (content is null)
            {
                _catalogStatus.Text = "Game folder not found. Use Scan game files.";
                return;
            }
            _catalogStatus.Text = "Reading installed game definitions…";
            _catalog = await Task.Run(() => PartsCatalog.Scan(content));
            FilterParts();
            Apply();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _catalogStatus.Text = $"Scan failed: {error.Message}";
        }
        finally { _scanning = false; }
    }

    private void FilterParts()
    {
        if (_catalog is null) return;
        string query = _partSearch.Text.Trim();
        var matches = _catalog.Parts.Where(part => part.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            part.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            part.Root.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            part.Root.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            part.Stats.Any(asset => asset.Type.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                asset.Data.EnumerateObject().Any(field => field.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))).ToArray();
        _partList.DataSource = matches;
        if (matches.Length == 0) SetRows(_partDetails, []);
        _catalogStatus.Text = $"{matches.Length:N0} of {_catalog.Parts.Length:N0} entries  ·  {_catalog.ReadCount:N0} definitions read  ·  {_catalog.SkippedCount:N0} unreadable or unsupported";
    }

    private static void ApplyTheme(Control control)
    {
        if (control.ForeColor == SystemColors.ControlText || control.ForeColor == SystemColors.WindowText)
            control.ForeColor = White;
        if (control.BackColor == SystemColors.Control || control.BackColor == SystemColors.Window)
            control.BackColor = control is System.Windows.Forms.Button or TextBox or ComboBox or ListBox or NumericUpDown ? PanelBlue : Ink;
        if (control is Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = BrassEdge;
            button.FlatAppearance.MouseOverBackColor = Edge;
            button.Padding = new Padding(7, 2, 7, 2);
            if (button.Text is "+ New ship" or "Refresh scans" or "Generate design")
            {
                button.ForeColor = Amber;
                button.FlatAppearance.BorderColor = Amber;
            }
        }
        if (control is ComboBox choice)
        {
            choice.FlatStyle = FlatStyle.Flat;
            choice.DrawMode = DrawMode.OwnerDrawFixed;
            choice.DrawItem += (_, row) =>
            {
                if (row.Index < 0) return;
                var selected = (row.State & DrawItemState.Selected) != 0;
                using var fill = new SolidBrush(selected ? Edge : PanelBlue);
                row.Graphics.FillRectangle(fill, row.Bounds);
                TextRenderer.DrawText(row.Graphics, choice.GetItemText(choice.Items[row.Index]), row.Font,
                    row.Bounds, selected ? Cyan : White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
        }
        if (control is DataGridView grid)
        {
            grid.EnableHeadersVisualStyles = false;
            grid.BackgroundColor = InstrumentBack;
            grid.GridColor = Edge;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Chassis, ForeColor = Gold };
            grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = InstrumentBack, ForeColor = White,
                SelectionBackColor = Color.FromArgb(61, 54, 33), SelectionForeColor = Amber };
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(12, 28, 31);
        }
        foreach (Control child in control.Controls) ApplyTheme(child);
    }
}

