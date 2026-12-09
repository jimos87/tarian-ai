using SE2TARIAN.Game;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private readonly ComboBox _loadingBerth = Picker(), _loadingItem = Picker();
    private readonly NumericUpDown _loadingUnits = new()
    {
        Minimum = 0, Maximum = 100000000, Value = 1, DecimalPlaces = 3, ThousandsSeparator = true, Width = 125
    };
    private readonly DataGridView _loadingDraft = DataTable("Item", "Quantity to load");
    private readonly DataGridView _loadingProgress = DataTable("Item", "Requested", "Loaded", "Remaining");
    private readonly Label _loadingStatus = WorkspaceNotice();
    private readonly Dictionary<Guid, (ShipCargoPlanning.Cargo Item, double Units)> _cargoManifest = [];
    private string? _loadingWorld;

    private Control BuildCargoWorkspace()
    {
        _loadingBerth.DropDownWidth = 480;
        _loadingBerth.AccessibleName = "Docked ship";
        _loadingItem.AccessibleName = "Cargo item";
        var editor = TableCard("CARGO LOADING MANIFEST", _loadingDraft);
        var progress = TableCard("LOADING PROGRESS", _loadingProgress);
        progress.Controls.Add(_loadingStatus);
        var panel = new Panel { Dock = DockStyle.Fill };
        var content = SplitCards(editor, progress, 49);
        panel.Controls.AddRange([content,
            Row(Caption("Cargo item"), _loadingItem, Caption("Quantity"), _loadingUnits,
                Button("Add or update item", SetManifestItem), Button("Remove selected", RemoveManifestItem),
                Button("Use Build Helper manifest", ImportBuildManifest)),
            Row(Caption("Docked ship"), _loadingBerth, Button("Start loading", () => SendLoading(cancel: false)),
                Button("Cancel loading", () => SendLoading(cancel: true)))]);
        return panel;
    }

    private Task SetManifestItem()
    {
        if (_loadingItem.SelectedItem is not Choice selected ||
            AvailableCargo().FirstOrDefault(item => item.Id.ToString() == selected.Id) is not { } item)
        {
            _feedback.Text = "Choose an item from the cargo list.";
            return Task.CompletedTask;
        }
        double units = (double)_loadingUnits.Value;
        if (!ShipCargoPlanning.TryMeasure(item, units, out _))
            _feedback.Text = $"{item.Name} needs a whole number.";
        else if (units == 0)
            _cargoManifest.Remove(item.Id);
        else if (_cargoManifest.ContainsKey(item.Id) || _cargoManifest.Count < 20)
            _cargoManifest[item.Id] = (item, units);
        else
            _feedback.Text = "The loading manifest can hold up to 20 item types.";
        RefreshLoading();
        return Task.CompletedTask;
    }

    private Task RemoveManifestItem()
    {
        if (_loadingDraft.CurrentRow?.Tag is string id && Guid.TryParse(id, out var item))
            _cargoManifest.Remove(item);
        RefreshLoading();
        return Task.CompletedTask;
    }

    private Task ImportBuildManifest()
    {
        if (_loads.Count == 0 || _loads.Count > 20 || _loads.Values.Any(line => line.Units > (double)_loadingUnits.Maximum))
        {
            _feedback.Text = "Build Helper needs 1 to 20 cargo items within the loading quantity limit.";
            return Task.CompletedTask;
        }
        _cargoManifest.Clear();
        foreach (var (id, line) in _loads) _cargoManifest.Add(id, line);
        RefreshLoading();
        return Task.CompletedTask;
    }

    private void RefreshLoading()
    {
        if (_status?.World is { } world && _loadingWorld != world)
        {
            if (_loadingWorld is not null) _cargoManifest.Clear();
            _loadingWorld = world;
        }
        var loading = _status?.Loading;
        Bind(_loadingItem, AvailableCargo().Select(item => new Choice(item.Id.ToString(), item.Name)));
        Bind(_loadingBerth, loading?.Berths ?? []);
        SetRows(_loadingDraft, _cargoManifest.Values.Select(line =>
            new ReportRow(line.Item.Id.ToString(), line.Item.Name, CargoUnits(line.Units))));
        SetRows(_loadingProgress, (loading?.Lines ?? []).Select(line =>
            new ReportRow(line.Id.ToString(), line.Name, CargoUnits(line.Wanted), CargoUnits(line.Loaded),
                CargoUnits(Math.Max(0, line.Wanted - line.Loaded)))));
        _loadingStatus.Text = loading?.State ?? (_status is null ? "Load a saved world to find docked ships." :
            "Timed loading requires the updated game plugin.");
    }

    private async Task SendLoading(bool cancel)
    {
        if (_commandPending)
        {
            _feedback.Text = "Waiting for the previous command.";
            return;
        }
        if (_status is not { World: { } world, Loading: not null })
        {
            _feedback.Text = "Connect to a saved world with the timed loading plugin.";
            return;
        }
        string? berth = (_loadingBerth.SelectedItem as Choice)?.Id;
        if (!cancel && (berth is null || _cargoManifest.Count == 0))
        {
            _feedback.Text = "Choose a docked ship and add cargo to the manifest.";
            return;
        }

        var request = new Request(cancel ? "CancelCargoLoad" : "StartCargoLoad", world, Value: cancel ? null : berth,
            Manifest: cancel ? null : _cargoManifest.Values.Select(line => new CargoLoadLine(line.Item.Id, line.Units)).ToArray());
        _commandPending = true;
        try { await SendRequest(request); }
        finally { _commandPending = false; }
    }

    private static string CargoUnits(double units) => units.ToString("#,0.###");
}
