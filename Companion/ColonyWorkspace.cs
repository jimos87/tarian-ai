namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private readonly ComboBox _colonyTradeItem = Picker();
    private readonly Label _settlementCaption = new() { Dock = DockStyle.Bottom, Height = 32, ForeColor = Gold };
    private readonly Label _colonyServiceTicker = new() { Dock = DockStyle.Bottom, Height = 26, ForeColor = Muted };
    private readonly FlowLayoutPanel _colonyRequests = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, AutoScroll = true };
    private ColonyView? _previousColonyTerminal;
    private readonly SettlementGauge[] _serviceGauges =
        [new("POPULATION"), new("FOOD"), new("POWER"), new("HAPPINESS")];
    private readonly NumericUpDown _colonyUnits = new() { Minimum = 1, Maximum = SE2TARIAN.ColonyTrade.QuantityLimit, Value = 100, Width = 84 };
    private readonly DataGridView _colonyLedger = DataTable("Ledger", "Balance or reading");
    private readonly DataGridView _colonyMarket = DataTable("Item", "Offer", "Stock", "Colony CR/unit", "Keen CR/unit");

    private readonly DataGridView _colonyFacilities = DataTable("Facility", "Role", "Condition", "Status");
    private readonly DataGridView _colonyJournal = DataTable("Period", "Account", "Change");

    private void AddColonyWorkspace()
    {
        var page = Workspace("Colony", Row(Button("Rescan colony", () => SendColony("ColonyScan")),
            Button("Claim nearby site", () => SendColony("ColonyClaim"))));
        var amber = ColorTranslator.FromHtml("#FFB547");
        foreach (var table in new[] { _colonyLedger, _colonyMarket, _colonyFacilities, _colonyJournal })
        {
            table.BackgroundColor = ColorTranslator.FromHtml("#0B1922");
            table.DefaultCellStyle.BackColor = table.BackgroundColor;
            table.DefaultCellStyle.ForeColor = amber;
            table.AlternatingRowsDefaultCellStyle.BackColor = ColorTranslator.FromHtml("#101F28");
            table.AlternatingRowsDefaultCellStyle.ForeColor = amber;
        }
        var tabs = new WorkspaceTabs { Dock = DockStyle.Fill };
        var overview = new TabPage("Overview");
        var register = new TabPage("Facilities");
        var ledger = new TabPage("Accounting");
        tabs.TabPages.AddRange([overview, register, ledger]);
        register.Controls.Add(TableCard("FACILITY REGISTER", _colonyFacilities));
        ledger.Controls.Add(SplitCards(TableCard("TOWN HALL", _colonyLedger),
            TableCard("SIMULATED ACCOUNTING", _colonyJournal), 50));

        var plate = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Ink };
        using (var resource = typeof(Dashboard).Assembly.GetManifestResourceStream("Tarian.FarmTerminal.png"))
        {
            if (resource is not null)
            {
                using var unowned = Image.FromStream(resource);
                var artwork = new Bitmap(unowned);
                plate.Image = artwork;
                plate.Disposed += (_, _) => artwork.Dispose();
            }
        }
        var drawing = new Panel { Dock = DockStyle.Fill };
        drawing.Controls.AddRange([plate, _settlementCaption]);
        var illustration = TableCard("SETTLEMENT PLOTTER", drawing);
        var instruments = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        foreach (var gauge in _serviceGauges)
        {
            instruments.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            instruments.Controls.Add(gauge);
        }
        var bodies = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        foreach (int width in new[] { 43, 23, 34 }) bodies.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        bodies.Controls.Add(illustration, 0, 0);
        bodies.Controls.Add(TableCard("COLONY SERVICES", instruments), 1, 0);
        bodies.Controls.Add(TableCard("REQUESTS FOR HELP", _colonyRequests), 2, 0);
        overview.Controls.Add(bodies);
        overview.Controls.Add(_colonyServiceTicker);
        bodies.BringToFront();
        AddWorkspaceBody(page, TerminalDestinations(tabs));
        UpdateSettlementBoard(null);
    }

    private static Panel TerminalDestinations(WorkspaceTabs tabs)
    {
        var destinations = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Ink };
        foreach (TabPage destination in tabs.TabPages)
        {
            var button = NavigationButton(destination.Text, 178, () => tabs.SelectedTab = destination);
            SelectButton(button, destination == tabs.SelectedTab);
            tabs.SelectedIndexChanged += (_, _) => SelectButton(button, destination == tabs.SelectedTab);
            destinations.Controls.Add(button);
        }
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.AddRange([tabs, destinations]);
        return body;
    }

    private Control CreateMarketCounter()
    {
        var market = TableCard("COMMODITY MARKET · GAME CREDITS", _colonyMarket);
        var toolbar = Row(_colonyTradeItem, _colonyUnits,
            Button("Buy", () => SendColony("ColonyBuy", _colonyTradeItem.SelectedItem as Choice)),
            Button("Sell", () => SendColony("ColonySell", _colonyTradeItem.SelectedItem as Choice)),
            Button("Collect game wages", () => SendColony("ColonyWages")));
        toolbar.Dock = DockStyle.Bottom;
        market.Controls.Add(toolbar);
        _colonyMarket.BringToFront();
        _colonyMarket.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _colonyMarket.Rows[e.RowIndex].Tag is string id) Pick(_colonyTradeItem, id);
        };
        return market;
    }

    private void UpdateColonyWorkspace()
    {
        UpdateColonyExpansion();
        UpdateSettlementBoard(_status?.Colony);
        if (_status?.Colony is not { } c)
        {
            SetRows(_colonyLedger, [new(null, "Colony", "Waiting for a local save with the colony update.")]);
            SetRows(_colonyMarket, []);
            SetRows(_colonyFacilities, []);
            SetRows(_colonyJournal, []);
            Bind(_colonyTradeItem, []);
            return;
        }
        ColonySimulationView? sim = c.Simulation;
        ReportRow[] readings = [
            new(null, c.Name, c.State),
            new(null, "Development", sim is null ? "Awaiting game data" : $"{sim.Development.Name} · {sim.Development.Points} pts"),
            new(null, "GDP last period / total", sim is { Established: true } ? $"{sim.PeriodGdp:N0} / {sim.LifetimeGdp:N0} CR" : "—"),
            new(null, "Colony production speed", sim is { Established: true } ? $"+{sim.ProductionBonus}%" : "—"),
            new(null, "Happiness / DEFCON", sim is null ? "—" : $"{sim.Happiness}% / {sim.Defcon}"),
            new(null, "Simulated water / oxygen capacity", sim is null ? "—" : $"{sim.Water} / {sim.Oxygen}"),
            new(null, "Employment slots / condition", sim is null ? "—" : $"{sim.EmploymentSlots} / {sim.Condition}%"),  new(null, "Residents", $"{c.Residents} / {c.Housing}"),
            new(null, "Food / shop capacity", $"{c.Food} / {c.Customers}"),
            new(null, "Powered modules", $"{c.Powered} / {c.Modules}"), new(null, "Treasury", $"{c.Treasury:N0} CR"),
            new(null, "Market budget", $"{c.Market:N0} CR"), new(null, "Wages", $"{c.Wages:N0} CR"),
            new(null, "Next accounting period", TimeSpan.FromSeconds(c.NextPeriod).ToString(@"mm\:ss")),
            new(null, "Latest receipt", c.Receipt), new(null, "Status", c.Notice)];
        SetRows(_colonyLedger, readings);
        SetRows(_colonyFacilities, (sim?.Facilities ?? []).Select(facility =>
            new ReportRow(facility.Id, facility.Name, facility.Kind, $"{facility.Condition}%",
                facility.Operational ? "Operational" : "Inactive")));
        SetRows(_colonyJournal, (sim?.Journal ?? []).Reverse().SelectMany(entry => entry.Postings.Select(posting =>
            new ReportRow(null, entry.Period.ToString(), posting.Account, $"{posting.Credits:+#,0;-#,0;0} CR"))));
        SetRows(_colonyMarket, c.Listings.Select(item => new ReportRow(item.Id.ToString(), item.Name,
            $"Demand {item.Demand:N0}", item.Stock.ToString("N0"),
            $"Buy {item.Retail:0.####} / sell {item.Buyback:0.####}", item.KeenUnitPrice?.ToString("N2") ?? "—")));
        Bind(_colonyTradeItem, c.Listings.Select(item => new Choice(item.Id.ToString(), item.Name)));
    }

    private void UpdateSettlementBoard(ColonyView? colony)
    {
        var previous = _previousColonyTerminal;
        _previousColonyTerminal = colony;
        var simulation = colony?.Simulation;
        _settlementCaption.Text = colony is null ? "No local save" : $"{colony.Name}  ·  {colony.State}";
        _colonyServiceTicker.Text = colony is null ? "Awaiting settlement telemetry" :
            $"DEFCON {simulation?.Defcon.ToString() ?? "—"}   ·   {simulation?.Development.Name ?? "Awaiting census"}   ·   Trade budget {colony.Market:N0} CR";
        _serviceGauges[0].Set(colony?.Residents, colony?.Housing);
        _serviceGauges[1].Set(colony?.Food, colony?.Residents);
        _serviceGauges[2].Set(colony?.Powered, colony?.Modules);
        _serviceGauges[3].Set(simulation?.Happiness, 100, percent: true);

        var board = colony?.Contracts;
        if (_colonyRequests.Controls.Count > 0 && previous?.Contracts?.Active?.Id == board?.Active?.Id &&
            (previous?.Contracts?.Offers ?? []).SequenceEqual(board?.Offers ?? [])) return;
        _colonyRequests.SuspendLayout();
        foreach (Control row in _colonyRequests.Controls.Cast<Control>().ToArray()) row.Dispose();
        if (board?.Active is { } active)
            AddRequest("ACTIVE CONTRACT", active.Title, active.Objective, active.Reward, "Cancel", "ColonyContractCancel", active.Id);
        else if (board is { Offers.Length: > 0 })
        {
            for (int i = 0; i < board.Offers.Length; i++)
            {
                var offer = board.Offers[i];
                AddRequest(i == 0 ? "NEXT REQUEST" : "AVAILABLE", offer.Title, offer.Objective, offer.Reward,
                    "Accept contract", "ColonyContractAccept", offer.Id);
            }
        }
        else _colonyRequests.Controls.Add(new Label { AutoSize = true, Text = board is null ? "Settlement offline" : "No open requests", ForeColor = Muted });
        _colonyRequests.ResumeLayout();

        void AddRequest(string badge, string title, string objective, int reward, string actionLabel, string action, string id)
        {
            var card = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(9),
                Margin = new Padding(1, 3, 1, 8), BorderStyle = BorderStyle.FixedSingle, BackColor = PanelBlue };
            int width = Math.Max(150, _colonyRequests.ClientSize.Width - 52);
            _colonyRequests.SizeChanged += ResizeCard;
            card.Disposed += (_, _) => _colonyRequests.SizeChanged -= ResizeCard;
            card.Controls.Add(new Label { AutoSize = true, ForeColor = Gold, Text = $"{badge}   ·   {reward:N0} CR" });
            card.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = White, Text = title });
            card.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Muted, Text = objective });
            card.Controls.Add(Button(actionLabel, () => SendColonyExpansion(action, id, requireSelection: true)));
            _colonyRequests.Controls.Add(card);

            void ResizeCard(object? sender, EventArgs args)
            {
                foreach (var label in card.Controls.OfType<Label>().Skip(1))
                    label.MaximumSize = new Size(Math.Max(150, _colonyRequests.ClientSize.Width - 52), 0);
            }
        }
    }

    private sealed class SettlementGauge : Panel
    {
        private readonly Label _readout;
        private double _fraction;

        internal SettlementGauge(string title)
        {
            Dock = DockStyle.Fill;
            BackColor = Ink;
            Margin = new Padding(2);
            DoubleBuffered = true;
            var label = new Label { AutoSize = true, Text = title, ForeColor = Gold, Location = new Point(8, 6) };
            _readout = new Label { AutoSize = true, Text = "—", ForeColor = Color.FromArgb(138, 203, 160),
                Font = new Font("Consolas", 13, FontStyle.Bold), Location = new Point(8, 33) };
            Controls.AddRange([label, _readout]);
            _readout.Disposed += (_, _) => _readout.Font.Dispose();
        }

        internal void Set(int? value, int? total, bool percent = false)
        {
            string display = value is null ? "—" : percent ? $"{value}%" : $"{value} / {total}";
            double fraction = total > 0 ? Math.Clamp(value.GetValueOrDefault() / (double)total.Value, 0, 1) : 0;
            if (_readout.Text == display && fraction == _fraction) return;
            _readout.Text = display;
            _fraction = fraction;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int size = Math.Min(Math.Max(0, Width - 103), Math.Min(90, Height * 2 - 24));
            if (size < 25) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var ring = new Rectangle(Width - size - 8, (Height - size / 2) / 2, size, size);
            using var lit = new Pen(Color.FromArgb(138, 203, 160), 4);
            using var unlit = new Pen(Color.FromArgb(70, 82, 77), 4);
            for (int tick = 0; tick < 12; tick++)
                e.Graphics.DrawArc((tick + 1d) / 12 <= _fraction ? lit : unlit, ring, 180 + tick * 15, 11);
        }
    }

    private async Task SendColony(string action, Choice? selection = null)
    {
        if (_commandPending) return;
        if (_status?.World is not { } world)
        {
            _feedback.Text = "Load a local save first.";
            return;
        }
        if (selection is null && action is ("ColonyBuy" or "ColonySell"))
        {
            _feedback.Text = "Select a commodity first.";
            return;
        }
        _commandPending = true;
        try { await SendRequest(new(action, world, Quantity: (int)_colonyUnits.Value, Value: selection?.Id)); }
        finally { _commandPending = false; }
    }
}
