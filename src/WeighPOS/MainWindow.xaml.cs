using System;
using System.IO;
using System.Threading;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WeighPOS.Data;
using WeighPOS.Services;

namespace WeighPOS;

/// <summary>
/// Interaction logic for MainWindow.xaml (UI spike: in-memory sample catalog filter and preview).
/// </summary>
public partial class MainWindow : Window, INotifyPropertyChanged
{
    private const long SimulatedNetMilligrams = 1_250_000L;
    private const long MilligramsPerKilogram = 1_000_000L;
    private static readonly CultureInfo InrCulture = CultureInfo.GetCultureInfo("en-IN");

    private readonly IReadOnlyList<SampleCatalogItem> _allSampleItems =
    [
        new("tomato", "Tomato (Sample)", SampleSellMode.Weight, "Weight (kg/g)", "PLU placeholder · Weight", 6_000L, "₹60.00 / kg (Example)"),
        new("rice", "Rice (Sample)", SampleSellMode.Weight, "Weight (kg/g)", "PLU placeholder · Weight", null, "Rate TBD (Placeholder)"),
        new("apple", "Apple (Sample)", SampleSellMode.Weight, "Weight (kg/g)", "PLU placeholder · Weight", null, "Rate TBD (Placeholder)"),
        new("onion", "Onion (Sample)", SampleSellMode.Weight, "Weight (kg/g)", "PLU placeholder · Weight", null, "Rate TBD (Placeholder)"),
        new("cashew", "Cashew (Sample)", SampleSellMode.Weight, "Weight (kg/g)", "PLU placeholder · Weight", null, "Rate TBD (Placeholder)"),
        new("packaged", "Packaged item (Placeholder)", SampleSellMode.Count, "Count (piece/pack)", "Barcode · Count mode", null, "Price TBD (Placeholder)")
    ];

    private string _searchQuery = string.Empty;
    private SampleSellModeFilter _activeSellModeFilter = SampleSellModeFilter.All;
    private SampleCatalogItem _activePreviewItem;
    private SampleCatalogItem? _selectedCatalogItem;

    private FileSystemWatcher? _reactWatcher;
    private Timer? _reloadTimer;
    private BridgeMessageHandler? _bridgeHandler;

    public MainWindow()
    {
        _activePreviewItem = _allSampleItems[0];
        _selectedCatalogItem = _allSampleItems[0];

        InitializeComponent();
        DataContext = this;
        ApplyCatalogFilter();

        // ── Initialise SQLite database (migrations run automatically) ──
        using var db = new WeighPOSDbContext(new DbContextOptionsBuilder<WeighPOSDbContext>()
            .UseSqlite($"Data Source={WeighPOSDbContext.DatabasePath}")
            .Options);
        db.Database.Migrate();

        // ── Cache-buster: force WebView2 to fetch fresh from Vite dev server on every run ──
        ReactWebView.Source = new Uri($"http://localhost:5173?v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");

        // ── Wire up WebView2 bridge once the core is initialized ──
        ReactWebView.NavigationCompleted += ReactWebView_NavigationCompleted;

        // Auto-refresh WebView2 when React source files change (Vite hot-reload)
        StartReactWatcher();
    }

