namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private readonly ComboBox _offer = Picker(), _property = Picker();
    private readonly NumericUpDown _financeAmount = new() { Minimum = 1, Maximum = 1_000_000, Value = 1, Width = 92 };
    private readonly DataGridView _contracts = DataTable("Contract", "Objective", "Reward");
    private readonly DataGridView _contractHistory = DataTable("Completed", "Contract", "Reward");
    private readonly DataGridView _accounts = DataTable("Account", "Balance");
    private readonly DataGridView _properties = DataTable("Facility", "Title", "Status", "Price / lease");
    private readonly DataGridView _businessJournal = DataTable("Period", "Transaction", "Account", "Credits");

    private void AddColonyContractsWorkspace()
    {
        var page = Workspace("Contracts", Row(_offer,
            Button("Accept contract", () => SendColonyExpansion("ColonyContractAccept", (_offer.SelectedItem as Choice)?.Id, requireSelection: true)),
            Button("Cancel active contract", () => SendColonyExpansion("ColonyContractCancel", _status?.Colony?.Contracts?.Active?.Id, requireSelection: true))));
        AddWorkspaceBody(page, StackCards(TableCard("CONTRACT BOARD", _contracts), TableCard("COMPLETED CONTRACTS", _contractHistory), 59));
    }

    private void AddColonyFinanceWorkspace()
    {
        var page = Workspace("Wallet",
            Row(_financeAmount,
                Button("Collect wages", () => SendColonyExpansion("ColonyWalletCollect")),
                Button("Fund business", () => SendColonyExpansion("ColonyTransfer", "business")),
                Button("Withdraw to personal", () => SendColonyExpansion("ColonyTransfer", "personal")),
                Button("Buy shares", () => SendColonyExpansion("ColonyBuyShares")),
                Button("Sell shares", () => SendColonyExpansion("ColonySellShares"))),
            Row(_property, PropertyButton("Buy title", "ColonyBuyProperty"), PropertyButton("Sell title", "ColonySellProperty"),
                PropertyButton("Lease", "ColonyRentProperty"), PropertyButton("End lease", "ColonyEndLease"),
                PropertyButton("Toggle operation", "ColonyToggleProperty")));
        var tabs = new WorkspaceTabs { Dock = DockStyle.Fill };
        var balances = new TabPage("Accounts");
        var commodities = new TabPage("Market");
        balances.Controls.Add(SplitCards(
            StackCards(TableCard("COLONY ACCOUNTS", _accounts), TableCard("PROPERTY REGISTER", _properties), 39),
            TableCard("TRANSACTION HISTORY", _businessJournal), 49));
        commodities.Controls.Add(CreateMarketCounter());
        tabs.TabPages.AddRange([balances, commodities]);
        AddWorkspaceBody(page, TerminalDestinations(tabs));

        Button PropertyButton(string title, string action) => Button(title,
            () => SendColonyExpansion(action, (_property.SelectedItem as Choice)?.Id, requireSelection: true));
    }

    private void UpdateColonyExpansion()
    {
        var colony = _status?.Colony;
        var contracts = colony?.Contracts;
        var business = colony?.Business;
        Bind(_offer, (contracts?.Offers ?? []).Select(offer => new Choice(offer.Id, offer.Title)));
        Bind(_property, (business?.Properties ?? []).Select(property => new Choice(property.Id, property.Name)));
        var board = new List<ReportRow>();
        if (contracts is null) board.Add(new(null, "Contract board offline", "Commission a Town Hall in a local save.", ""));
        else
        {
            board.Add(new(null, contracts.Career, $"Reputation {contracts.Reputation}", ""));
            if (contracts.Active is { } active)
                board.Add(new(active.Id, $"ACTIVE · {active.Title}", active.Objective, $"{active.Reward:N0} CR"));
            board.AddRange(contracts.Offers.Select(offer => new ReportRow(offer.Id, offer.Title, offer.Objective, $"{offer.Reward:N0} CR")));
            if (contracts.Active is null && contracts.Offers.Length == 0)
                board.Add(new(null, "No funded offers", "Check colony demand and the treasury.", ""));
        }
        SetRows(_contracts, board);
        SetRows(_contractHistory, (contracts?.History ?? []).Reverse().Select(item =>
            new ReportRow(null, item.CompletedAt.ToLocalTime().ToString("g"), item.Title, $"{item.Reward:N0} CR")));
        SetRows(_accounts, business is null ? [new(null, "Wallet offline", "Commission a Town Hall in a local save.")] :
        [
            new(null, "Colony personal wallet", $"{business.PersonalBalance:N0} CR"),
            new(null, "Colony business wallet", $"{business.BusinessBalance:N0} CR"),
            new(null, "Wages payable", $"{colony!.Wages:N0} CR"),
            new(null, "Available colony treasury", $"{business.AvailableTreasury:N0} CR"),
            new(null, "Shares owned / available", $"{business.SharesHeld} / {business.SharesAvailable}"),
            new(null, "Price per share", $"{business.SharePrice:N0} CR"),
            new(null, "Latest status", colony.Notice)
        ]);
        SetRows(_properties, (business?.Properties ?? []).Select(item => new ReportRow(item.Id, item.Name,
            string.IsNullOrEmpty(item.Tenant) ? item.Owner : $"{item.Owner} · Tenant {item.Tenant}",
            item.Operating ? "Operating" : item.Operational ? "Ready" : "Inactive",
            $"{item.Price:N0} / {item.Rent:N0} CR")));
        SetRows(_businessJournal, (business?.Journal ?? []).OrderByDescending(entry => entry.Sequence).SelectMany(entry =>
            entry.Postings.Select(post => new ReportRow(null, entry.Period.ToString(), entry.Description, post.Account,
                $"{post.Credits:+#,0;-#,0;0} CR"))));
    }

    private async Task SendColonyExpansion(string action, string? value = null, bool requireSelection = false)
    {
        if (_commandPending) return;
        if (_status?.World is not { } world || requireSelection && string.IsNullOrWhiteSpace(value))
        {
            _feedback.Text = "Load a local save and select an available record.";
            return;
        }
        _commandPending = true;
        try { await SendRequest(new(action, world, Quantity: (int)_financeAmount.Value, Value: value)); }
        finally { _commandPending = false; }
    }
}
