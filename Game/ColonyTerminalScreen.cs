using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tarian.Companion;

namespace SE2TARIAN.Game;

internal sealed partial class ResearchScreen
{
    private readonly TextBlock _settlementName = Text("Settlement", 35, White, true);
    private readonly TextBlock _settlementState = InstrumentLabel("WAITING FOR LOCAL SAVE", 14, Cyan);
    private readonly TextBlock _settlementTicker = Text("", 15, Ice);
    private readonly TextBlock _tradeQuote = Text("Select a commodity.", 14, Ice);
    private readonly TextBlock _accountSummary = Text("", 17, White);
    private readonly TextBlock _contractNotice = Text("", 14, Ice);
    private readonly TextBlock _walletNotice = Text("", 14, Ice);
    private readonly TextBlock _mapNotice = Text("", 14, Ice);
    private readonly StackPanel _requests = new() { Spacing = 9 };
    private readonly StackPanel _facilityLocations = new() { Spacing = 6 };
    private readonly Canvas _settlementPlot = new() { Width = 480, Height = 360 };
    private readonly StackPanel _walletJournal = new() { Spacing = 5 };
    private readonly ComboBox _commodities = new() { PlaceholderText = "Select a commodity", MinWidth = 225 };
    private readonly ComboBox _propertyTitles = new() { PlaceholderText = "Select a property", MinWidth = 225 };
    private readonly ColonyDial[] _dials = [new("Population"), new("Food"), new("Power"), new("Happiness")];
    private ColonyView? _terminalColony;

    private static Button TerminalKey(string label, Action action, bool secondary = false)
    {
        var key = Button(InstrumentLabel(label, secondary ? 13 : 17, White), action);
        key.MinWidth = secondary ? 0 : 100;
        key.MinHeight = secondary ? 34 : 43;
        key.Padding = new Thickness(14, 6);
        key.Margin = new Thickness(0, 0, 6, 2);
        return key;
    }

    private static void SetTerminalKey(Button key, bool active)
    {
        key.Background = active ? Paint("#514025") : Panel;
        key.BorderBrush = active ? QueueAmber : Line;
        if (key.Content is TextBlock text) text.Foreground = active ? QueueAmber : White;
    }

    private Image TerminalArtwork(string resource, int width, int height, Stretch stretch, bool transparent = false)
    {
        var source = ReadWorkspaceBanner(resource, width, height, transparent);
        if (source is not null) OnDisposed += _ => source.Dispose();
        return new Image { Source = source, Stretch = stretch, IsHitTestVisible = false };
    }

    private (Control Colony, Control Wallet, Control Map) CreateColonyTerminal()
    {
        var meters = new StackPanel { Spacing = 8 };
        foreach (var dial in _dials) meters.Children.Add(dial.View);
        var plate = TerminalArtwork("Tarian.Workspace.FarmTerminal.rgba", 768, 768, Stretch.UniformToFill);
        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("1.55*,10,.77*,10,1.15*") };
        main.Children.Add(CardAt(new Border { ClipToBounds = true, Child = plate }, 0));
        main.Children.Add(CardAt(meters, 2));
        main.Children.Add(CardAt(new DockPanel
        {
            Children =
            {
                Top(InstrumentLabel("REQUESTS FOR HELP", 19, Brass)),
                new ScrollViewer { Content = _requests, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
            }
        }, 4));
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16,
            Margin = new Thickness(0, 5, 0, 10), Children = { _settlementName, _settlementState } };
        _settlementState.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(heading, Dock.Top);
        var ticker = Card(new StackPanel { Spacing = 3, Children = { _settlementTicker, _contractNotice } });
        DockPanel.SetDock(ticker, Dock.Bottom);
        var colony = new DockPanel { Children = { heading, ticker, main } };

