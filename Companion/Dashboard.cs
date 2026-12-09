using System.IO.Pipes;
using System.Text.Json;
using SE2TARIAN;
using SE2TARIAN.Game;

namespace Tarian.Companion;

internal sealed partial class Dashboard : Form
{
    private readonly Label _connection = new() { Dock = DockStyle.Top, Height = 30 };
    private readonly Label _feedback = new() { Dock = DockStyle.Bottom, Height = 30 };
    private readonly TabControl _tabs = new WorkspaceTabs { Dock = DockStyle.Fill };
    private readonly ComboBox _machines = Picker(), _recipes = Picker(), _ships = Picker(), _items = Picker();
    private readonly ComboBox _yards = Picker(), _targets = Picker(), _skills = Picker();
    private readonly DataGridView _build = DataTable("Reading or container", "Details");
    private readonly NumericUpDown _quantity = new() { Maximum = 100, Minimum = 1, Value = 1, Width = 95 };
    private readonly NumericUpDown _units = new() { Maximum = 1000000000, Minimum = 0, Width = 135, ThousandsSeparator = true, DecimalPlaces = 3 };
    private readonly DataGridView _cargo = new()
    {
        Dock = DockStyle.Fill, Height = 170, ReadOnly = true, AllowUserToAddRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false
    };
    private readonly TextBox _name = new() { PlaceholderText = "Ship class (optional)", MaxLength = 48 };
    private readonly Dictionary<Guid, (ShipCargoPlanning.Cargo Item, double Units)> _loads = [];
    private Status? _status;
    private string? _cargoWorld;
    private Response? _last;
    private readonly SemaphoreSlim _exchangeGate = new(1, 1);
    private bool _commandPending;
    private string? _observedGameNotice;

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        StartupBrand.Play();
        Application.Run(new Dashboard());
    }

    private Dashboard()
    {
        Text = "Tarian RP Companion · Republic Systems";
        Width = 1450;
        Height = 900;
        MinimumSize = new Size(760, 570);
        Font = new Font("Segoe UI", 10);
        InitializeShell();
        AddOperationsDesk();
        AddIdentityWorkspace();
        _ships.DropDownWidth = _targets.DropDownWidth = 590;
        _items.AccessibleName = "Cargo item";
        AddBuildPage(Button("Refresh scans", () => Send("Refresh")), Row(_items, _units,
            Button("Set planned cargo", () => ChangeDesignCargo(remove: false)),
            Button("Remove selected", () => ChangeDesignCargo(remove: true))));
        AddProductionWorkspace();
        AddShipyardPage(Row(_yards, _targets, _name),
            Row(Button("Scan builds", () => Send("ScanConstruction")), Button("Scan repairs", () => Send("ScanRepairs")),
                Button("Get quote", () => Send("QuoteConstruction", (_targets.SelectedItem as Choice)?.Id)),
                Button("Queue missing parts", () => Send("QueueConstruction", (_targets.SelectedItem as Choice)?.Id)),
                Button("Pay and start", Pay), Button("Cancel job", () => Send("CancelDelivery"))));
        AddLogisticsWorkspace();
        AddBaseWorkspace();
        AddColonyWorkspace();
        AddColonyFinanceWorkspace();
        AddColonyContractsWorkspace();
        AddResearchWorkspace();
        AddTurnaroundWorkspace();
        AddIffWorkspace();
        AddEncyclopedia();
        AddTagReference();
        ApplyTheme(this);
        UpdateNavigation();
        _machines.SelectedIndexChanged += (_, _) => UpdateFactory();
        _recipes.SelectedIndexChanged += (_, _) => UpdateFactory();
        var poll = new System.Windows.Forms.Timer { Interval = 1500 };
        poll.Tick += async (_, _) => await Poll();
        Shown += async (_, _) => { poll.Start(); _ = ScanCatalog(); await Poll(); };
        FormClosed += (_, _) => poll.Dispose();
    }

    private readonly Label _deskCrew = DeskReadout(), _deskObjective = DeskReadout(),
        _deskFlight = DeskReadout(), _deskChecklist = DeskReadout();
    private readonly InstrumentMeter _deskPower = new("Battery"), _deskFuel = new("Hydrogen"),
        _deskLift = new("Lift vs target"), _deskHousing = new("Housing"), _deskFood = new("Food"), _deskReliability = new("Colony power");
    private TurnaroundProfile _deskProfile = new();

    private void AddTagReference()
    {
        var search = new TextBox { Width = 300, PlaceholderText = "Search tags, blocks, or features", AccessibleName = "Search tags" };
        var table = DataTable("Tag", "Group");
        var details = DeskReadout();
        var page = Workspace("Tag Reference", Row(search, Button("Copy selected tag", () =>
        {
            if (table.CurrentRow?.Tag is not TagReference.Entry entry)
                return Task.CompletedTask;
            try
            {
                Clipboard.SetText(entry.Tag);
                _feedback.Text = $"Copied {entry.Tag}.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                _feedback.Text = $"Clipboard unavailable. The selected tag is {entry.Tag}.";
            }
            return Task.CompletedTask;
        })));
        AddWorkspaceBody(page, SplitCards(TableCard("MATCHING TAGS", table), DeskCard("TAG DETAIL", details), 45));
        table.SelectionChanged += (_, _) => RefreshDetail();
        search.TextChanged += (_, _) => Refresh();
        Refresh();

        void Refresh()
        {
            table.Rows.Clear();
            foreach (var entry in TagReference.Search(search.Text))
                table.Rows[table.Rows.Add(entry.Tag, entry.Group)].Tag = entry;
            RefreshDetail();
        }

        void RefreshDetail()
        {
            if (table.CurrentRow?.Tag is TagReference.Entry entry)
                SetReadout(details, entry.Tag, $"Group: {entry.Group}", $"Name this: {entry.Place}", entry.Purpose);
            else
                SetReadout(details, "Select a matching tag.");
        }
    }

    private void AddOperationsDesk()
    {
        var page = Workspace("Operations Desk");
        var profiles = StackCards(DeskCard("PERSONNEL", _deskCrew), DeskCard("ACTIVE OBJECTIVE", _deskObjective), 35);
        var telemetry = StackCards(MeterBank("VESSEL RESERVES", _deskPower, _deskFuel, _deskLift),
            MeterBank("COLONY SERVICES", _deskReliability, _deskHousing, _deskFood), 50);
        var readiness = StackCards(DeskCard("VESSEL", _deskFlight), DeskCard("FLIGHT OPERATIONS", _deskChecklist), 30);
        AddWorkspaceBody(page, SplitCards(profiles, SplitCards(telemetry, readiness, 46), 28));
        page.Enter += (_, _) => RefreshProfile();
        Activated += (_, _) => RefreshProfile();
        RefreshProfile();

        void RefreshProfile()
        {
            _deskProfile = TurnaroundProfile.Read();
            UpdateOperationsDesk();
        }
    }

    private void UpdateOperationsDesk()
    {
        var board = TurnaroundBoard.Read(_status?.Departure, _deskProfile);
        var dossier = _deskProfile.Identity;
        string character = string.IsNullOrWhiteSpace(dossier?.Character) ? "No character recorded" : dossier.Character;
        SetReadout(_deskCrew, character, _deskProfile.Faction);
        SetReadout(_deskObjective, _status?.Journey?.Phase ?? "Waiting for game telemetry", _status?.Journey?.Guidance);
        SetReadout(_deskFlight, board.Heading, board.Timing);
        SetReadout(_deskChecklist, [_deskProfile.MissionNotes, .. board.Tasks]);
        var flight = _status?.Departure;
        var colony = _status?.Colony;
        ReadReservation(_deskPower, flight?.Battery);
        ReadReservation(_deskFuel, flight?.Hydrogen);
        if (flight is { Lift: double lift, LiftTarget: > 0, InGravity: not false })
            _deskLift.ShowReading($"{lift:0.00} / {flight.LiftTarget:0.00} TWR", lift / flight.LiftTarget,
                lift >= flight.LiftTarget ? Cyan : WarningInk);
        else
            _deskLift.ShowReading(flight?.InGravity == false ? "Zero gravity" : "—", null, Amber);
        ReadCapacity(_deskHousing, colony?.Residents, colony?.Housing);
        ReadCapacity(_deskFood, colony?.Residents, colony?.Food);
        ReadCapacity(_deskReliability, colony?.Powered, colony?.Modules);
    }

    private static void ReadReservation(InstrumentMeter meter, double? fraction) =>
        meter.ShowReading(fraction is double amount ? $"{amount:P0}" : "—", fraction, fraction is < .2 ? WarningInk : Cyan);

    private static void ReadCapacity(InstrumentMeter meter, int? used, int? total)
    {
        double? ratio = used is int active && total is > 0 ? (double)active / total.Value : null;
        meter.ShowReading(used.HasValue && total.HasValue ? $"{used:N0} / {total:N0}" : "—", ratio, ratio is > 1 ? WarningInk : Cyan);
    }

    private static Label DeskReadout() => new() { Dock = DockStyle.Top, Padding = new Padding(5, 7, 5, 5), AutoSize = true };

    private static Panel DeskCard(string title, Label readout)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.SizeChanged += (_, _) =>
            readout.MaximumSize = new Size(Math.Max(1, scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth), 0);
        scroll.Controls.Add(readout);
        return TableCard(title, scroll);
    }

    private static void SetReadout(Label output, params string?[] lines)
    {
        string reading = string.Join(Environment.NewLine + Environment.NewLine,
            lines.Where(line => !string.IsNullOrWhiteSpace(line)).Distinct());
        if (output.Text != reading) output.Text = reading;
    }

    private ShipCargoPlanning.Cargo? SelectedCargo() => (_items.SelectedItem as Choice) is { } selection
        ? AvailableCargo().FirstOrDefault(cargo => cargo.Id.ToString() == selection.Id) : null;

    private Task ChangeDesignCargo(bool remove)
    {
        if (remove)
        {
            if (_cargo.CurrentRow?.Tag is Guid itemId) _loads.Remove(itemId);
        }
        else if (SelectedCargo() is { } item)
        {
            double amount = (double)_units.Value;
            if (!ShipCargoPlanning.TryMeasure(item, amount, out _))
                _feedback.Text = $"{item.Name} needs a whole number.";
            else if (amount == 0)
                _loads.Remove(item.Id);
            else
                _loads[item.Id] = (item, amount);
        }
        else
        {
            _feedback.Text = "Select a cargo item.";
        }
        UpdateCargo();
        UpdateBuild();
        return Task.CompletedTask;
    }

    private void UpdateCargo()
    {
        _cargo.Rows.Clear();
        foreach (var (item, units) in _loads.Values)
            _cargo.Rows[_cargo.Rows.Add(item.Name, units.ToString("#,0.###"), (units * item.Kg / 1000).ToString("N3"))].Tag = item.Id;
    }

    private Vessel? SelectedVessel() =>
        _status?.Vessels.FirstOrDefault(entry => entry.Id == (_ships.SelectedItem as Choice)?.Id);
    private void UpdateBuild()
    {
        if (_draft)
        {
            RenderDraft();
            return;
        }
        var ship = SelectedVessel();
        if (ship is null)
        {
            Bind(_containerSizes, []);
            UpdateMetrics(null, null, null, null);
            _shipTitle.Text = "Select a scanned ship or start a new design";
            SetReport(_sizing, "Choose New ship to size thrusters against a planned load.");
            _sizingThruster.Visible = false;
            SetReport(_build, "Live ship details appear here when a saved world is connected.");
            return;
        }
        var liveCargo = _status!.Cargo.ToDictionary(item => item.Id);
        var loads = _loads.Values.Select(entry =>
        {
            var item = liveCargo.GetValueOrDefault(entry.Item.Id, entry.Item);
            return new ShipCargoPlanning.Load(item, item.Kg * entry.Units);
        }).ToArray();
        double payload = loads.Sum(load => load.Kg);
        double loaded = ship.DryKg + payload;
        _shipTitle.Text = BuildName(ship.BuildKey) ?? ship.Name;
        _sizingThruster.Visible = false;
        SetReport(_sizing, "Choose New ship to size thrusters against a planned load.");
        bool hasCargoRules = loads.All(load => load.Item.Type != 0);
        var options = (hasCargoRules ? _status.Containers : []).Select(container => new ShipCargoPlanning.Option(container,
            ShipCargoPlanning.Additional(container.Hold, ship.Holds, loads), "")).ToArray();
        Bind(_containerSizes, options.Where(option => option.Count.HasValue)
            .Select(option => new Choice(option.Container.Id.ToString(), option.ToString())));
        var chosen = options.FirstOrDefault(option => option.Container.Id.ToString() == (_containerSizes.SelectedItem as Choice)?.Id);
        double planned = loaded + (chosen?.AddedKg ?? 0);
        UpdateMetrics(planned, ship.Gravity > 0 && planned > 0 ? ship.Lift / (ship.Gravity * planned) : null,
            planned > 0 ? ship.Forward / planned : null, ReadPowerReserve(ship.Power));
        string Performance(double mass) => mass <= 0 ? "" :
            $" · Lift {(ship.Gravity > 0 ? ship.Lift / (mass * ship.Gravity) : null):N2} TWR · Forward {ship.Forward / mass:N2} m/s²";
        var lines = new List<string>
        {
            $"Dry {ship.DryKg / 1000:N3} t · {CargoSummary(payload)}",
            chosen is null ? $"Loaded mass {planned / 1000:N3} t" :
                $"Loaded mass with {chosen.Container.Name}: {planned / 1000:N3} t",
            ship.Power,
            "",
            "Additional containers and performance"
        };
        if (options.Length == 0 && loads.Length > 0)
            lines.Add("The cargo mass is included. Container sizing needs live inventory rules for these items.");
        foreach (var option in options)
        {
            lines.Add(option.Count is double needed
                ? $"{option.Container.Name} · {needed:N0} to add{Performance(loaded + option.AddedKg)}"
                : $"{option.Container.Name} · incompatible with cargo");
        }
        SetReport(_build, string.Join(Environment.NewLine, lines));
    }

    private void UpdateFactory()
    {
        var machine = _status?.Machines.FirstOrDefault(entry => entry.Id.ToString() == (_machines.SelectedItem as Choice)?.Id);
        Bind(_recipes, machine?.Recipes.Select(recipe => new Choice(recipe.Id.ToString(), recipe.Name)) ?? []);
        var selected = machine?.Recipes.FirstOrDefault(entry => entry.Id.ToString() == (_recipes.SelectedItem as Choice)?.Id);
        UpdateProductionTables(machine, selected);
    }

    private async Task Poll()
    {
        if (_commandPending || !_exchangeGate.Wait(0)) return;
        try
        {
            _last = await Exchange(new("Read"));
            _connection.Text = _last.Status is null ? _last.Message : "●  Connected to Space Engineers 2";
            if (_last.Message != _observedGameNotice)
            {
                _observedGameNotice = _last.Message;
                if (!_commandPending && _tabs.SelectedTab?.Text is ("Production" or "Logistics"))
                    _feedback.Text = _last.Message;
            }
            if (_last.Status is not null && _cargoWorld != _last.Status.World)
            {
                bool switchedWorlds = _cargoWorld is not null;
                _cargoWorld = _last.Status.World;
                if (!_draft && switchedWorlds)
                {
                _loads.Clear();
                _cargo.Rows.Clear();
                }
            }
            _status = _last.Status;
            Apply();
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
        {
            _connection.Text = error is UnauthorizedAccessException ? "Game connection denied. Run the game and companion at the same privilege level." : "Waiting for the Tarian game plugin";
            _status = null;
            _last = null;
            Apply();
        }
        finally { _exchangeGate.Release(); }
    }

    private void Apply()
    {
        _terminalConnection.ForeColor = _status is null ? Muted : Cyan;
        Bind(_machines, _status?.Machines.Select(entry => new Choice(entry.Id.ToString(), entry.Name)) ?? []);
        Bind(_ships, _status?.Vessels.Select(VesselChoice) ?? []);
        Bind(_items, AvailableCargo().Select(entry => new Choice(entry.Id.ToString(), entry.Name)));
        if (_tabs.SelectedTab?.Text == "Build Helper") UpdateBuild();
        Bind(_yards, _status?.Yards ?? []);
        Bind(_targets, _status?.Targets.Select(TargetChoice) ?? []);
        Bind(_skills, _status?.Skills ?? []);

        UpdateShipyard();
        UpdateOverviewTables();
        UpdateColonyWorkspace();
        UpdateDeparture();
        UpdateOperationsDesk();
        UpdateTurnaroundBoard();
        UpdateIffWorkspace();
        UpdateFactory();
    }

    private async Task Pay()
    {
        if (_commandPending)
        {
            _feedback.Text = "Waiting for the previous command.";
            return;
        }
        if (_last?.QuoteCredits is not long credits || _targets.SelectedItem is not Choice target || target.Id != _last.QuoteTarget ||
            MakeRequest("StartDelivery", target.Id, credits) is not { } request)
        {
            _feedback.Text = "Get a quote for the selected target.";
            return;
        }

        if (PaymentShortfall() is { } shortage)
        {
            _feedback.Text = shortage;
            return;
        }
        _commandPending = true;
        try
        {
            if (MessageBox.Show(this, $"Pay {credits:N0} credits and start {target.Name}?", "Shipyard",
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            await SendRequest(request);
        }
        finally { _commandPending = false; }
    }

    private async Task Send(string action, string? value = null)
    {
        if (_commandPending)
        {
            _feedback.Text = "Waiting for the previous command.";
            return;
        }
        if (MakeRequest(action, value) is not { } request)
        {
            _feedback.Text = "Load a saved world before sending commands.";
            return;
        }
        _commandPending = true;
        try { await SendRequest(request); }
        finally { _commandPending = false; }
    }

    private Request? MakeRequest(string action, string? value, long? credits = null)
    {
        if (_status?.World is not { } world) return null;
        var machinePicker = action == "SortCargo" ? _logisticsMachines : _machines;
        Guid.TryParse((machinePicker.SelectedItem as Choice)?.Id, out var machine);
        Guid.TryParse((_recipes.SelectedItem as Choice)?.Id, out var recipe);
        int.TryParse((_yards.SelectedItem as Choice)?.Id, out int yard);
        return new(action, world, machine, recipe, (int)_quantity.Value, yard,
            value ?? (_targets.SelectedItem as Choice)?.Id, _name.Text, credits);
    }

    private async Task SendRequest(Request request)
    {
        _feedback.Text = "Sending command…";
        await _exchangeGate.WaitAsync();
        try
        {
            var response = await Exchange(request);
            _feedback.Text = response.Message;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or JsonException or UnauthorizedAccessException)
        {
            _feedback.Text = error is UnauthorizedAccessException ? "Game connection denied." : "No acknowledgement. Check the game before retrying the command.";
        }
        finally { _exchangeGate.Release(); }
    }

    private static async Task<Response> Exchange(Request request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var pipe = new NamedPipeClientStream(".", Protocol.Pipe, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe);
        await writer.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), timeout.Token);
        await writer.FlushAsync(timeout.Token);
        var line = await reader.ReadLineAsync(timeout.Token);
        return line is null ? throw new IOException("Connection closed.") :
            JsonSerializer.Deserialize<Response>(line) ?? throw new JsonException("Empty response.");
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        row.Controls.AddRange(controls);
        return row;
    }

    private static void Bind(ComboBox picker, IEnumerable<Choice> values)
    {
        var items = values.ToArray();
        if (picker.Items.Cast<Choice>().SequenceEqual(items)) return;
        var previous = picker.SelectedItem as Choice;
        picker.DataSource = items;
        if (previous is null) return;
        int index = Array.FindIndex(items, item => item.Id == previous.Id);
        if (index < 0 && previous.BuildKey is not null)
            index = Array.FindIndex(items, item => item.BuildKey == previous.BuildKey);
        if (index >= 0) picker.SelectedIndex = index;
    }

    private static void Set(TextBox output, string text)
    {
        if (output.Text != text) output.Text = text;
    }
    private static TextBox Output() => new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private static ComboBox Picker() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 235,
        AutoCompleteSource = AutoCompleteSource.ListItems, AutoCompleteMode = AutoCompleteMode.SuggestAppend };
    private static Button Button(string text, Func<Task> clicked)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(0, 30), Padding = new Padding(7, 0, 7, 0) };
        button.Click += async (_, _) => await clicked();
        return button;
    }
}

