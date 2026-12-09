using SE2TARIAN.Game;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private readonly ComboBox _departureItem = Picker();
    private readonly NumericUpDown _departureUnits = new() { Maximum = 100000000, Value = 1, DecimalPlaces = 3, ThousandsSeparator = true, Width = 120 };
    private readonly Label _departureBanner = new()
    {
        Dock = DockStyle.Top, Height = 36, Font = new Font("Segoe UI Semibold", 12),
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Padding = new Padding(8, 0, 0, 0)
    };
    private readonly DataGridView _departureChecks = DataTable("Check", "Reading");
    private readonly DataGridView _departureCargo = DataTable("Cargo item", "Planned", "Aboard", "Short");

    private Control BuildDepartureWorkspace()
    {
        _departureItem.AccessibleName = "Cargo item to add";

        var itemToolbar = Row(Caption("Cargo item"), _departureItem, Caption("Quantity"), _departureUnits,
                Button("Add or update item", () => EditDepartureItem(remove: false)),
                Button("Remove selected", () => EditDepartureItem(remove: true)));
        var content = StackCards(TableCard("FLIGHT CHECKS", _departureChecks),
            TableCard("CARGO CHECK", _departureCargo), 47);
        var body = new Panel { Dock = DockStyle.Fill };
        body.Controls.AddRange([content, itemToolbar, _departureBanner]);
        return body;
    }

    private Dictionary<Guid, (ShipCargoPlanning.Cargo Item, double Units)> DepartureManifest() =>
        _cargoManifest;

    private Task EditDepartureItem(bool remove)
    {
        var manifest = DepartureManifest();
        if (remove)
        {
            if (_departureCargo.CurrentRow?.Tag is string row && Guid.TryParse(row, out var id))
                manifest.Remove(id);
        }
        else if (_departureItem.SelectedItem is Choice selected &&
            AvailableCargo().FirstOrDefault(item => item.Id.ToString() == selected.Id) is { } item)
        {
            double units = (double)_departureUnits.Value;
            if (!ShipCargoPlanning.TryMeasure(item, units, out _))
                _feedback.Text = $"{item.Name} needs a whole number.";
            else if (units == 0)
                manifest.Remove(item.Id);
            else if (ReferenceEquals(manifest, _cargoManifest) && manifest.Count >= 20 && !manifest.ContainsKey(item.Id))
                _feedback.Text = "The Logistics loading manifest can hold 20 item types.";
            else
                manifest[item.Id] = (item, units);
        }
        else
            _feedback.Text = "Select a cargo item. The catalog may still be loading.";


        RefreshLoading();
        UpdateDeparture();
        return Task.CompletedTask;
    }

    private void UpdateDeparture()
    {
        Bind(_departureItem, AvailableCargo().Select(item => new Choice(item.Id.ToString(), item.Name)));
        var manifest = DepartureManifest();
        if (_status?.Departure is not { } report)
        {
            _departureBanner.Text = _status is null ? "HOLD · Connect to a saved world" :
                "HOLD · Sit in the ship’s cockpit to read flight readiness";
            _departureBanner.ForeColor = Amber;
            SetRows(_departureChecks, []);
            SetRows(_departureCargo, manifest.Values.Select(line =>
                new ReportRow(line.Item.Id.ToString(), line.Item.Name, CargoUnits(line.Units), "—", "—")));
            return;
        }
        var aboard = report.Cargo.GroupBy(item => item.Item)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Units));
        bool shortCargo = false;
        var rows = new List<ReportRow>();
        foreach (var (id, planned) in manifest)
        {
            double amount = aboard.GetValueOrDefault(id);
            double shortBy = Math.Max(0, planned.Units - amount);
            shortCargo |= shortBy > .00001;
            rows.Add(new(id.ToString(), planned.Item.Name, CargoUnits(planned.Units), CargoUnits(amount),
                report.CargoScanComplete ? CargoUnits(shortBy) : "Unknown"));
        }
        if (manifest.Count == 0)
            rows.Add(new(null, "No loading plan selected", "—", "—", "—"));

        string? hold = report.Holds.FirstOrDefault() ?? (manifest.Count > 0 && !report.CargoScanComplete
            ? "Cargo scan incomplete" : shortCargo ? "Planned cargo is missing" : null);
        _departureBanner.Text = $"{(hold is null ? "READY" : "HOLD")} · {report.Ship} · {hold ?? "Departure checks passed"}";
        _departureBanner.ForeColor = hold is null ? Cyan : Amber;
        string lift = report.InGravity == false ? "Zero gravity" : report.Lift is double ratio
            ? $"{ratio:0.00} / {report.LiftTarget:0.00} TWR" : "Unavailable";
        var checks = new List<ReportRow>
        {
            new(null, "Loaded mass", report.MassKg is double kg ? $"{kg / 1000:N3} t" : "Unavailable"),
            new(null, "Available lift / target", lift),
            new(null, "Battery reserve", Reserve(report.Battery)),
            new(null, "Hydrogen reserve", Reserve(report.Hydrogen) + (report.NeedsHydrogen ? "" : " · No enabled hydrogen thrusters")),
            new(null, "Connector", report.ConnectorLocked ? "Locked" : "Open"),
            new(null, "Berth restraint", report.Secured ? "Secured" : "Clear"),
            new(null, "Unfinished blocks", report.Unfinished?.ToString() ?? "Inspection incomplete")
        };
        checks.AddRange(report.Holds.Select(reason => new ReportRow(null, "Hold", reason)));
        SetRows(_departureChecks, checks);
        SetRows(_departureCargo, rows);
    }

    private static string Reserve(double? fraction) =>
        fraction is double amount ? amount.ToString("P0") : "Unavailable";
}