        var amount = new TextBox { Text = "1", Width = 95, MaxLength = 7, Watermark = "Quantity" };
        var units = new TextBox { Text = "100", Width = 95, MaxLength = 7, Watermark = "Trade units" };
        var unitLimit = new TextBox { Width = 185, MaxLength = 18, Watermark = "Optional CR/unit limit" };
        foreach (var field in new[] { amount, units, unitLimit })
        {
            field.GotFocus += (_, _) => _terminalTextEntry = true;
            field.LostFocus += (_, _) => _terminalTextEntry = false;
        }
        _commodities.SelectionChanged += (_, _) => RefreshTradeQuote();
        var finance = new StackPanel { Spacing = 10, Children =
        {
            InstrumentLabel("COLONY ACCOUNTS", 18, Brass), _accountSummary,
            new WrapPanel { Children = { amount,
                TerminalKey("Collect wages", () => SendWallet("ColonyWalletCollect"), true),
                TerminalKey("Fund business", () => SendAmount("ColonyTransfer", "business"), true),
                TerminalKey("Withdraw to personal", () => SendAmount("ColonyTransfer", "personal"), true) } },
            new WrapPanel { Children =
            {
                TerminalKey("Buy shares", () => SendAmount("ColonyBuyShares"), true),
                TerminalKey("Sell shares", () => SendAmount("ColonySellShares"), true)
            } },
            InstrumentLabel("PROPERTY REGISTER", 17, Brass), _propertyTitles,
            new WrapPanel { Children =
            {
                PropertyKey("Buy title", "ColonyBuyProperty"), PropertyKey("Sell title", "ColonySellProperty"),
                PropertyKey("Lease", "ColonyRentProperty"), PropertyKey("End lease", "ColonyEndLease"),
                PropertyKey("Toggle operation", "ColonyToggleProperty")
            } }
        } };
        var market = new StackPanel { Spacing = 8, Children =
        {
            InstrumentLabel("MARKET COUNTER", 18, Brass),
            Text("Physical commodities · game credits", 14, Ice), _tradeQuote,
            unitLimit, Text("Maximum when buying · minimum when selling", 14, Ice),
            new WrapPanel { Children = { _commodities, units, TerminalKey("Buy", () => Trade("ColonyBuy"), true),
                TerminalKey("Sell", () => Trade("ColonySell"), true) } },
            new WrapPanel { Children = { TerminalKey("Buy to ship", () => Trade("ColonyBuyCargo"), true),
                TerminalKey("Sell from ship", () => Trade("ColonySellCargo"), true) } },
            new WrapPanel { Children =
            {
                TerminalKey("Collect game wages", () => SendWallet("ColonyWages"), true)
            } },
            _walletNotice, InstrumentLabel("RECENT TRANSACTIONS", 17, Brass), _walletJournal
        } };
        var walletGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Children = { CardAt(finance, 0), CardAt(market, 2) } };
        var wallet = Workspace("Wallet", "Accounts, property and commodity market", walletGrid);
        var map = Workspace("Settlement map", "Registered facility coordinates", new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.25*,10,*"),
            Children =
            {
                CardAt(new StackPanel { Spacing = 8, Children =
                {
                    InstrumentLabel("LOCAL PLOT  /  X–Z", 17, Brass),
                    new Viewbox { Child = _settlementPlot, Stretch = Stretch.Uniform, MaxHeight = 375 }
                } }, 0),
                CardAt(new StackPanel { Spacing = 8, Children =
                {
                    new WrapPanel { Children =
                    {
                        TerminalKey("Rescan colony", () => _mapNotice.Text = ColonyManagement.Submit(_worldKey, "ColonyScan"), true),
                        TerminalKey("Claim nearby site", () => _mapNotice.Text = ColonyManagement.Submit(_worldKey, "ColonyClaim"), true)
                    } }, _mapNotice, _facilityLocations
                } }, 2)
            }
        });
        UpdateColony(null);
        return (colony, wallet, map);

        Button PropertyKey(string title, string action) => TerminalKey(title, () =>
        {
            if (_propertyTitles.SelectedItem is Choice property) SendWallet(action, property.Id);
            else _walletNotice.Text = "Select a property.";
        }, true);
        void SendAmount(string action, string? destination = null)
        {
            if (int.TryParse(amount.Text, out int count) && count is > 0 and <= 1_000_000)
                SendWallet(action, destination, count);
            else _walletNotice.Text = "Enter an amount from 1 to 1,000,000.";
        }
        void Trade(string action)
        {
            if (_commodities.SelectedItem is not Choice item || !int.TryParse(units.Text, out int count) ||
                count is < 1 or > ColonyTrade.QuantityLimit)
            {
                _walletNotice.Text = "Select a commodity and enter a valid quantity.";
                return;
            }
            decimal? limit = null;
            if (!string.IsNullOrWhiteSpace(unitLimit.Text))
            {
                if (!decimal.TryParse(unitLimit.Text, out decimal entered) || entered <= 0)
                {
                    _walletNotice.Text = "Enter a positive price limit or leave it blank.";
                    return;
                }
                limit = entered;
            }
            _walletNotice.Text = ColonyManagement.Submit(_worldKey, action, item.Id, count, limit);
        }
        static Control Top(Control child)
        {
            DockPanel.SetDock(child, Dock.Top);
            return child;
        }
    }

    internal void UpdateColony(ColonyView? view)
    {
        var previous = _terminalColony;
        _terminalColony = view;
        var sim = view?.Simulation;
        _settlementName.Text = view?.Name ?? "Settlement";
        _settlementState.Text = view?.State ?? "WAITING FOR LOCAL SAVE";
        _settlementTicker.Text = view is null ? "No local colony data" :
            $"DEFCON {sim?.Defcon.ToString() ?? "—"}  ·  {sim?.Development.Name ?? "Awaiting census"}  ·  Commerce {sim?.Commerce ?? 0}/10  ·  Trade budget {view.Market:N0} CR  ·  Next period {Duration(view.NextPeriod)}" +
            (sim is { Established: true } ? $"\nGDP last period {sim.PeriodGdp:N0} CR · Total GDP {sim.LifetimeGdp:N0} CR · Production +{sim.ProductionBonus}%" : "") +
            (sim?.Incident is { } incident ? $"\n{incident}" : "");
        if (!ReferenceEquals(view, previous) && view?.Notice is { Length: > 0 } notice)
            _contractNotice.Text = _walletNotice.Text = _mapNotice.Text = notice;
        _dials[0].Set(view?.Residents, view?.Housing);
        _dials[1].Set(view?.Food, view?.Residents);
        _dials[2].Set(view?.Powered, view?.Modules);
        _dials[3].Set(sim?.Happiness, 100, percent: true);
        var board = view?.Contracts;
        if (_requests.Children.Count == 0 || previous?.Contracts?.Active != board?.Active ||
            !(previous?.Contracts?.Offers ?? []).SequenceEqual(board?.Offers ?? []))
            RenderRequests(board);

        var business = view?.Business;
        _accountSummary.Text = business is null ? "Settlement accounts offline." :
            $"Personal {business.PersonalBalance:N0} CR\nBusiness {business.BusinessBalance:N0} CR\nAvailable treasury {business.AvailableTreasury:N0} CR\nShares {business.SharesHeld} owned · {business.SharesAvailable} available · {business.SharePrice:N0} CR each";
        SetChoices(_propertyTitles, (business?.Properties ?? []).Select(p => new Choice(p.Id,
            $"{p.Name} · {p.Owner} · {p.Price:N0} CR")).ToArray());
        SetChoices(_commodities, (view?.Listings ?? []).Select(item => new Choice(item.Id.ToString(), item.Name)).ToArray());
        RefreshTradeQuote();

        if (_facilityLocations.Children.Count == 0 || !(previous?.Simulation?.Facilities ?? []).SequenceEqual(sim?.Facilities ?? []))
        {
            _facilityLocations.Children.Clear();
            PlotFacilities(sim?.Facilities ?? []);
            foreach (var facility in sim?.Facilities ?? [])
                _facilityLocations.Children.Add(Text($"{facility.Name} · {facility.Kind} · {facility.Condition}%\nX {facility.X:N0}  Y {facility.Y:N0}  Z {facility.Z:N0}", 16, White));
            if (_facilityLocations.Children.Count == 0)
                _facilityLocations.Children.Add(Text("No registered facility locations.", 16, Ice));
        }
        if (previous?.Business?.Journal.LastOrDefault()?.Sequence != business?.Journal.LastOrDefault()?.Sequence)
        {
            _walletJournal.Children.Clear();
            foreach (var entry in (business?.Journal ?? []).OrderByDescending(item => item.Sequence).Take(7))
                _walletJournal.Children.Add(Text($"{entry.Description} · period {entry.Period}", 14, White));
        }
    }

    private void RenderRequests(ColonyContractsView? board)
    {
        _requests.Children.Clear();
        if (board?.Active is { } active)
        {
            AddRequest("ACTIVE CONTRACT", active.Title, active.Objective, active.Reward,
                "Cancel contract", "ColonyContractCancel", active.Id);
            return;
        }
        if (board is null || board.Offers.Length == 0)
        {
            _requests.Children.Add(Text(board is null ? "The settlement is offline." : "No requests are currently available.", 16, Ice));
            return;
        }
        for (int i = 0; i < board.Offers.Length; i++)
        {
            var offer = board.Offers[i];
            AddRequest(i == 0 ? "NEXT REQUEST" : "AVAILABLE", offer.Title, offer.Objective, offer.Reward,
                "Accept contract", "ColonyContractAccept", offer.Id);
        }

        void AddRequest(string label, string title, string detail, int reward, string button, string action, string id)
        {
            var claim = TerminalKey(button, () =>
                _contractNotice.Text = ColonyManagement.Submit(_worldKey, action, id), true);
            var panel = Card(new StackPanel { Spacing = 5, Children =
            {
                InstrumentLabel($"{label}   {reward:N0} CR", 13, QueueAmber),
                Text(title, 21, White, true), Text(detail, 14, Ice), claim
            } });
            panel.BorderBrush = _requests.Children.Count == 0 ? QueueAmber : Line;
            _requests.Children.Add(panel);
        }
    }

    private void PlotFacilities(ColonyFacility[] facilities)
    {
        _settlementPlot.Children.Clear();
        for (int offset = 0; offset <= 480; offset += 40)
        {
            if (offset <= 360) DrawLine(0, offset, 480, offset);
            DrawLine(offset, 0, offset, 360);
        }
        if (facilities.Length == 0) return;

        double minimumX = facilities.Min(item => item.X), minimumZ = facilities.Min(item => item.Z);
        double spanX = facilities.Max(item => item.X) - minimumX;
        double spanZ = facilities.Max(item => item.Z) - minimumZ;
        double scale = Math.Min(355 / Math.Max(55, spanX), 280 / Math.Max(55, spanZ));
        foreach (var facility in facilities)
        {
            var pin = new Avalonia.Controls.Shapes.Ellipse { Height = 10, Width = 10, Fill = facility.Operational ? Cyan : QueueAmber };
            double x = 239 + (facility.X - minimumX - spanX / 2) * scale;
            double z = 179 + (facility.Z - minimumZ - spanZ / 2) * scale;
            Canvas.SetLeft(pin, x - 5);
            Canvas.SetTop(pin, z - 5);
            ToolTip.SetTip(pin, facility.Name);
            _settlementPlot.Children.Add(pin);
        }

        void DrawLine(double x1, double y1, double x2, double y2) =>
            _settlementPlot.Children.Add(new Avalonia.Controls.Shapes.Line
            {
                StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2), Stroke = Line, StrokeThickness = 1
            });
    }

    private void RefreshTradeQuote()
    {
        var item = _terminalColony?.Listings.FirstOrDefault(listing => listing.Id.ToString() == (_commodities.SelectedItem as Choice)?.Id);
        _tradeQuote.Text = item is null ? "Select a commodity." :
            $"You buy at {item.Retail:0.####} CR/unit · {item.Stock:N0} in stock\n" +
            $"You sell at {item.Buyback:0.####} CR/unit · demand {item.Demand:N0}\n" +
            (item.KeenUnitPrice is decimal keen
                ? $"Buy from Keen {keen:N2} · Sell to Keen {CommodityPricing.KeenStationPayout(keen):N2} CR/unit"
                : "Keen prices unavailable") +
            (item.CreditsPerTonne is decimal rate ? $"\n{rate:N2} CR/t at current stock" : "");
    }

    private void SendWallet(string action, string? value = null, int quantity = 0) =>
        _walletNotice.Text = ColonyManagement.Submit(_worldKey, action, value, quantity);

    private static void SetChoices(ComboBox picker, Choice[] choices)
    {
        if (picker.ItemsSource is Choice[] current && current.SequenceEqual(choices)) return;
        var selection = (picker.SelectedItem as Choice)?.Id;
        picker.ItemsSource = choices;
        picker.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selection);
    }

    private sealed class ColonyDial
    {
        private readonly TextBlock _value = InstrumentLabel("—", 19, Cyan);
        private readonly Avalonia.Controls.Shapes.Line[] _ticks = new Avalonia.Controls.Shapes.Line[12];
        internal Control View { get; }

        internal ColonyDial(string label)
        {
            var dial = new Canvas { Width = 96, Height = 48 };
            for (int i = 0; i < _ticks.Length; i++)
            {
                double angle = Math.PI - i * Math.PI / (_ticks.Length - 1);
                var tick = new Avalonia.Controls.Shapes.Line
                {
                    StartPoint = new Point(48 + 31 * Math.Cos(angle), 46 - 31 * Math.Sin(angle)),
                    EndPoint = new Point(48 + 43 * Math.Cos(angle), 46 - 43 * Math.Sin(angle)),
                    Stroke = Line, StrokeThickness = 4
                };
                _ticks[i] = tick;
                dial.Children.Add(tick);
            }
            var readout = new StackPanel { Spacing = 4, Children = { InstrumentLabel(label.ToUpperInvariant(), 13, Brass), _value } };
            DockPanel.SetDock(dial, Dock.Right);
            View = Card(new DockPanel { Children = { dial, readout } });
        }

        internal void Set(int? value, int? total, bool percent = false)
        {
            _value.Text = value is null ? "—" : percent ? $"{value}%" : $"{value} / {total}";
            double fraction = total > 0 ? Math.Clamp(value.GetValueOrDefault() / (double)total.Value, 0, 1) : 0;
            for (int i = 0; i < _ticks.Length; i++)
                _ticks[i].Stroke = (i + 1d) / _ticks.Length <= fraction ? Cyan : Line;
        }
    }
}

