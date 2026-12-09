using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using static SE2TARIAN.Game.FactoryProduction;

namespace SE2TARIAN.Game;

internal sealed class FactoryPanel : UserControl
{
    private static readonly IBrush White = new SolidColorBrush(Color.Parse("#F6E1B7"));
    private static readonly IBrush Ice = new SolidColorBrush(Color.Parse("#A8B8B6"));
    private static readonly IBrush Steel = new SolidColorBrush(Color.Parse("#7B6646"));
    private static readonly IBrush Amber = new SolidColorBrush(Color.Parse("#FFB52C"));
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#071116"));
    private static readonly IBrush Selected = new SolidColorBrush(Color.Parse("#273936"));
    private static readonly Lazy<WriteableBitmap?> ClangFinanceLogo = new(() =>
    {
        try
        {
            return ResearchScreen.ReadWorkspaceBanner("Tarian.ClangFinance.rgba", 768, 256, transparent: true);
        }
        catch (Exception error) when (error is NotSupportedException or NotImplementedException or IOException)
        {
            SE2Core.Log.Write($"Clang Finance artwork could not be displayed · {error.Message}");
            return null;
        }
    });
    private readonly StackPanel _factory = new() { Spacing = 5 };
    private readonly TextBlock _storage = Label("", 13);
    private readonly ComboBox _recipe = Choice("Machine recipe");
    private readonly TextBlock _notice = Label("", 14);
    private readonly TextBlock _machineStatus = Label("", 16);
    private readonly TextBlock _orders = Label("", 15);
    private readonly TextBlock _discovery = Label("", 14);
    private readonly TextBlock _batchTotal = Label("", 52, true);
    private readonly TextBlock _batchSummary = Label("", 14);
    private readonly TextBlock _batchInputs = Label("", 14);
    private readonly TextBlock _recipeSavings = Label("", 13);
    private readonly TextBlock _baseOverview = Label("", 14);
    private readonly TextBlock _deliveryOverview = Label("", 14);
    private readonly TextBlock _iffContacts = Label("", 14);
    private readonly TextBlock _yardQuote = Label("", 14);
    private Button? _payAndBuild;
    private Button? _economyBuild;
    private Button? _financeBuild;
    private Button? _repayLoan;
    private readonly TextBlock _batchTime = Label("", 17, true);
    private readonly TextBlock _stockCount = Label("1", 19, true);
    private readonly TextBlock _projectCount = Label("1", 19, true);
    private readonly TextBlock _stockTotal = Label("", 22, true);
    private readonly TextBlock _projectTotal = Label("", 22, true);
    private readonly TextBlock _stockProgress = Label("", 13);
    private readonly ProgressBar _stockBar = new() { Height = 8, Minimum = 0, Maximum = 1,
        Foreground = new SolidColorBrush(Color.Parse("#8ACBA0")) };
    private readonly TextBlock _shipyardNotice = Label("", 14);
    private readonly TextBlock _blueprintStatus = Label("", 14);
    private readonly TextBlock _yardTargetWork = Label("", 16, true);
    private readonly TextBlock _scanDebug = Label("", 12);
    private readonly ComboBox _deliveryTarget = Choice("Select a blueprint or unfinished grid");
    private readonly ComboBox _shipyard = Choice("No [Shipyard] antenna detected");
    private sealed record ShipyardChoice(int Slot, int Grid, string Name, string Antenna, bool Online)
    {
        public override string ToString() => $"Shipyard {Slot} · {Name} · {Antenna}{(Online ? "" : " (offline)")}";
    }
    private readonly TextBlock _blueprintParts = Label("", 14);
    private readonly TextBlock _ore = Label("", 14);
    private readonly Button _submitBlueprint;
    private readonly Button _queueBatch;
    private readonly Action<Command> _submit;
    private FactoryView[] _factories = [];
    private Recipe[] _recipes = [];
    private string? _lastNotice;
    private ScreenData? _lastData;
    private int _stockBatches = 1, _projectBatches = 1;
    private BlueprintProduction.Preview? _construction;
    private bool _bindingTargets;
    private Guid? _selectedFactory;
    private int ShipyardSlot => (_shipyard.SelectedItem as ShipyardChoice)?.Slot ?? 0;

