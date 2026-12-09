namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private readonly DataGridView _recipeTable = DataTable("Recipe", "Batch / time", "Stock / queued");
    private readonly DataGridView _productionOrders = DataTable("Status, targets and storage");
    private readonly DataGridView _recipeDetails = DataTable("Batch details");
    private readonly DataGridView _baseTable = DataTable("Base", "Distance", "Power use", "Output / capacity", "Battery", "Storage");
    private readonly DataGridView _contactsTable = DataTable("Vessel", "IFF", "Registration", "Range");
    private readonly DataGridView _materialTable = DataTable("Material", "Amount");
    private readonly DataGridView _skillTable = DataTable("Skill", "Level");
    private readonly DataGridView _trainingTable = DataTable("Position", "Skill", "Target level");
    private readonly TextBox _skillSearch = new() { Width = 240, PlaceholderText = "Find a skill" };
    private readonly Label _baseNotice = WorkspaceNotice();
    private readonly Label[] _baseValues = [QuoteValue(), QuoteValue()];
    private readonly Label _baseSelection = WorkspaceNotice();
    private readonly InstrumentMeter _baseBattery = new("Battery reserve"), _baseStorage = new("Storage used"),
        _industryBatch = new("Batches requested");
    private readonly Label _productionMachine = DeskReadout(), _productionRecipe = DeskReadout();
    private readonly ComboBox _logisticsMachines = Picker();

    private void AddProductionWorkspace()
    {
        var page = Workspace("Production", Row(_machines, _recipes, Caption("Batches"), _quantity),
            Row(Button("Queue batches", () => Send("Batch")), Button("Set stock target", () => Send("Stock")),
                Button("Add to project", () => Send("Project")), Button("Clear targets", () => Send("Clear")),
                Button("Refresh scans", () => Send("Refresh"))));
        var right = StackCards(TableCard("SELECTED RECIPE", _recipeDetails), TableCard("MACHINE STATUS AND STOCK", _productionOrders), 42);
        var body = new Panel { Dock = DockStyle.Fill };
        var station = SplitCards(DeskCard("ACTIVE MACHINE", _productionMachine),
            SplitCards(DeskCard("CURRENT RECIPE", _productionRecipe), MeterBank("ORDER INPUT", _industryBatch), 55), 33);
        station.Dock = DockStyle.Top;
        station.Height = 105;
        body.Controls.AddRange([SplitCards(TableCard("RECIPES", _recipeTable), right, 58), station]);
        AddWorkspaceBody(page, body);
        _quantity.ValueChanged += (_, _) => UpdateBatchMeter();
        UpdateBatchMeter();
        _recipeTable.CellClick += (_, cell) =>
        {
            if (cell.RowIndex < 0 || _recipeTable.Rows[cell.RowIndex].Tag is not string id) return;
            Pick(_recipes, id);
        };
    }

    private void UpdateProductionTables(Machine? machine, Recipe? selected)
    {
        SetReadout(_productionMachine, machine?.Name ?? "No machine selected", Lines(machine?.Status).FirstOrDefault());
        SetReadout(_productionRecipe, selected?.Name ?? "No recipe selected");
        SetRows(_recipeTable, machine?.Recipes.Select(recipe =>
        {
            string[] lines = Lines(recipe.Detail);
            return new ReportRow(recipe.Id.ToString(), recipe.Name, lines.FirstOrDefault() ?? "", lines.LastOrDefault() ?? "");
        }) ?? []);
        SetRows(_recipeDetails, selected is null ? [] : Lines(selected.Detail).Select(line => new ReportRow(null, line)));
        SetRows(_productionOrders, Lines(machine?.Status ?? "Select a production machine.").Select(line => new ReportRow(null, line)));
        if (selected is not null)
            SelectReportRow(_recipeTable, selected.Id.ToString());
    }

    private void UpdateBatchMeter() => _industryBatch.ShowReading(
        $"{_quantity.Value:N0} / {_quantity.Maximum:N0}", (double)(_quantity.Value / _quantity.Maximum), Amber);

    private void AddLogisticsWorkspace()
    {
        var page = Workspace("Logistics", Row(Caption("Production grid"), _logisticsMachines,
            Button("Sort cargo", () => Send("SortCargo")), Button("Refresh scans", () => Send("Refresh"))));
        AddWorkspaceBody(page, StackCards(BuildCargoWorkspace(), SplitCards(TableCard("NEARBY CONTACTS", _contactsTable), TableCard("ORE TARGETS", _materialTable), 62), 62));
    }

    private void AddBaseWorkspace()
    {
        var page = Workspace("Base management", Row(Button("Refresh scans", () => Send("Refresh"))));
        var card = TableCard("NEARBY BASES", _baseTable);
        card.Controls.Add(_baseNotice);
        var metrics = new TableLayoutPanel { Dock = DockStyle.Top, Height = 126, ColumnCount = 4, RowCount = 1 };
        string[] titles = ["POWER USE", "GENERATION / AVAILABLE"];
        for (int index = 0; index < 4; index++)
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        for (int index = 0; index < _baseValues.Length; index++)
        {
            var tile = Card(titles[index]);
            tile.Controls.Add(_baseValues[index]);
            _baseValues[index].BringToFront();
            metrics.Controls.Add(tile, index, 0);
        }
        _baseSelection.Dock = DockStyle.Top;
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.AddRange([card, metrics, _baseSelection]);
        metrics.Controls.Add(MeterBank("BATTERY", _baseBattery), 2, 0);
        metrics.Controls.Add(MeterBank("CAPACITY", _baseStorage), 3, 0);
        AddWorkspaceBody(page, body);
        _baseTable.CellClick += (_, _) => UpdateBaseCards();
    }

    private void UpdateBaseCards()
    {
        var row = _baseTable.CurrentRow ?? _baseTable.Rows.Cast<DataGridViewRow>().FirstOrDefault();
        _baseSelection.Text = row is null ? "Select a nearby base" :
            $"{row.Cells[0].Value}  ·  {row.Cells[1].Value}";
        for (int index = 0; index < _baseValues.Length; index++)
        {
            _baseValues[index].Text = row?.Cells[index + 2].Value?.ToString() ?? "—";
        }
        ShowPercent(_baseBattery, Convert.ToString(row?.Cells[4].Value));
        ShowPercent(_baseStorage, Convert.ToString(row?.Cells[5].Value)?.Split(" · ")[0]);
    }

    private static void ShowPercent(InstrumentMeter meter, string? reading)
    {
        int percent = reading?.IndexOf('%') ?? -1;
        double? fraction = percent > 0 && double.TryParse(reading![..percent].Trim(), out double value) ? value / 100d : null;
        meter.ShowReading(string.IsNullOrWhiteSpace(reading) ? "—" : reading, fraction, Cyan);
    }

    private readonly DataGridView _qualificationTable = DataTable("Qualification", "Status", "Operations");

    private void AddResearchWorkspace()
    {
        var page = Workspace("Research", Row(_skillSearch, _skills,
            Button("Queue training", () => Send("Research", (_skills.SelectedItem as Choice)?.Id)),
            Button("Pause or resume", () => Send("Research", "pause")), Button("Clear queue", () => Send("Research", "clear"))));
        AddWorkspaceBody(page, SplitCards(TableCard("SKILL CATALOG", _skillTable), StackCards(TableCard("TRAINING QUEUE", _trainingTable), TableCard("CAREER QUALIFICATIONS", _qualificationTable), 47), 59));
        _skillSearch.TextChanged += (_, _) => UpdateSkills();
        _skillTable.CellClick += (_, cell) =>
        {
            if (cell.RowIndex >= 0 && _skillTable.Rows[cell.RowIndex].Tag is string id) Pick(_skills, id);
        };
        _skills.SelectedIndexChanged += (_, _) =>
        {
            if (_skills.SelectedItem is Choice skill) SelectReportRow(_skillTable, skill.Id);
        };
    }

    private void UpdateOverviewTables()
    {
        RefreshLoading();
        Bind(_logisticsMachines, _status?.Machines.Select(entry => new Choice(entry.Id.ToString(), entry.Name)) ?? []);
        var contacts = new List<ReportRow>();
        var materials = new List<ReportRow>();
        foreach (string line in Lines(_status?.Logistics))
        {
            var pieces = line.Split(" · ", StringSplitOptions.TrimEntries);
            int multiply = line.IndexOf(" × ", StringComparison.Ordinal);
            if (pieces.Length >= 3 && pieces[0] is "Friendly" or "Neutral" or "Hostile" or "Unknown")
                contacts.Add(new(null, pieces[1], pieces[0], string.Join(" · ", pieces.Skip(2).SkipLast(1)), pieces[^1]));
            else if (multiply > 0)
                materials.Add(new(null, line[(multiply + 3)..], line[..multiply]));
            else
                materials.Add(new(null, line, ""));
        }
        SetRows(_contactsTable, contacts.Count == 0 ? [new(null, "No contacts reported", "", "", "")] : contacts);
        SetRows(_materialTable, materials.Count == 0 ? [new(null, "No ore targets reported", "")] : materials);

        var bases = new List<ReportRow>();
        var notices = new List<string>();
        foreach (string section in (_status?.Base ?? "").Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = Lines(section);
            if (lines.Length == 0) continue;
            if (lines.Skip(1).Any(line => line.StartsWith("Power use · ", StringComparison.Ordinal)))
            {
                var heading = SplitLast(lines[0]);
                string Reading(string key) => lines.Skip(1).FirstOrDefault(line => line.StartsWith(key + " · ", StringComparison.Ordinal))?
                    .Substring(key.Length + 3) ?? "—";
                var storageLine = lines.Skip(1).FirstOrDefault(line => line.StartsWith("Storage · ", StringComparison.Ordinal));
                var storage = SplitLast(storageLine ?? "");
                bases.Add(new(null, heading.Name, heading.Value, Reading("Power use"), Reading("Generation / available"),
                    Reading("Battery charge"), storageLine is null ? "—" : $"{storage.Value} · {storage.Name[10..]}"));
            }
            else
                notices.AddRange(lines);
        }
        SetRows(_baseTable, bases);
        UpdateBaseCards();
        _baseNotice.Text = notices.Count == 0 && bases.Count == 0 ? "Nearby base readings will appear here." : string.Join("  ·  ", notices);

        UpdateSkills();
        string[] training = Lines(_status?.Research);
        SetRows(_qualificationTable, (_status?.Qualifications ?? []).Select(qualification => new ReportRow(null,
            qualification.Name, qualification.Level >= qualification.Required ? "Qualified" :
                $"{qualification.Training} {qualification.Level} / {qualification.Required}", qualification.Work)));
        SetRows(_trainingTable, training.Length == 0 ? [new(null, "", "No training queued", "")] :
            training.Select((line, index) =>
            {
                var detail = SplitLast(line);
                return new ReportRow(null, detail.Value.Length == 0 ? "" : (index + 1).ToString(),
                    detail.Name, detail.Value.Replace("level ", "", StringComparison.OrdinalIgnoreCase));
            }));
    }

    private void UpdateSkills()
    {
        string query = _skillSearch.Text.Trim();
        SetRows(_skillTable, (_status?.Skills ?? []).Where(skill => skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(skill =>
            {
                var detail = SplitLast(skill.Name);
                return new ReportRow(skill.Id, detail.Name, detail.Value.Replace("level ", "", StringComparison.OrdinalIgnoreCase));
            }));
        if (_skills.SelectedItem is Choice selected) SelectReportRow(_skillTable, selected.Id);
    }

    private TabPage Workspace(string title, params Control[] toolbar)
    {
        var page = new TabPage(title) { Padding = new Padding(10) };
        var heading = new Label { Text = title.ToUpperInvariant(), Dock = DockStyle.Fill,
            Font = new Font("Bahnschrift", 20, FontStyle.Bold), ForeColor = Gold,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0),
            UseCompatibleTextRendering = true, UseMnemonic = false };
        var titlePlate = new InstrumentPanel { Dock = DockStyle.Top, Height = 55, Padding = new Padding(3), BackColor = InstrumentBack };
        titlePlate.Controls.Add(heading);
        foreach (var row in toolbar.Reverse()) page.Controls.Add(row);
        page.Controls.Add(titlePlate);
        _tabs.TabPages.Add(page);
        return page;
    }

    private static void AddWorkspaceBody(TabPage page, Control body)
    {
        page.Controls.Add(body);
        body.BringToFront();
    }

    private static Panel TableCard(string title, Control table)
    {
        var frame = Card(title);
        frame.Controls.Add(table);
        table.BringToFront();
        return frame;
    }

    private static TableLayoutPanel SplitCards(Control first, Control second, int firstPercent)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, firstPercent));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100 - firstPercent));
        layout.Controls.Add(first, 0, 0);
        layout.Controls.Add(second, 1, 0);
        return layout;
    }

    private static TableLayoutPanel StackCards(Control first, Control second, int firstPercent)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, firstPercent));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100 - firstPercent));
        layout.Controls.Add(first, 0, 0);
        layout.Controls.Add(second, 0, 1);
        return layout;
    }

    private static Label WorkspaceNotice() => new() { Dock = DockStyle.Bottom, Height = 34, ForeColor = Muted };

    private static DataGridView DataTable(params string[] columns)
    {
        var table = QuoteGrid();
        foreach (string column in columns) AddColumn(table, column, 100f / columns.Length);
        return table;
    }

    private sealed record ReportRow(string? Key, params string[] Values);

    private static void SetRows(DataGridView table, IEnumerable<ReportRow> rows)
    {
        var values = rows.ToArray();
        if (table.Tag is ReportRow[] previous && previous.Length == values.Length &&
            previous.Zip(values).All(pair => pair.First.Key == pair.Second.Key && pair.First.Values.SequenceEqual(pair.Second.Values)))
            return;
        int scroll = table.FirstDisplayedScrollingRowIndex;
        int current = table.CurrentRow?.Index ?? -1;
        table.Rows.Clear();
        foreach (var row in values)
            table.Rows[table.Rows.Add(row.Values.Cast<object>().ToArray())].Tag = row.Key;
        table.ClearSelection();
        if (scroll >= 0 && values.Length > 0)
            table.FirstDisplayedScrollingRowIndex = Math.Min(scroll, values.Length - 1);
        table.Tag = values;
    }

    private static void SelectReportRow(DataGridView table, string key)
    {
        if (table.SelectedRows.Count == 1 && Equals(table.SelectedRows[0].Tag, key)) return;
        table.ClearSelection();
        var row = table.Rows.Cast<DataGridViewRow>().FirstOrDefault(candidate => Equals(candidate.Tag, key));
        if (row is not null) row.Selected = true;
    }

    private static void Pick(ComboBox picker, string id)
    {
        for (int i = 0; i < picker.Items.Count; i++)
            if (picker.Items[i] is Choice choice && choice.Id == id)
            {
                picker.SelectedIndex = i;
                return;
            }
    }

    private static void SetReport(DataGridView table, string text) =>
        SetRows(table, Lines(text).Select(line =>
        {
            int delimiter = line.IndexOf(" · ", StringComparison.Ordinal);
            if (delimiter < 0) delimiter = line.IndexOf(": ", StringComparison.Ordinal);
            int length = delimiter < 0 ? 0 : line[delimiter] == ':' ? 2 : 3;
            return delimiter < 0 ? new ReportRow(null, line, "") :
                new ReportRow(null, line[..delimiter], line[(delimiter + length)..]);
        }));
    private static string[] Lines(string? text) => (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static (string Name, string Value) SplitLast(string line)
    {
        int index = line.LastIndexOf(" · ", StringComparison.Ordinal);
        return index < 0 ? (line, "") : (line[..index], line[(index + 3)..]);
    }
}