    private async void ReactWebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess) return;
        var core = ReactWebView.CoreWebView2;
        if (core == null) return;

        // Ensure the bridge is set up only once
        if (_bridgeHandler == null)
        {
            var productService = new ProductService(dbContext());
            _bridgeHandler = new BridgeMessageHandler(core, productService);
        }
    }

    private WeighPOSDbContext dbContext() =>
        new(new DbContextOptionsBuilder<WeighPOSDbContext>()
            .UseSqlite($"Data Source={WeighPOSDbContext.DatabasePath}")
            .Options);

    private void StartReactWatcher()
    {
        var reactSrc = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\SmartWeighing\smartweighing-ui\src"));
        if (!Directory.Exists(reactSrc)) return;

        _reactWatcher = new FileSystemWatcher(reactSrc)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
            EnableRaisingEvents = true
        };
        _reactWatcher.Changed += OnReactFileChanged;
        _reactWatcher.Created += OnReactFileChanged;
        _reactWatcher.Deleted += OnReactFileChanged;
    }

    private void OnReactFileChanged(object sender, FileSystemEventArgs e)
    {
        // Debounce: Vite writes multiple files on a single edit
        _reloadTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _reloadTimer = new Timer(_ =>
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    ReactWebView.Source = new Uri($"http://localhost:5173?v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
                }
                catch
                {
                    // WebView2 may not be initialized yet; ignore
                }
            });
        }, null, 800, Timeout.Infinite);
    }

    protected override void OnClosed(EventArgs e)
    {
        _reloadTimer?.Dispose();
        _reactWatcher?.Dispose();
        base.OnClosed(e);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<SampleCatalogItem> FilteredItems { get; } = [];

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (string.Equals(_searchQuery, value, StringComparison.Ordinal))
            {
                return;
            }

            _searchQuery = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ClearSearchVisibility));
            ApplyCatalogFilter();
        }
    }

    public SampleCatalogItem? SelectedCatalogItem
    {
        get => _selectedCatalogItem;
        set
        {
            if (Equals(_selectedCatalogItem, value))
            {
                return;
            }

            _selectedCatalogItem = value;
            OnPropertyChanged();

            if (value is not null)
            {
                _activePreviewItem = value;
                NotifyPreviewProperties();
            }
        }
    }

    public bool IsAllFilterSelected => _activeSellModeFilter == SampleSellModeFilter.All;
    public bool IsWeightFilterSelected => _activeSellModeFilter == SampleSellModeFilter.Weight;
    public bool IsCountFilterSelected => _activeSellModeFilter == SampleSellModeFilter.Count;
    public bool IsPrepackFilterSelected => _activeSellModeFilter == SampleSellModeFilter.Prepack;

    public Visibility ClearSearchVisibility =>
        string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility CatalogGridVisibility =>
        FilteredItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyFilterVisibility =>
        FilteredItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string MatchCountLabel =>
        $"{FilteredItems.Count} of {_allSampleItems.Count} shown";

    public string PreviewItemName => _activePreviewItem.Name;

    public string PreviewSellModeBadge => _activePreviewItem.SellModeLabel;

    public string PreviewRateDisplay => _activePreviewItem.RateDisplay;

    public string PreviewLineTotalDisplay
    {
        get
        {
            if (_activePreviewItem.SellMode == SampleSellMode.Weight &&
                _activePreviewItem.UnitRatePaisePerKg is long unitRatePaisePerKg)
            {
                long linePaise = ComputeExactWeightedPaise(SimulatedNetMilligrams, unitRatePaisePerKg);
                decimal rupees = linePaise / 100m;
                return string.Format(InrCulture, "₹{0:N2}", rupees);
            }

            return "TBD";
        }
    }

    public string PreviewArithmeticNote
    {
        get
        {
            if (_activePreviewItem.SellMode == SampleSellMode.Count)
            {
                return "Count-mode placeholder (not scale-priced)";
            }

            if (_activePreviewItem.UnitRatePaisePerKg is not null)
            {
                return "Placeholder arithmetic only (not captured)";
            }

            return "Rate not set — placeholder item only";
        }
    }

    private void SellModeChip_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        SampleSellModeFilter nextFilter = tag switch
        {
            "Weight" => SampleSellModeFilter.Weight,
            "Count" => SampleSellModeFilter.Count,
            "Prepack" => SampleSellModeFilter.Prepack,
            _ => SampleSellModeFilter.All
        };

        if (_activeSellModeFilter == nextFilter)
        {
            return;
        }

        _activeSellModeFilter = nextFilter;
        NotifyFilterProperties();
        ApplyCatalogFilter();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchQuery = string.Empty;
        SearchInputBox.Focus();
    }

    private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        _searchQuery = string.Empty;
        _activeSellModeFilter = SampleSellModeFilter.All;
        OnPropertyChanged(nameof(SearchQuery));
        OnPropertyChanged(nameof(ClearSearchVisibility));
        NotifyFilterProperties();
        ApplyCatalogFilter();
        SearchInputBox.Focus();
    }

    private void ApplyCatalogFilter()
    {
        string trimmedQuery = _searchQuery.Trim();

        FilteredItems.Clear();
        foreach (SampleCatalogItem item in _allSampleItems)
        {
            if (!MatchesSellMode(item, _activeSellModeFilter))
            {
                continue;
            }

            if (!MatchesQuery(item, trimmedQuery))
            {
                continue;
            }

            FilteredItems.Add(item);
        }

        SelectedCatalogItem = FilteredItems.Contains(_activePreviewItem) ? _activePreviewItem : null;

        OnPropertyChanged(nameof(CatalogGridVisibility));
        OnPropertyChanged(nameof(EmptyFilterVisibility));
        OnPropertyChanged(nameof(MatchCountLabel));
    }

    private static bool MatchesSellMode(SampleCatalogItem item, SampleSellModeFilter filter) =>
        filter switch
        {
            SampleSellModeFilter.All => true,
            SampleSellModeFilter.Weight => item.SellMode == SampleSellMode.Weight,
            SampleSellModeFilter.Count => item.SellMode == SampleSellMode.Count,
            SampleSellModeFilter.Prepack => item.SellMode == SampleSellMode.Prepack,
            _ => true
        };

    private static bool MatchesQuery(SampleCatalogItem item, string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        return item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.SellModeLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static long ComputeExactWeightedPaise(long netMilligrams, long ratePaisePerKg)
    {
        decimal exactPaise = ((decimal)netMilligrams * ratePaisePerKg) / MilligramsPerKilogram;
        return (long)decimal.Round(exactPaise, 0, MidpointRounding.AwayFromZero);
    }

    private void NotifyFilterProperties()
    {
        OnPropertyChanged(nameof(IsAllFilterSelected));
        OnPropertyChanged(nameof(IsWeightFilterSelected));
        OnPropertyChanged(nameof(IsCountFilterSelected));
        OnPropertyChanged(nameof(IsPrepackFilterSelected));
    }

    private void NotifyPreviewProperties()
    {
        OnPropertyChanged(nameof(PreviewItemName));
        OnPropertyChanged(nameof(PreviewSellModeBadge));
        OnPropertyChanged(nameof(PreviewRateDisplay));
        OnPropertyChanged(nameof(PreviewLineTotalDisplay));
        OnPropertyChanged(nameof(PreviewArithmeticNote));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private enum SampleSellModeFilter
    {
        All,
        Weight,
        Count,
        Prepack
    }

    public enum SampleSellMode
    {
        Weight,
        Count,
        Prepack
    }

    public sealed record SampleCatalogItem(
        string Id,
        string Name,
        SampleSellMode SellMode,
        string SellModeLabel,
        string Subtitle,
        long? UnitRatePaisePerKg,
        string RateDisplay);
}