    public FactoryPanel(Action<Command> submit)
    {
        _submit = submit;
        _queueBatch = MakeButton("Queue 1 batch", () => Order(ActionKind.Batch));
        _queueBatch.Background = IndustryChrome.QueueFace;
        _queueBatch.BorderBrush = Amber;
        _queueBatch.Foreground = Ink;
        _queueBatch.FontSize = 16;
        _queueBatch.MinHeight = 38;
        _queueBatch.HorizontalAlignment = HorizontalAlignment.Stretch;
        _batchTotal.TextWrapping = TextWrapping.Wrap;
        _batchTotal.TextTrimming = TextTrimming.None;
        _batchTotal.FontWeight = FontWeight.Bold;
        _submitBlueprint = ConstructionButton("Queue missing parts", () => Dispatch(new Command(ActionKind.QueueConstruction,
            Factory: _selectedFactory ?? Guid.Empty,
            Delivery: _deliveryTarget.SelectedItem as BlueprintProduction.WeldTarget, Shipyard: ShipyardSlot)));
        _submitBlueprint.IsEnabled = false;
        _deliveryTarget.SelectionChanged += (_, _) => _submitBlueprint.IsEnabled = _deliveryTarget.SelectedItem is BlueprintProduction.WeldTarget;
        _deliveryTarget.SelectionChanged += (_, _) =>
        {
            if (_payAndBuild is not null)
                _payAndBuild.IsEnabled = false;
            if (_economyBuild is not null)
                _economyBuild.IsEnabled = false;
            if (_financeBuild is not null)
                _financeBuild.IsEnabled = false;
            if (!_bindingTargets)
                QuoteSelectedTarget();
        };
        _recipe.SelectionChanged += (_, _) => RefreshBatch();
        RefreshBatch();
        var refresh = MakeButton("Refresh factories", RequestDiscovery);
        refresh.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(refresh, Dock.Bottom);
        var register = new DockPanel { Children =
        {
            refresh, new ScrollViewer { Content = new StackPanel { Spacing = 8, Children =
            {
                Label("Factories", 25, true), Rule(), _factory, _storage, _discovery
            } } }
        } };
        var queue = new StackPanel { Spacing = 5, Children = { _machineStatus, _queueBatch } };
        DockPanel.SetDock(queue, Dock.Bottom);
        var orderHeader = new StackPanel { Spacing = 6, Children =
        {
            Label("Production order", 22, true), _recipe, _batchTotal, _batchSummary,
            _batchTime, Rule(), Label("Ingredients per batch", 15, true)
        } };
        DockPanel.SetDock(orderHeader, Dock.Top);
        var run = new DockPanel { Children =
        {
            orderHeader, queue, new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new StackPanel { Spacing = 5, Children = { _batchInputs, _recipeSavings } }
            }
        } };
        var targets = new DockPanel();
        var clearTargets = MakeButton("Clear targets", () => Order(ActionKind.Clear));
        DockPanel.SetDock(clearTargets, Dock.Bottom);
        targets.Children.Add(clearTargets);
        foreach (var target in new Control[]
        {
            Card(new StackPanel { Spacing = 7, Children =
            {
                Label("Stock target", 20, true), Stepper(_stockCount, true), _stockTotal, _stockBar, _stockProgress,
                MakeButton("Set stock target", () => Order(ActionKind.Stock))
            } }),
            Card(new StackPanel { Spacing = 7, Children =
            {
                Label("Project order", 20, true), Stepper(_projectCount, false), _projectTotal,
                MakeButton("Add to project", () => Order(ActionKind.Project))
            } })
        })
        {
            target.Margin = new Thickness(0, 0, 7, 8);
            DockPanel.SetDock(target, Dock.Top);
            targets.Children.Add(target);
        }
        targets.Children.Add(new ScrollViewer { Content = new StackPanel
        {
            Spacing = 5, Margin = new Thickness(8, 0, 10, 0),
            Children = { _orders }
        } });
        var registerCard = Card(register);
        var schematic = new Grid { ColumnDefinitions = new ColumnDefinitions("0.49*,1*") };
        schematic.Children.Add(new Border
        {
            Margin = new Thickness(-5, 0, 13, 0),
            BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Steel,
            ClipToBounds = true, Child = new IndustryArtwork("Assembler") { IsHitTestVisible = false }
        });
        Grid.SetColumn(run, 1);
        schematic.Children.Add(run);
        var runCard = Card(schematic, hazard: true);
        Grid.SetColumn(runCard, 1);
        Grid.SetColumn(targets, 2);
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("218,*,320"),
            Children = { registerCard, runCard, targets } };
        var scan = ConstructionButton($"Scan around shipyard · {BlueprintProduction.ScanRadiusMetres} m", () =>
        {
            _blueprintStatus.Text = "Scanning nearby construction…";
            _submitBlueprint.IsEnabled = false;
            Dispatch(new Command(ActionKind.ScanConstruction, Factory: _selectedFactory ?? Guid.Empty, Shipyard: ShipyardSlot));
        });
        var scanRepairs = ConstructionButton("Scan for damaged ships", () =>
        {
            _blueprintStatus.Text = "Scanning for repair targets…";
            _submitBlueprint.IsEnabled = false;
            Dispatch(new Command(ActionKind.ScanRepairs, Shipyard: ShipyardSlot));
        });
        var diagnostics = new Expander { Header = "Scan diagnostics", Content = _scanDebug, Foreground = ConstructionColors.Text };
        var registerShip = new CheckBox { Content = "Register completed ship", Foreground = ConstructionColors.Text };
        var shipClass = new TextBox { Watermark = "Ship class · defaults to Ship", MaxLength = 48 };
        var shipName = new TextBox { Watermark = "Custom ship name · optional", MaxLength = 48 };
        var registration = new StackPanel { Spacing = 5, IsVisible = false, Children = { shipClass, shipName } };
        registerShip.IsCheckedChanged += (_, _) => registration.IsVisible = registerShip.IsChecked == true;
        _deliveryTarget.SelectionChanged += (_, _) =>
        {
            var target = _deliveryTarget.SelectedItem as BlueprintProduction.WeldTarget;
            _yardTargetWork.Text = target is null ? "" : target.Repair ? $"{target.Blocks.Length:N0} blocks to repair" :
                $"{target.ProjectedCount:N0} projected · {target.Blocks.Length:N0} unfinished";
            _yardTargetWork.IsVisible = target is not null;
            registerShip.IsVisible = target is { Repair: false };
            registration.IsVisible = registerShip.IsVisible && registerShip.IsChecked == true;
        };
        void Commission(YardPayment payment) => Dispatch(new Command(ActionKind.StartDelivery,
            Factory: _selectedFactory ?? Guid.Empty,
            Delivery: _deliveryTarget.SelectedItem as BlueprintProduction.WeldTarget, Shipyard: ShipyardSlot,
            ShipClass: registerShip.IsChecked == true ? shipClass.Text ?? "" : null, ShipName: shipName.Text, Payment: payment));
        var payAndBuild = ConstructionButton("Standard build", () => Commission(YardPayment.Standard));
        var economyBuild = ConstructionButton("Economy build", () => Commission(YardPayment.Economy));
        var financeBuild = ConstructionButton("Clang Finance", () => Commission(YardPayment.Loan));
        var repayLoan = ConstructionButton($"Repay {YardLoan.Lender}", () => Dispatch(new Command(ActionKind.RepayYardLoan)));
        payAndBuild.IsEnabled = false;
        economyBuild.IsEnabled = false;
        financeBuild.IsEnabled = false;
        repayLoan.IsVisible = false;
        _payAndBuild = payAndBuild;
        _economyBuild = economyBuild;
        _financeBuild = financeBuild;
        _repayLoan = repayLoan;
        var financeTerms = Label($"{ShipyardPricing.LoanInterestRate:P0} fixed interest on the yard fee. " +
            "Outside Intergalactic Finance Authority regulation.", 12);
        financeTerms.TextWrapping = TextWrapping.Wrap;
        var financeCard = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#271B22")),
            BorderBrush = new SolidColorBrush(Color.Parse("#AA4248")),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 4, 12, 10),
            Child = new StackPanel { Spacing = 4, Children =
            {
                ClangFinanceLogo.Value is { } logo
                    ? new Image { Source = logo, Height = 64, MaxWidth = 300,
                        Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }
                    : Label($"{YardLoan.Lender} · A Clang Cola subsidiary", 19, true),
                Label("Affordable payment options", 17, true)
            } }
        };
        var purchaseControls = new StackPanel { Spacing = 7, Children =
        {
            Label("Shipyard", 21, true), _shipyard,
            new WrapPanel { Children = { scan, scanRepairs, ConstructionButton("Refresh quote", QuoteSelectedTarget) } },
            _deliveryTarget,
            new WrapPanel { Children = { payAndBuild, economyBuild, financeBuild } },
            financeTerms
        } };
        DockPanel.SetDock(purchaseControls, Dock.Top);
        var yardControls = new DockPanel { Children =
        {
            purchaseControls,
            new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new StackPanel { Spacing = 7, Margin = new Thickness(0, 8, 0, 0), Children =
                {
                    _yardTargetWork, registerShip, registration,
                    new WrapPanel { Children =
                    {
                        _submitBlueprint,
                        ConstructionButton("Cancel delivery", () => Dispatch(new Command(ActionKind.CancelDelivery))),
                        repayLoan
                    } },
                    _shipyardNotice, _blueprintStatus, financeCard
                } }
            }
        } };
        var quote = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Spacing = 7, Children =
            {
                Label("Quote and materials", 20, true), _yardQuote, _deliveryOverview, _blueprintParts, _ore,
                diagnostics, Rule(), Label("Shipyard IFF", 18, true), _iffContacts
            } }
        };
        _deliveryTarget.Background = ConstructionColors.Background;
        _deliveryTarget.Foreground = ConstructionColors.Text;
        foreach (var label in new[] { _blueprintStatus, _scanDebug, _blueprintParts, _ore })
            label.Foreground = ConstructionColors.Text;
        var yardReport = Card(quote);
        Grid.SetColumn(yardReport, 2);
        var construction = new Grid { ColumnDefinitions = new ColumnDefinitions("1*,10,1.2*"),
            Children = { Card(yardControls), yardReport } };
        var logistics = Card(new StackPanel { Spacing = 10, Children =
        {
            Label("Cargo", 23, true),
            MakeButton("Sort cargo", () => Dispatch(new Command(ActionKind.SortCargo,
                Factory: _selectedFactory ?? Guid.Empty))),
            Label("Name destination containers [Ore], [Ingots], or [Components].", 14),
            Rule(), Label("Base monitoring", 20, true), _baseOverview
        } });
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var views = new Grid { Children = { columns, logistics, construction } };
        AddTab("Production", columns);

        AddTab("Logistics", logistics);
        AddTab("Shipyard", construction);
        Select(columns);
        var page = new DockPanel { LastChildFill = true };
        var toolbar = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 7, 10), Children = { tabs, _notice } };
        DockPanel.SetDock(toolbar, Dock.Top);
        page.Children.Add(toolbar);
        page.Children.Add(views);
        Content = page;

        void AddTab(string title, Control view)
        {
            var tab = MakeButton(title, () => Select(view));
            Avalonia.Automation.AutomationProperties.SetName(tab, title);
            tab.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new IndustryArtwork(title) { Width = 23, Height = 23, IsHitTestVisible = false },
                    new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            tab.Tag = view;
            tab.MinWidth = 130;
            tabs.Children.Add(tab);
        }

        void Select(Control selected)
        {
            foreach (var view in views.Children)
                view.IsVisible = ReferenceEquals(view, selected);
            foreach (var tab in tabs.Children.OfType<Button>())
            {
                bool active = ReferenceEquals(tab.Tag, selected);
                tab.Background = active ? Selected : Ink;
                tab.BorderBrush = active ? Amber : Steel;
            }
        }
    }

    public void Update(ScreenData? data)
    {
        if (ReferenceEquals(_lastData, data))
            return;
        _lastData = data;
        _deliveryOverview.Text = data?.DeliveryStatus;
        _deliveryOverview.IsVisible = data?.DeliveryStatus is not null;
        if (data is null)
        {
            _discovery.Text = "Reading factory records…";
            return;
        }
        _discovery.Text = data.NearbyMachines == 0 ? "No tagged machines nearby" : "";
        _iffContacts.Text = data.IffContacts.Length > 0 ? string.Join("\n", data.IffContacts) :
            $"No mobile contacts within {BlueprintProduction.ScanRadiusMetres} m of an active shipyard.";
        var yards = data.Shipyards.OrderBy(yard => yard.Slot)
            .Select(yard => new ShipyardChoice(yard.Slot, yard.Grid, yard.Name, yard.Antenna, yard.Online)).ToArray();
        if (_shipyard.ItemsSource is not ShipyardChoice[] currentYards || !currentYards.SequenceEqual(yards))
        {
            int? selectedGrid = (_shipyard.SelectedItem as ShipyardChoice)?.Grid;
            _shipyard.ItemsSource = yards;
            _shipyard.SelectedItem = yards.FirstOrDefault(yard => yard.Grid == selectedGrid)
                ?? yards.FirstOrDefault(yard => yard.Online) ?? yards.FirstOrDefault();
        }
        bool menuChanged = !_factories.Select(factory => (factory.Id, factory.Name, factory.Site, factory.IsSmelter))
            .SequenceEqual(data.Factories.Select(factory => (factory.Id, factory.Name, factory.Site, factory.IsSmelter)));
        _factories = data.Factories;
        if (menuChanged)
        {
            if (!_factories.Any(factory => factory.Id == _selectedFactory))
                _selectedFactory = _factories.FirstOrDefault()?.Id;
            RenderFactories();
        }
        if (_lastNotice != data.Notice)
        {
            _lastNotice = data.Notice;
            _notice.Text = data.Notice;
            _shipyardNotice.Text = data.Notice;
            _shipyardNotice.IsVisible = !string.IsNullOrWhiteSpace(data.Notice);
        }
        if (!ReferenceEquals(_construction, data.Construction))
        {
            _construction = data.Construction;
            if (_construction is { } preview)
            {
                var targetsFound = preview.Build.WeldTargets ?? [];
                _blueprintStatus.Text = $"{targetsFound.Length:N0} targets · " +
                    $"{targetsFound.Sum(target => target.ProjectedCount):N0} projected blocks · " +
                    $"{targetsFound.Sum(target => target.Blocks.Length):N0} unfinished or damaged blocks";
                _scanDebug.Text = preview.Build.Diagnostics;
                if (!ReferenceEquals(_deliveryTarget.ItemsSource, targetsFound))
                {
                    var selected = _deliveryTarget.SelectedItem as BlueprintProduction.WeldTarget;
                    var replacement = selected is null ? null : targetsFound.FirstOrDefault(selected.SameProjectAs);
                    _bindingTargets = true;
                    try
                    {
                        _deliveryTarget.ItemsSource = targetsFound;
                        _deliveryTarget.SelectedItem = replacement;
                    }
                    finally
                    {
                        _bindingTargets = false;
                    }
                }
                _submitBlueprint.IsEnabled = _deliveryTarget.SelectedItem is BlueprintProduction.WeldTarget;
            }
        }
        bool hasQuote = data.Quote is { } quote && ReferenceEquals(quote.Target, _deliveryTarget.SelectedItem) &&
            data.Shipyards.Any(yard => yard.Slot == ShipyardSlot && yard.Grid == quote.Grid);
        if (_payAndBuild is not null)
        {
            _payAndBuild.IsEnabled = hasQuote && data.CanCommission;
            _payAndBuild.Content = hasQuote ? $"Standard · {data.Quote!.Pricing.Credits:N0} CR" : "Standard build";
        }
        if (_economyBuild is not null)
        {
            _economyBuild.IsEnabled = hasQuote && data.CanCommission;
            _economyBuild.Content = hasQuote ? $"Economy · {data.Quote!.Pricing.ForPayment(YardPayment.Economy).Credits:N0} CR" : "Economy build";
        }
        if (_financeBuild is not null)
            _financeBuild.IsEnabled = hasQuote && data.CanCommission && data.Loan is null;
        if (_repayLoan is not null)
        {
            _repayLoan.IsVisible = data.Loan is not null;
            _repayLoan.IsEnabled = data.Loan is { WorkStarted: true };
        }
        string quoteText = "Select a ship for a quote.";
        if (hasQuote)
        {
            var activeQuote = data.Quote!;
            var economy = activeQuote.Pricing.ForPayment(YardPayment.Economy);
            string partial = activeQuote.MaterialValue.Partial ? " · some components unpriced" : "";
            quoteText = $"Supply materials for every option · {activeQuote.DryKg / 1000:N2} t dry mass\n" +
                $"Remaining parts · Keen purchase {activeQuote.MaterialValue.Retail:N0} CR · Keen payout {activeQuote.MaterialValue.Payout:N0} CR{partial}\n" +
                $"Standard · {activeQuote.Pricing.Credits:N0} CR · {TimeSpan.FromSeconds(activeQuote.Pricing.Seconds):g} minimum\n" +
                $"Economy · {economy.Credits:N0} CR · {TimeSpan.FromSeconds(economy.Seconds):g} minimum\n" +
                $"{YardLoan.Lender} · 0 CR upfront · {activeQuote.Pricing.LoanTotal:N0} CR to repay ({ShipyardPricing.LoanInterestRate:P0} fixed interest)\n" +
                $"Hull value (Keen) · {activeQuote.Hull.Display}";
        }
        if (data.Loan is { } loan)
            quoteText += $"\n{YardLoan.Lender} · {loan.Ship} · {loan.Balance:N0} CR outstanding";
        if (!data.CanCommission)
            quoteText += "\nShipyard Engineering I required to commission a build.";
        if (data.WalletCredits is { } wallet) quoteText += $"\nWallet · {wallet:N0} CR";
        if (data.Build is { } job)
            quoteText += $"\n{job.Ship} · {job.PaymentReceipt} · {job.Welded}/{job.Total} blocks · {job.Status}";
        _yardQuote.Text = quoteText;
        var materials = hasQuote ? data.Quote!.Materials : null;
        _blueprintParts.Text = materials is null ? "" : materials.Requirements.Length == 0
            ? "No remaining parts." : string.Join("\n", materials.Requirements);
        _ore.Text = materials is null ? "" : string.Join("\n", new[]
        {
            materials.Ore.Length > 0 ? $"Gross ore estimate\n{string.Join("\n", materials.Ore)}" : "",
            materials.Unresolved.Length > 0 ? $"Missing recipe paths · {string.Join(", ", materials.Unresolved)}" : ""
        }.Where(line => line.Length > 0));
        RefreshFactory();
    }

    public void UpdateBases(string text)
    {
        if (_baseOverview.Text != text)
            _baseOverview.Text = text;
    }

    private void RefreshFactory()
    {
        var factory = _factories.FirstOrDefault(item => item.Id == _selectedFactory);
        var next = factory?.Recipes ?? [];
        bool recipeMenuChanged = !_recipes.Select(item => (item.Id, item.Name)).SequenceEqual(next.Select(item => (item.Id, item.Name)));
        _recipes = next;
        if (recipeMenuChanged)
        {
            var recipe = (_recipe.SelectedItem as Recipe)?.Id;
            _recipe.ItemsSource = next;
            int index = Array.FindIndex(next, item => item.Id == recipe);
            int steel = Array.FindIndex(next, item => item.OutputName.Contains("steel plate", StringComparison.OrdinalIgnoreCase));
            _recipe.SelectedIndex = index >= 0 || next.Length == 0 ? index : Math.Max(0, steel);
        }
        _machineStatus.Text = factory?.Status ?? "Select a factory";
        _storage.Text = factory?.Storage is { Length: > 0 } containers
            ? string.Join("\n", containers.Select(name => $"▣  {name}")) : "";
        _recipe.IsEnabled = next.Length > 0;
        _orders.Text = factory is null ? "" :
            factory.Orders.Length == 0 ? "No stock or project targets." : string.Join("\n", factory.Orders);
        RefreshBatch();
    }

    private void RefreshBatch()
    {
        var selected = (_recipe.SelectedItem as Recipe)?.Id;
        var recipe = _recipes.FirstOrDefault(item => item.Id == selected);
        _queueBatch.IsEnabled = recipe is { BatchRuns: > 0 };
        string total = recipe is { BatchRuns: > 0 } ? $"{recipe.BatchUnits:#,0.##} {recipe.OutputName}" : "";
        _batchTotal.Text = total;
        _batchTotal.FontSize = total.Length > 23 ? 22 : 28;
        ToolTip.SetTip(_batchTotal, total.Length > 23 ? total : null);
        _batchSummary.Text = recipe is { BatchRuns: > 0 }
            ? $"1 batch · {recipe.BatchRuns} recipe runs" : "Select a recipe";
        _batchInputs.Text = recipe is { BatchRuns: > 0 } ? recipe.BatchInputs : "—";
        _recipeSavings.Text = recipe?.Savings is { } savings ? $"Production Efficiency · {savings}" : "";
        _recipeSavings.IsVisible = recipe?.Savings is not null;
        _batchTime.Text = recipe is { BatchRuns: > 0 } ? recipe.BatchTime : "—";
        double stockTarget = recipe?.BatchUnits * _stockBatches ?? 0;
        _stockTotal.Text = recipe is { BatchRuns: > 0 } ? $"{stockTarget:N0} {recipe.OutputName}" : "";
        _projectTotal.Text = recipe is { BatchRuns: > 0 } ? $"{recipe.BatchUnits * _projectBatches:N0} {recipe.OutputName}" : "";
        _stockBar.Value = stockTarget > 0 ? Math.Clamp(recipe!.OnHand / stockTarget, 0, 1) : 0;
        _stockProgress.Text = stockTarget > 0 ?
            $"Storage {recipe!.InStorage:N0} · Assembler output {recipe.InOutput:N0}\n" +
            $"Still to make {new StockBalance(recipe.InStorage, recipe.InOutput, recipe.Scheduled).Missing(stockTarget):N0} · Queued {recipe.Scheduled:N0}" : "";
    }

    private StackPanel Stepper(TextBlock count, bool stock)
    {
        var unit = Label("batch", 14);
        void Change(int delta)
        {
            ref int batches = ref (stock ? ref _stockBatches : ref _projectBatches);
            batches = Math.Clamp(batches + delta, 1, 100);
            count.Text = batches.ToString();
            unit.Text = batches == 1 ? "batch" : "batches";
            RefreshBatch();
        }
        unit.VerticalAlignment = VerticalAlignment.Center;
        count.VerticalAlignment = VerticalAlignment.Center;
        count.HorizontalAlignment = HorizontalAlignment.Center;
        var down = MakeButton("−", () => Change(-1));
        var up = MakeButton("+", () => Change(1));
        down.CornerRadius = new CornerRadius(4, 0, 0, 4);
        up.CornerRadius = new CornerRadius(0, 4, 4, 0);
        Grid.SetColumn(count, 1);
        Grid.SetColumn(up, 2);
        var control = new Grid { ColumnDefinitions = new ColumnDefinitions("42,66,42"),
            Children = { down, count, up } };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new Border { BorderThickness = new Thickness(1), BorderBrush = Steel,
                CornerRadius = new CornerRadius(4), Background = Ink, Child = control }, unit } };
    }

    private void Order(ActionKind kind)
    {
        if (_factories.FirstOrDefault(item => item.Id == _selectedFactory) is not { } factory)
        {
            _notice.Text = "Select a registered factory.";
            return;
        }
        if (kind == ActionKind.Clear)
        {
            Dispatch(new Command(kind, Factory: factory.Id));
            return;
        }
        if (kind == ActionKind.Batch && _recipe.SelectedItem is Recipe { BatchRuns: > 0 } batch)
        {
            Dispatch(new Command(kind, factory.Id, batch.Id));
            return;
        }
        if (_recipe.SelectedItem is not Recipe recipe)
        {
            _notice.Text = "Select a recipe.";
            return;
        }
        Dispatch(new Command(kind, Factory: factory.Id, Recipe: recipe.Id,
            Quantity: kind == ActionKind.Stock ? _stockBatches : _projectBatches));
    }

    private void Dispatch(Command command)
    {
        _lastNotice = null;
        _submit(command);
    }

    private void QuoteSelectedTarget()
    {
        if (_deliveryTarget.SelectedItem is BlueprintProduction.WeldTarget target)
            Dispatch(new Command(ActionKind.QuoteConstruction, Factory: _selectedFactory ?? Guid.Empty,
                Delivery: target, Shipyard: ShipyardSlot));
    }

    private void RenderFactories()
    {
        _factory.Children.Clear();
        foreach (var factory in _factories)
        {
            var row = MakeButton("", () =>
            {
                _selectedFactory = factory.Id;
                RenderFactories();
                RefreshFactory();
            });
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            row.BorderBrush = factory.Id == _selectedFactory ? Amber : Steel;
            row.Background = factory.Id == _selectedFactory
                ? new SolidColorBrush(Color.Parse("#27343C")) : Ink;
            var stamp = Label("▥", 20, true);
            stamp.Foreground = factory.Id == _selectedFactory ? Amber : Ice;
            row.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children =
            {
                stamp, new StackPanel { Children =
                {
                    Label(factory.Name, 14, true),
                    Label(factory.IsSmelter ? $"Smelter · {factory.Site}" : factory.Site ?? "", 11)
                } }
            } };
            _factory.Children.Add(row);
        }
    }

    private static Border Rule() => new() { Height = 1, Background = Steel, Opacity = .52, Margin = new Thickness(0, 2) };

    private static ComboBox Choice(string placeholder) => new()
        { PlaceholderText = placeholder, HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 290 };
    private static TextBlock Label(string text, int size, bool title = false) => new()
        { Text = text, FontSize = size, Foreground = title ? White : Ice, TextWrapping = TextWrapping.Wrap,
            FontWeight = title ? FontWeight.SemiBold : FontWeight.Normal };
    private static Grid Card(Control content, bool hazard = false) => new()
    {
        Margin = new Thickness(0, 0, 7, 0),
        Children =
        {
            new IndustryChrome(hazard) { IsHitTestVisible = false },
            new Border { Child = content, Padding = new Thickness(16, 15, hazard ? 22 : 16, 14) }
        }
    };
    private static Button MakeButton(string text, Action click)
    {
        var button = new Button
        {
            Content = text, Background = IndustryChrome.ButtonFace, Foreground = White, BorderBrush = Steel,
            Template = IndustryChrome.ButtonTemplate,
            FontWeight = FontWeight.SemiBold, FontSize = 14, Padding = new Thickness(10, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4)
        };
        button.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsEffectivelyEnabledProperty || args.Property == IsPointerOverProperty)
                button.Opacity = !button.IsEffectivelyEnabled ? .38 : button.IsPointerOver ? .86 : 1;
        };
        button.Click += (_, _) => click();
        return button;
    }

    private static Button ConstructionButton(string text, Action click)
    {
        var button = MakeButton(text, click);
        button.Background = ConstructionColors.Background;
        button.Foreground = ConstructionColors.Text;
        return button;
    }
}
