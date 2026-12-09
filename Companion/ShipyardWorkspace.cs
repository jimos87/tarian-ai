using System.Globalization;
using System.Text.RegularExpressions;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private readonly Label _quoteTitle = new() { Dock = DockStyle.Top, Height = 40 };
    private readonly Label _quoteMass = QuoteValue(), _quoteCost = QuoteValue(), _quoteTime = QuoteValue(),
        _wallet = QuoteValue(), _liveTimer = QuoteValue();
    private readonly Label _paymentStatus = new() { Dock = DockStyle.Top, Height = 40, Padding = new Padding(7, 4, 0, 0), AutoEllipsis = true };
    private readonly Label _quoteStatus = new() { Dock = DockStyle.Bottom, Height = 52, ForeColor = Muted, AutoEllipsis = true };
    private readonly DataGridView _quoteParts = QuoteGrid(), _quoteInputs = QuoteGrid();
    private readonly InstrumentMeter _partsReadiness = new("Fully supplied lines");
    private (string? Target, string? Text, string? Alias, double? Balance, long? Cost, string? PaymentNotice)? _displayedQuote;

    private static readonly Regex QuoteSummary = new(@"^(?<ship>.+) · (?<mass>.+ t) · (?<cost>.+ CR) · (?<time>\d+(?::\d+){2,3}(?:[.,]\d+)?)$");
    private static readonly Regex LivePass = new(@"^(?:Construction delivery|Shipyard repair) · next pass in (?<seconds>\d+)s · paid ");
    private static readonly Regex ComponentLine = new(@"^(?<item>.+?) · (?<short>.+?) short / (?<total>.+?) required(?: · (?<note>.+))?$");

    private void AddShipyardPage(params Control[] toolbar)
    {
        var page = Workspace("Shipyard", toolbar);
        _name.Width = 205;
        _quoteTitle.Font = new Font("Segoe UI Semibold", 17);
        _quoteTitle.Padding = new Padding(5, 4, 0, 0);
        var summary = new TableLayoutPanel { Dock = DockStyle.Top, Height = 110, ColumnCount = 5, RowCount = 1 };
        string[] labels = ["DRY MASS", "YARD SERVICE FEE", "ESTIMATED TIME", "CREDIT BALANCE", "NEXT BUILD PASS"];
        Label[] values = [_quoteMass, _quoteCost, _quoteTime, _wallet, _liveTimer];
        for (int i = 0; i < labels.Length; i++)
        {
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / labels.Length));
            var card = Card(labels[i]);
            card.Controls.Add(values[i]);
            values[i].BringToFront();
            summary.Controls.Add(card, i, 0);
        }

        AddColumn(_quoteParts, "Component", 49);
        AddColumn(_quoteParts, "Required", 17, numeric: true);
        AddColumn(_quoteParts, "Short", 15, numeric: true);
        AddColumn(_quoteParts, "Notes", 19);
        AddColumn(_quoteInputs, "Material", 66);
        AddColumn(_quoteInputs, "Amount", 34, numeric: true);
        var tables = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        tables.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
        tables.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        AddTable("COMPONENTS", _quoteParts, 0);
        tables.Controls.Add(StackCards(MeterBank("COMPONENT READINESS", _partsReadiness),
            TableCard("INGOTS AND ORE", _quoteInputs), 30), 1, 0);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.AddRange([tables, _quoteStatus, _paymentStatus, summary, _quoteTitle]);
        AddWorkspaceBody(page, body);
        UpdateShipyard();

        void AddTable(string title, DataGridView grid, int column)
        {
            var card = Card(title);
            card.Controls.Add(grid);
            grid.BringToFront();
            tables.Controls.Add(card, column, 0);
        }
    }

    private void UpdateShipyard()
    {
        string? target = _last?.QuoteTarget;
        string? alias = BuildName(_status?.Targets.FirstOrDefault(choice => choice.Id == target)?.BuildKey);
        string? paymentNotice = PaymentNotice();
        var current = (target, _status?.Yard, alias, _last?.WalletCredits, _last?.QuoteCredits, paymentNotice);
        if (_displayedQuote == current) return;
        _displayedQuote = current;
        _quoteParts.Rows.Clear();
        _quoteInputs.Rows.Clear();
        _quoteTitle.Text = "Shipyard quote";
        _quoteMass.Text = _quoteCost.Text = _quoteTime.Text = "—";
        _wallet.Text = _last?.WalletCredits is double balance ? $"{balance:N2} CR" : "—";
        _liveTimer.Text = "Idle";
        var status = new List<string>();
        bool inQuote = false;
        int fullySupplied = 0;
        foreach (string line in (current.Item2 ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var countdown = LivePass.Match(line);
            if (countdown.Success)
                _liveTimer.Text = countdown.Groups["seconds"].Value + " s";
            else if (line.StartsWith("Delivery paused", StringComparison.OrdinalIgnoreCase) ||
                     line.StartsWith("Delivery waiting", StringComparison.OrdinalIgnoreCase) ||
                     line.StartsWith("Repair paused", StringComparison.OrdinalIgnoreCase))
                _liveTimer.Text = "Paused";
            var heading = QuoteSummary.Match(line);
            if (!inQuote && current.Item1 is not null && heading.Success)
            {
                inQuote = true;
                _quoteTitle.Text = alias ?? heading.Groups["ship"].Value;
                _quoteMass.Text = heading.Groups["mass"].Value;
                _quoteCost.Text = heading.Groups["cost"].Value;
                _quoteTime.Text = heading.Groups["time"].Value;
                continue;
            }

            var part = ComponentLine.Match(line);
            if (inQuote && part.Success)
            {
                string shortage = part.Groups["short"].Value;
                var row = _quoteParts.Rows[_quoteParts.Rows.Add(part.Groups["item"].Value,
                    part.Groups["total"].Value, shortage, part.Groups["note"].Value)];
                if (double.TryParse(shortage, NumberStyles.Number, CultureInfo.CurrentCulture, out double count))
                {
                    if (count > 0) row.Cells[2].Style.ForeColor = Amber;
                    else fullySupplied++;
                }
                continue;
            }
            int separator = line.IndexOf(" × ", StringComparison.Ordinal);
            if (inQuote && separator > 0)
            {
                _quoteInputs.Rows.Add(line[(separator + 3)..], line[..separator]);
                continue;
            }
            status.Add(line);
        }
        if (!inQuote && status.Count == 0)
            status.Add("Select a target and choose Get quote.");
        ReadCapacity(_partsReadiness, inQuote ? fullySupplied : null, inQuote ? _quoteParts.Rows.Count : null);
        _quoteParts.ClearSelection();
        _quoteInputs.ClearSelection();
        _quoteStatus.Text = string.Join(Environment.NewLine, status.Distinct());
        if (_liveTimer.Text == "Idle" && (PaymentShortfall() ?? paymentNotice) is { } fundingMessage)
        {
            _paymentStatus.Text = fundingMessage;
            _paymentStatus.ForeColor = Amber;
        }
        else
        {
            _paymentStatus.Text = inQuote && _liveTimer.Text == "Idle" ? "The yard service fee covers timed welding. Supply the listed components separately." : "";
            _paymentStatus.ForeColor = Muted;
        }
        _paymentStatus.Visible = _paymentStatus.Text.Length > 0;
    }

    private string? PaymentNotice()
    {
        string? message = _last?.Message;
        if (message is null) return null;
        return message.StartsWith("Insufficient credits", StringComparison.OrdinalIgnoreCase) ||
            (message.StartsWith("Need ", StringComparison.OrdinalIgnoreCase) &&
                message.Contains(" credits · available ", StringComparison.OrdinalIgnoreCase))
            ? message : null;
    }

    private string? PaymentShortfall() =>
        _last is { QuoteCredits: long cost, WalletCredits: double balance } && balance < cost
            ? $"Insufficient credits. Need {cost:N0} CR, have {balance:N2} CR. Short by {cost - balance:N2} CR."
            : null;

    private static Label QuoteValue() => new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Cyan, AutoEllipsis = true,
        Font = new Font("Segoe UI Semibold", 19)
    };

    private static DataGridView QuoteGrid() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, BorderStyle = BorderStyle.None,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
    };

    private static void AddColumn(DataGridView grid, string heading, float weight, bool numeric = false) =>
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = heading, FillWeight = weight, MinimumWidth = numeric ? 62 : 76,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = numeric ? DataGridViewContentAlignment.MiddleRight : DataGridViewContentAlignment.MiddleLeft,
                Padding = new Padding(5, 4, 5, 4),
                WrapMode = DataGridViewTriState.True
            }
        });
}
