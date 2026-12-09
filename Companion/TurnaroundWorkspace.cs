using SE2TARIAN;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private TurnaroundProfile _turnaroundProfile = TurnaroundProfile.Read();
    private long _nextTurnaroundSettingsRead;
    private readonly PictureBox _factionLogo = new() { Dock = DockStyle.Left, Width = 100, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label _factionTitle = new() { Dock = DockStyle.Top, Height = 34, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = new Font("Bahnschrift", 17, FontStyle.Bold), ForeColor = Gold };
    private readonly Label _turnaroundShip = new() { Dock = DockStyle.Top, Height = 23, AutoEllipsis = true };
    private readonly Label _turnaroundTimer = new() { Dock = DockStyle.Top, Height = 23 };
    private readonly Label _turnaroundState = new() { Dock = DockStyle.Top, Height = 26, AutoEllipsis = true };
    private readonly DataGridView _turnaroundTasks = DataTable("Check", "Status");
    private readonly InstrumentMeter _preflightBattery = new("Battery"), _preflightHydrogen = new("Hydrogen"),
        _preflightChecks = new("Checks passed");

    private void AddTurnaroundWorkspace()
    {
        _turnaroundTasks.Columns[0].FillWeight = 26;
        _turnaroundTasks.Columns[1].FillWeight = 74;
        var page = Workspace("Tarian Flight Ops", Row(Button("Set mission", CustomizeTurnaround), Button("Clear mission", ClearMission), Button("Start turnaround", () => SendTurnaround("StartTurnaround")),
            Button("Finish turnaround / Take off now", () => SendTurnaround("EndTurnaround")), Button("Start loading", () => SendTurnaround("StartCargoLoad")),
            Button("Stop transfer", () => SendTurnaround("CancelCargoLoad"))),
            Row(Button("Unload to connected ship", () => SendTurnaround("StartCargoUnload")),
                Button("QRA scramble", () => SendTurnaround("StartQra")),
                Button("Emergency recovery", () => SendTurnaround("StartRecovery")),
                Button("Extended docking", () => SendTurnaround("StartExtendedDocking")),
                Button("Reset to flight", () => SendTurnaround("ResetTurnaround"))));
        var board = new Panel { Dock = DockStyle.Fill };
        var banner = new InstrumentPanel { Dock = DockStyle.Top, Height = 83, Padding = new Padding(10), BackColor = InstrumentBack };
        var details = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0) };
        var status = new Panel { Dock = DockStyle.Right, Padding = new Padding(8, 6, 0, 0) };
        details.Controls.AddRange([_turnaroundShip, _factionTitle]);
        status.Controls.AddRange([_turnaroundState, _turnaroundTimer]);
        banner.SizeChanged += (_, _) => status.Width = Math.Min(500, banner.ClientSize.Width / 2);
        banner.Controls.AddRange([details, status, _factionLogo]);
        var checks = StackCards(MeterBank("PREFLIGHT READINESS", _preflightBattery, _preflightHydrogen,
            _preflightChecks), TableCard("FLIGHT OPS AND ATC", _turnaroundTasks), 53);
        board.Controls.AddRange([SplitCards(checks, BuildDepartureWorkspace(), 42), banner]);
        AddWorkspaceBody(page, board);
        LoadFactionLogo();
        UpdateTurnaroundBoard();
        FormClosed += (_, _) => _factionLogo.Image?.Dispose();
    }

    private void UpdateTurnaroundBoard()
    {
        long now = Environment.TickCount64;
        if (now >= _nextTurnaroundSettingsRead)
        {
            _nextTurnaroundSettingsRead = now + 2000;
            var latest = TurnaroundProfile.Read();
            bool logoChanged = _turnaroundProfile.ShowLogo != latest.ShowLogo;
            _turnaroundProfile = latest;
            if (logoChanged) LoadFactionLogo();
        }
        var report = _status?.Departure;
        var board = TurnaroundBoard.Read(report, _turnaroundProfile);
        ReadReservation(_preflightBattery, report?.Battery);
        ReadReservation(_preflightHydrogen, report?.Hydrogen);
        var checklist = report?.Turnaround?.Checklist;
        var checkedCount = checklist?.Count(check => check.Blocker is null);
        ReadCapacity(_preflightChecks, checkedCount, checklist?.Length);
        _factionTitle.Text = _turnaroundProfile.Faction;
        _turnaroundShip.Text = string.Join("  ·  ", new[] { board.Heading, _turnaroundProfile.Operation, _turnaroundProfile.Service,
            _turnaroundProfile.Destination }.Where(value => !string.IsNullOrWhiteSpace(value)));
        _turnaroundTimer.Text = board.Timing;
        _turnaroundState.Text = report?.Turnaround is null ? report?.Flight is not null ? "FLIGHT TRACKING · LOCK A BERTH TO START TURNAROUND" : "AWAITING BERTH"
            : board.Blocker is null ? "READY TO UNDOCK" : $"HOLD  ·  {board.Blocker}";
        _turnaroundState.ForeColor = report?.Turnaround is null ? Muted
            : board.Blocker is null ? Color.LightGreen : Color.Gold;
        SetRows(_turnaroundTasks, board.Tasks.Select(line =>
        {
            var parts = line.Split(" · ", 2, StringSplitOptions.None);
            return new ReportRow(null, parts.Length == 2 ? parts : ["Berth", line]);
        }));
    }

    private void LoadFactionLogo()
    {
        _factionLogo.Image?.Dispose();
        _factionLogo.Image = null;
        if (_turnaroundProfile.ShowLogo)
        {
            try
            {
                using var file = File.OpenRead(TurnaroundProfile.LogoPath);
                using var image = Image.FromStream(file);
                _factionLogo.Image = new Bitmap(image);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _feedback.Text = "The saved faction logo could not be loaded.";
            }
        }
        _factionLogo.Visible = _factionLogo.Image is not null;
    }

    private async Task SendTurnaround(string action)
    {
        if (_commandPending)
        {
            _feedback.Text = "Waiting for the previous command.";
            return;
        }
        if (_status is not { World: { } world, Departure.Turnaround.Id: { } berth })
        {
            _feedback.Text = "Lock the ship to a berth with the updated game plugin.";
            return;
        }

        if (action is "StartCargoLoad" or "StartCargoUnload" && _status.Departure?.Turnaround?.CargoService == false)
        {
            _feedback.Text = "This port does not offer cargo transfer.";
            return;
        }

        CargoLoadLine[]? manifest = null;
        if (action is "StartCargoLoad" or "StartTurnaround")
        {
            manifest = DepartureManifest().Values.Select(line => new CargoLoadLine(line.Item.Id, line.Units)).ToArray();
            if (action == "StartCargoLoad" && manifest.Length == 0)
            {
                _feedback.Text = "Add cargo to the selected manifest on the Tarian Flight Ops tab first.";
                return;
            }
        }

        _commandPending = true;
        try { await SendRequest(new Request(action, world, Value: berth, Manifest: manifest)); }
        finally { _commandPending = false; }
    }

    private Task ClearMission()
    {
        if (MessageBox.Show(this,
            "Clear the saved mission, including its destination, GPS waypoint, passenger target, mining targets, and briefing? Cargo manifests and active turnaround jobs are kept.",
            "Clear mission", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return Task.CompletedTask;

        try
        {
            var cleared = TurnaroundProfile.Read() with
            {
                Operation = "General", Service = "", Destination = "", Waypoint = null,
                Passengers = 0, Mining = null, MissionNotes = ""
            };
            cleared.Save();
            _turnaroundProfile = _deskProfile = cleared;
            UpdateDeparture();
            UpdateTurnaroundBoard();
            UpdateOperationsDesk();
            _feedback.Text = "Mission cleared.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _feedback.Text = $"Could not clear the mission. {error.Message}";
        }
        return Task.CompletedTask;
    }

    private Task CustomizeTurnaround()
    {
        using var dialog = new Form
        {
            Text = "Set mission", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(620, 530), MinimizeBox = false, MaximizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog, Font = Font
        };
        var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(14) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 182));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var faction = TextField(_turnaroundProfile.Faction);
        var service = TextField(_turnaroundProfile.Service);
        var destination = TextField(_turnaroundProfile.Destination);
        var passengers = CountField(_turnaroundProfile.Passengers, 10000);
        var battery = CountField(_turnaroundProfile.BatteryTarget, 100);
        var hydrogen = CountField(_turnaroundProfile.HydrogenTarget, 100);
        bool showLogo = _turnaroundProfile.ShowLogo;
        byte[]? logoPng = null;
        var logoState = new Label { Text = showLogo ? "Logo selected" : "No logo selected", AutoSize = true };
        var choose = new Button { Text = "Choose PNG", AutoSize = true };
        choose.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "PNG images (*.png)|*.png" };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            try
            {
                using var stream = File.OpenRead(picker.FileName);
                if (stream.Length > 2 * 1024 * 1024) throw new ArgumentException();
                using var source = Image.FromStream(stream);
                if (source.RawFormat.Guid != System.Drawing.Imaging.ImageFormat.Png.Guid ||
                    source.Width > 4096 || source.Height > 4096) throw new ArgumentException();
                double scale = Math.Min(1, 128d / Math.Max(source.Width, source.Height));
                using var thumb = new Bitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
                using (var graphics = Graphics.FromImage(thumb))
                {
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(source, 0, 0, thumb.Width, thumb.Height);
                }
                using var output = new MemoryStream();
                thumb.Save(output, System.Drawing.Imaging.ImageFormat.Png);
                logoPng = output.ToArray();
                showLogo = true;
                logoState.Text = "Logo selected";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(dialog, "Choose a valid PNG up to 2 MB and 4096 pixels per side.");
            }
        };
        var remove = new Button { Text = "Remove logo", AutoSize = true };
        remove.Click += (_, _) => { showLogo = false; logoPng = null; logoState.Text = "No logo selected"; };
        var logoButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        logoButtons.Controls.AddRange([choose, remove, logoState]);
        var operation = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        operation.Items.AddRange(["General", "Mining", "Freight", "Passenger", "Military", "Survey"]);
        operation.SelectedItem = _turnaroundProfile.Operation;
        if (operation.SelectedIndex < 0) operation.SelectedIndex = 0;
        AddField("Operation type", operation);
        AddField("Flight or operation", service);
        AddField("Destination", destination);

        var waypoint = TextField(_turnaroundProfile.Waypoint is { } gps ?
            FormattableString.Invariant($"GPS:{gps.Name}:{gps.X:R}:{gps.Y:R}:{gps.Z:R}:") : "");
        waypoint.MaxLength = 180;
        waypoint.PlaceholderText = "GPS:Mine:100:200:300: or 100 200 300";
        var mining = TextField(string.Join(Environment.NewLine, (_turnaroundProfile.Mining ?? [])
            .Select(goal => FormattableString.Invariant($"{goal.Ore} = {goal.Tonnes}"))));
        mining.MaxLength = 512;
        mining.Multiline = true;
        mining.ScrollBars = ScrollBars.Vertical;
        mining.Dock = DockStyle.Top;
        mining.Height = 76;
        mining.PlaceholderText = "Iron = 8 (one ore and target in tonnes per line)";
        AddField("Destination GPS", waypoint);
        var ores = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 135, AccessibleName = "Ore type" };
        var knownOres = AvailableCargo().Where(item => item.IsOre).Select(item => item.Name)
            .Concat((_turnaroundProfile.Mining ?? []).Select(item => item.Ore))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        ores.Items.AddRange(knownOres);
        if (knownOres.Length > 0) ores.SelectedIndex = 0;
        var amount = new NumericUpDown { Minimum = .01m, Maximum = 10000000, DecimalPlaces = 2, Value = 1, Width = 84, AccessibleName = "Target tonnes" };
        var setOre = new Button { Text = "Set target", AutoSize = true };
        setOre.Click += (_, _) =>
        {
            string ore = ores.Text.Trim();
            if (ore.Length == 0 || ore.Contains('=')) return;
            var lines = mining.Lines.Where(line => !string.IsNullOrWhiteSpace(line) &&
                !line.Split('=', 2, StringSplitOptions.TrimEntries)[0].Equals(ore, StringComparison.OrdinalIgnoreCase)).ToList();
            lines.Add(FormattableString.Invariant($"{ore} = {amount.Value:0.##}"));
            mining.Lines = lines.ToArray();
        };
        var orePicker = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        orePicker.Controls.AddRange([ores, amount, setOre]);
        AddField("Ore and target (t)", orePicker);
        AddField("Mining targets (t)", mining);
        var notes = TextField(_turnaroundProfile.MissionNotes);
        notes.MaxLength = 4000;
        notes.Multiline = true;
        notes.ScrollBars = ScrollBars.Vertical;
        notes.Dock = DockStyle.Top;
        notes.Height = 85;
        notes.PlaceholderText = "Mission objective, route notes, or special instructions";
        AddField("Mission notes", notes);
        AddField("Faction name", faction);
        AddField("Planned passengers", passengers);
        AddField("Turnaround until battery (%)", battery);
        AddField("Turnaround until hydrogen (%)", hydrogen);
        AddField("Faction logo", logoButtons);
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "Save mission", AutoSize = true };
        save.Click += (_, _) =>
        {
            if (!TryReadMission(waypoint.Text, mining.Lines, out var gpsTarget, out var goals))
            {
                MessageBox.Show(dialog, "Enter GPS:name:X:Y:Z: or three coordinates separated by spaces. Enter mining targets as Ore = tonnes, using a positive number.");
                return;
            }
            var saved = TurnaroundProfile.Read();
            var profile = saved with
            {
                Faction = string.IsNullOrWhiteSpace(faction.Text) ? "Tarian" : faction.Text.Trim(),
                Service = service.Text.Trim(), Destination = destination.Text.Trim(), Passengers = (int)passengers.Value,
                BatteryTarget = (int)battery.Value, HydrogenTarget = (int)hydrogen.Value, ShowLogo = showLogo,
                Operation = operation.Text, Waypoint = gpsTarget, Mining = goals, MissionNotes = notes.Text.Trim()
            };
            try
            {
                if (logoPng is not null) TurnaroundProfile.SaveLogo(logoPng);
                profile.Save();
                _turnaroundProfile = profile;
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(dialog, $"Could not save the turnaround board. {error.Message}");
            }
        };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 6, 12, 8)
        };
        actions.Controls.AddRange([save, cancel]);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(fields);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(scroll, 0, 0);
        layout.Controls.Add(actions, 0, 1);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        dialog.Controls.Add(layout);
        ApplyTheme(dialog);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            LoadFactionLogo();
            UpdateTurnaroundBoard();
        }
        return Task.CompletedTask;

        void AddField(string caption, Control editor)
        {
            int row = fields.RowCount++;
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(3, 8, 3, 5) }, 0, row);
            fields.Controls.Add(editor, 1, row);
        }
    }

    private static bool TryReadMission(string gpsText, string[] lines, out BoardGps? waypoint, out MiningGoal[] mining)
    {
        waypoint = null;
        mining = [];
        static bool Number(string text, out double value) =>
            double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        if (!string.IsNullOrWhiteSpace(gpsText))
        {
            bool marker = gpsText.TrimStart().StartsWith("GPS:", StringComparison.OrdinalIgnoreCase);
            var fields = marker ? gpsText.Trim().Split(':') : gpsText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int start = marker ? 2 : 0;
            if (fields.Length < start + 3 || !marker && fields.Length != 3 ||
                !Number(fields[start], out double x) || !Number(fields[start + 1], out double y) ||
                !Number(fields[start + 2], out double z) || Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) > 1e12)
                return false;
            waypoint = new(marker && !string.IsNullOrWhiteSpace(fields[1]) ? fields[1].Trim() : "Waypoint", x, y, z);
        }
        var goals = new Dictionary<string, MiningGoal>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            var fields = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (fields.Length != 2 || fields[0].Length == 0 || !Number(fields[1], out double tonnes) ||
                tonnes <= 0 || tonnes > 1e7 || !goals.TryAdd(fields[0], new(fields[0], tonnes))) return false;
        }
        mining = goals.Values.ToArray();
        return true;
    }

    private static TextBox TextField(string text) => new() { Text = text, MaxLength = 48, Dock = DockStyle.Fill };
    private static NumericUpDown CountField(int count, int maximum) => new()
    {
        Maximum = maximum, Value = Math.Clamp(count, 0, maximum), Width = 100
    };
}



