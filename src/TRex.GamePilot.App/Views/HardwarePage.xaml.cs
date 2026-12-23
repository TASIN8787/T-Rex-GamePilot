using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;

namespace TRex.GamePilot.App.Views;

public sealed partial class HardwarePage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ISensorPollingService _pollingService;
    private readonly IHardwareProjectionService _projectionService;
    private readonly ISettingsStore _settingsStore;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private readonly List<MetricTile> _cpuKpiTiles = [];
    private readonly List<MetricTile> _gpuKpiTiles = [];
    private readonly List<MetricTile> _compatSummaryTiles = [];

    private HardwareSnapshot _snapshot;
    private string _activeTabKey = "overview";
    private string _compatCategoryFilter = "all";
    private bool _isSubscribed;
    private bool _suppressPresetEvent;
    private int _pendingUiUpdate;

    public HardwarePage(
        IWorkspacePageDataProvider dataProvider,
        ISensorPollingService pollingService,
        IHardwareProjectionService projectionService,
        ISettingsStore settingsStore,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _projectionService = projectionService ?? throw new ArgumentNullException(nameof(projectionService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _snapshot = BuildCurrentSnapshot();

        InitializeComponent();
        InitializeTabs();
        SyncPresetSelector();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        BindHeaderAndActiveSection();
    }

    public void SelectSubTab(string key)
    {
        SubNavBar.SelectTab(key);
    }

    public void OnNavigatedTo()
    {
        Subscribe();
        SyncPresetSelector();
        _snapshot = BuildCurrentSnapshot();
        BindHeaderAndActiveSection();
    }

    public void OnNavigatedFrom()
    {
        Unsubscribe();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isSubscribed)
        {
            return;
        }

        Subscribe();
        SyncPresetSelector();
        _snapshot = BuildCurrentSnapshot();
        BindHeaderAndActiveSection();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
    }

    private void Subscribe()
    {
        if (_isSubscribed || _dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        _isSubscribed = true;
        _pollingService.SnapshotUpdated += OnPollingSnapshotUpdated;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        _pollingService.SnapshotUpdated -= OnPollingSnapshotUpdated;
    }

    private void OnPollingSnapshotUpdated(object? sender, HardwarePollSnapshot snapshot)
    {
        if (!_isSubscribed)
        {
            return;
        }

        var dispatcher = DispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _pendingUiUpdate, 1) != 0)
        {
            return;
        }

        if (!dispatcher.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _pendingUiUpdate, 0);
            if (_isSubscribed)
            {
                _snapshot = BuildCurrentSnapshot();
                BindHeaderAndActiveSection();
            }
        }))
        {
            Interlocked.Exchange(ref _pendingUiUpdate, 0);
        }
    }

    private HardwareSnapshot BuildCurrentSnapshot()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return _dataProvider.GetHardware();
        }

        return _projectionService.ProjectHardware(
            _pollingService.LatestSnapshot,
            _pollingService.GetSensorHistory,
            _pollingService.ActivePreset,
            _pollingService.PollingInterval,
            _pollingService.IsRunning);
    }

    private void SyncPresetSelector()
    {
        _suppressPresetEvent = true;
        try
        {
            SamplingPresetCombo.SelectedIndex = (int)_pollingService.ActivePreset;
            SamplingPresetCombo.IsEnabled = !_dataProvider.IsDesignPreviewMode;
            RefreshSensorsButton.IsEnabled = !_dataProvider.IsDesignPreviewMode;
            RescanDevicesButton.IsEnabled = !_dataProvider.IsDesignPreviewMode;
        }
        finally
        {
            _suppressPresetEvent = false;
        }
    }

    private void InitializeTabs()
    {
        SubNavBar.SetTabs(
        [
            new("overview", "Hardware Overview"),
            new("cpu", "CPU"),
            new("gpu", "GPU"),
            new("memory", "Memory"),
            new("storage", "Storage"),
            new("motherboard", "Motherboard"),
            new("compatibility", "Sensor Compatibility"),
        ], "overview");

        SubNavBar.SelectionChanged += (_, key) => SwitchSection(key);
    }

    private void SwitchSection(string key)
    {
        _activeTabKey = key;
        OverviewSection.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
        CpuSection.Visibility = key == "cpu" ? Visibility.Visible : Visibility.Collapsed;
        GpuSection.Visibility = key == "gpu" ? Visibility.Visible : Visibility.Collapsed;
        MemorySection.Visibility = key == "memory" ? Visibility.Visible : Visibility.Collapsed;
        StorageSection.Visibility = key == "storage" ? Visibility.Visible : Visibility.Collapsed;
        MotherboardSection.Visibility = key == "motherboard" ? Visibility.Visible : Visibility.Collapsed;
        CompatibilitySection.Visibility = key == "compatibility" ? Visibility.Visible : Visibility.Collapsed;

        BindActiveSectionOnly();
    }

    private void BindHeaderAndActiveSection()
    {
        ProviderChip.Text = _snapshot.Header.StatusLabel;
        ProviderChip.Tone = _snapshot.Header.IsDesignPreview
            ? StatusChipTone.Info
            : StatusToneMapper.FromAvailability(_snapshot.Header.State);

        var refreshLabel = _snapshot.Header.LastRefreshLabel ?? "Not yet refreshed";
        LastRefreshText.Text = $"Updated {refreshLabel}";

        var showBanner = _snapshot.Header.IsDesignPreview || _snapshot.Header.State != DataAvailabilityState.Normal;
        ProviderBanner.Visibility = showBanner ? Visibility.Visible : Visibility.Collapsed;
        if (showBanner)
        {
            ProviderBanner.Title = _snapshot.Header.ProviderName;
            ProviderBanner.Message = _snapshot.Header.Message;
            ProviderBanner.Tone = _snapshot.Header.IsDesignPreview
                ? StatusChipTone.Info
                : StatusToneMapper.FromAvailability(_snapshot.Header.State);
        }

        BindActiveSectionOnly();
    }

    private void BindActiveSectionOnly()
    {
        switch (_activeTabKey)
        {
            case "overview":
                RenderInventoryGrid(InventoryFilterBox.Text);
                break;
            case "cpu":
                BindCpuSection();
                break;
            case "gpu":
                BindGpuSection();
                break;
            case "memory":
                MemoryHeaderText.Text = $"Hardware  >  {_snapshot.MemoryDeviceName ?? "Memory (RAM)"}";
                BindSensorList(
                    MemorySensorsPanel,
                    _snapshot.MemorySensors,
                    "No supported sensor data found",
                    "No physical or virtual memory sensors were returned by the active hardware provider.");
                break;
            case "storage":
                StorageHeaderText.Text = $"Hardware  >  {_snapshot.StorageSummaryName ?? "Storage"}";
                BindSensorList(
                    StorageDrivesPanel,
                    _snapshot.StorageDrives,
                    "No supported sensor data found",
                    "No fixed OS storage volumes or S.M.A.R.T. sensors were discovered in standard-user mode.");
                break;
            case "motherboard":
                MotherboardHeaderText.Text = $"Hardware  >  {_snapshot.MotherboardDeviceName ?? "Motherboard"}";
                BindSensorList(
                    MotherboardSensorsPanel,
                    _snapshot.MotherboardSensors,
                    "No supported sensor data found",
                    "No motherboard chipset, SuperIO or voltage sensors were exposed in standard-user mode.");
                break;
            case "compatibility":
                BindCompatibilitySection();
                break;
        }
    }

    private async void OnSamplingPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPresetEvent || _dataProvider.IsDesignPreviewMode || SamplingPresetCombo.SelectedIndex < 0)
        {
            return;
        }

        try
        {
            var preset = (MonitoringPreset)SamplingPresetCombo.SelectedIndex;
            var intervalMs = AppOptions.GetRecommendedIntervalMs(preset);
            _pollingService.SetPreset(preset, intervalMs);

            var current = await _settingsStore.LoadAsync();
            await _settingsStore.SaveAsync(current with
            {
                MonitoringPreset = preset,
                PollingIntervalMs = intervalMs,
            });

            _snapshot = BuildCurrentSnapshot();
            BindHeaderAndActiveSection();
            _toastService.Show(
                "Sampling Cadence Updated",
                $"Coordinated hardware polling set to {preset} ({intervalMs} ms) and saved locally.",
                DiagnosticSeverity.Healthy);
        }
        catch (Exception ex)
        {
            _toastService.Show("Sampling Update Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private async void OnRefreshSensorsClick(object sender, RoutedEventArgs e)
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        RefreshSensorsButton.IsEnabled = false;
        try
        {
            await _pollingService.PollOnceAsync();
            _snapshot = BuildCurrentSnapshot();
            BindHeaderAndActiveSection();
            _toastService.Show(
                "Hardware Sensors Refreshed",
                $"Updated readings from {_pollingService.LatestSnapshot.ProviderName}.",
                DiagnosticSeverity.Healthy);
        }
        catch (Exception ex)
        {
            _toastService.Show("Sensor Refresh Failed", ex.Message, DiagnosticSeverity.Warning);
        }
        finally
        {
            RefreshSensorsButton.IsEnabled = true;
        }
    }

    private async void OnRescanDevicesClick(object sender, RoutedEventArgs e)
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        RescanDevicesButton.IsEnabled = false;
        try
        {
            var rescan = await _pollingService.RefreshDevicesAsync();
            await _pollingService.PollOnceAsync();
            _snapshot = BuildCurrentSnapshot();
            BindHeaderAndActiveSection();

            if (rescan.IsSuccess && rescan.Value is not null)
            {
                _toastService.Show(
                    "Hardware Re-Scan Complete",
                    $"Enumerated {rescan.Value.Count} hardware node(s) in read-only mode.",
                    DiagnosticSeverity.Healthy);
            }
            else
            {
                _toastService.Show(
                    "Hardware Re-Scan Notice",
                    rescan.Error?.Message ?? "Hardware provider could not re-enumerate devices.",
                    DiagnosticSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            _toastService.Show("Hardware Re-Scan Failed", ex.Message, DiagnosticSeverity.Warning);
        }
        finally
        {
            RescanDevicesButton.IsEnabled = true;
        }
    }

    private void OnInventoryFilterChanged(object sender, TextChangedEventArgs e)
    {
        RenderInventoryGrid(InventoryFilterBox.Text);
    }

    private void RenderInventoryGrid(string filter)
    {
        InventoryGrid.Children.Clear();
        InventoryGrid.RowDefinitions.Clear();

        var trimmed = filter.Trim();
        var cards = string.IsNullOrEmpty(trimmed)
            ? _snapshot.InventoryCards
            : _snapshot.InventoryCards.Where(c =>
                c.CategoryLabel.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.DeviceName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.SummaryLine.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

        if (cards.Count == 0)
        {
            InventoryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var empty = new EmptyStateView
            {
                IconGlyph = "\uE721",
                Title = "No Matching Hardware Category",
                Description = $"No monitored category matched \"{trimmed}\". Clear the filter to inspect all 7 component categories.",
            };
            Grid.SetColumnSpan(empty, 3);
            InventoryGrid.Children.Add(empty);
            return;
        }

        var rows = (int)Math.Ceiling(cards.Count / 3.0);
        for (var r = 0; r < rows; r++)
        {
            InventoryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var surface = CreateInventoryCard(card);
            Grid.SetRow(surface, i / 3);
            Grid.SetColumn(surface, i % 3);
            InventoryGrid.Children.Add(surface);
        }
    }

    private SurfaceCard CreateInventoryCard(HardwareComponentCard card)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            Text = card.DeviceName,
            Style = (Style)Application.Current.Resources["CardTitleTextStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(new TextBlock
        {
            Text = card.SummaryLine,
            Style = (Style)Application.Current.Resources["BodyTextStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(new TextBlock
        {
            Text = card.DetailLine,
            Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            TextWrapping = TextWrapping.Wrap,
        });

        var inspectBtn = new Button
        {
            Content = $"Inspect {card.CategoryLabel}",
            Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0),
        };
        inspectBtn.Click += (_, _) => NavigateToCategory(card.Category);
        body.Children.Add(inspectBtn);

        return new SurfaceCard
        {
            Title = card.CategoryLabel,
            IconGlyph = card.IconGlyph,
            HeaderRight = new StatusChip
            {
                Text = card.StatusText,
                Tone = _snapshot.Header.IsDesignPreview ? StatusChipTone.Info : StatusToneMapper.FromAvailability(card.State),
            },
            CardContent = body,
        };
    }

    private void NavigateToCategory(HardwareCategory category)
    {
        switch (category)
        {
            case HardwareCategory.Processor:
                SubNavBar.SelectTab("cpu");
                break;
            case HardwareCategory.Graphics:
                SubNavBar.SelectTab("gpu");
                break;
            case HardwareCategory.Memory:
                SubNavBar.SelectTab("memory");
                break;
            case HardwareCategory.Storage:
                SubNavBar.SelectTab("storage");
                break;
            case HardwareCategory.Motherboard:
                SubNavBar.SelectTab("motherboard");
                break;
            case HardwareCategory.Cooling:
                _navigationService.NavigateTo(NavigationRoute.Cooling);
                break;
            default:
                SubNavBar.SelectTab("compatibility");
                break;
        }
    }

    private void BindCpuSection()
    {
        CpuHeaderText.Text = _snapshot.CpuName;

        var coresTile = _snapshot.CpuKpis.FirstOrDefault(k => k.Id == "cpu-cores");
        var threadsTile = _snapshot.CpuKpis.FirstOrDefault(k => k.Id == "cpu-threads");
        var specParts = new List<string>(3);
        if (coresTile is not null && coresTile.PrimaryValue != "—")
        {
            var unitWord = string.Equals(coresTile.Unit, "cores", StringComparison.OrdinalIgnoreCase)
                ? "physical cores"
                : "monitored cores";
            specParts.Add($"{coresTile.PrimaryValue} {unitWord}");
        }

        if (threadsTile is not null && threadsTile.PrimaryValue != "—")
        {
            specParts.Add($"{threadsTile.PrimaryValue} logical threads");
        }

        if (coresTile is not null &&
            !string.IsNullOrWhiteSpace(coresTile.FooterLine) &&
            !coresTile.FooterLine.StartsWith("Source:", StringComparison.OrdinalIgnoreCase))
        {
            specParts.Add(coresTile.FooterLine);
        }

        CpuSpecStripText.Text = string.Join("  •  ", specParts);

        var liveCpuKpis = _snapshot.CpuKpis
            .Where(k => k.Id is not ("cpu-cores" or "cpu-threads"))
            .ToList();
        PopulateKpiGridInPlace(CpuKpiGrid, _cpuKpiTiles, liveCpuKpis, MetricAccentTone.Lime, columns: 4);

        CpuCoresContainer.Children.Clear();
        if (_snapshot.CpuCoreLoads.Count == 0)
        {
            CpuCoresContainer.Children.Add(new TextBlock
            {
                Text = "No supported sensor data found for per-core utilization.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            });
        }
        else
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var resources = Application.Current.Resources;
            foreach (var core in _snapshot.CpuCoreLoads)
            {
                var item = new StackPanel { Spacing = 4, Width = 58 };
                item.Children.Add(new TextBlock
                {
                    Text = core.LoadPercent.HasValue
                        ? $"{core.LoadPercent.Value.ToString("0", CultureInfo.InvariantCulture)}%"
                        : "—",
                    Style = (Style)resources["CaptionTextStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                var bar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = core.LoadPercent ?? 0,
                    IsIndeterminate = false,
                    Foreground = (Brush)resources["AccentLimeBrush"],
                };
                AutomationProperties.SetName(
                    bar,
                    core.LoadPercent.HasValue
                        ? $"{core.Label}: {core.LoadPercent.Value.ToString("0", CultureInfo.InvariantCulture)}%"
                        : $"{core.Label}: Unavailable");
                item.Children.Add(bar);
                item.Children.Add(new TextBlock
                {
                    Text = core.Label,
                    Style = (Style)resources["CaptionTextStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
                panel.Children.Add(item);
            }

            CpuCoresContainer.Children.Add(panel);
        }

        BindChart(CpuLoadChart, _snapshot.CpuLoadChart);
        BindChart(CpuTempChart, _snapshot.CpuTempChart);
        BindSensorList(
            CpuSensorsPanel,
            _snapshot.CpuSensors,
            "No supported sensor data found",
            "No CPU sensors were exposed by the active hardware telemetry provider.");
    }

    private void BindGpuSection()
    {
        GpuHeaderText.Text = _snapshot.GpuName;
        PopulateKpiGridInPlace(GpuKpiGrid, _gpuKpiTiles, _snapshot.GpuKpis, MetricAccentTone.Blue);
        BindChart(GpuLoadChart, _snapshot.GpuLoadVramChart);
        BindChart(GpuTempChart, _snapshot.GpuTempChart);
        BindSensorList(
            GpuSensorsPanel,
            _snapshot.GpuSensors,
            "No supported sensor data found",
            "No GPU sensors were exposed by the active graphics telemetry provider.");
    }

    private void BindCompatibilitySection()
    {
        var summary = _snapshot.CompatibilitySummary ?? ComputeFallbackSummary(_snapshot.CompatibilityEntries);

        var summaryMetrics = new List<MetricSnapshot>
        {
            new("compat-avail", "Available", "Actively reporting", "\uE73E",
                summary.AvailableCount.ToString(CultureInfo.InvariantCulture), "sensors",
                "Valid read-only telemetry", summary.ProviderCapabilitiesNote,
                summary.AvailableCount > 0 ? "LIVE" : "NONE",
                summary.AvailableCount > 0 ? DataAvailabilityState.Normal : DataAvailabilityState.Unavailable, []),
            new("compat-unavail", "Unavailable", "Standard-user", "\uE946",
                summary.UnavailableCount.ToString(CultureInfo.InvariantCulture), "sensors",
                "Omitted or restricted (never 0)", "Requires hardware / elevation",
                summary.UnavailableCount > 0 ? "HONEST GAP" : "NONE",
                DataAvailabilityState.Unavailable, []),
            new("compat-unsup", "Unsupported", "Hardware / policy", "\uE7BA",
                summary.UnsupportedCount.ToString(CultureInfo.InvariantCulture), "items",
                "Unsupported or read-only policy", "Direct control writes disabled",
                "READ-ONLY",
                summary.UnsupportedCount > 0 ? DataAvailabilityState.Unsupported : DataAvailabilityState.Normal, []),
            new("compat-err", "Errors / Stale", "Fault isolation", "\uEA39",
                summary.ErrorOrStaleCount.ToString(CultureInfo.InvariantCulture), "items",
                summary.ErrorOrStaleCount == 0 ? "No sensor read errors" : "Invalid, read-error or stale",
                $"Discovered devices: {summary.TotalDevicesDiscovered}",
                summary.ErrorOrStaleCount == 0 ? "CLEAN" : "ATTENTION",
                summary.ErrorOrStaleCount == 0 ? DataAvailabilityState.Normal : DataAvailabilityState.Error, []),
        };

        if (_compatSummaryTiles.Count != 4)
        {
            CompatibilitySummaryGrid.Children.Clear();
            _compatSummaryTiles.Clear();
            for (var i = 0; i < 4; i++)
            {
                var tile = new MetricTile();
                Grid.SetColumn(tile, i);
                CompatibilitySummaryGrid.Children.Add(tile);
                _compatSummaryTiles.Add(tile);
            }
        }

        for (var i = 0; i < 4; i++)
        {
            var m = summaryMetrics[i];
            var tile = _compatSummaryTiles[i];
            tile.Apply(
                title: m.Title,
                deviceSubtitle: m.Subtitle,
                iconGlyph: m.IconGlyph,
                primaryValue: m.PrimaryValue,
                secondaryValue: m.Unit,
                statusText: m.StatusText,
                statusTone: StatusToneMapper.FromAvailability(m.State),
                accentTone: i == 0 ? MetricAccentTone.Lime : MetricAccentTone.Neutral,
                trendHint: m.SecondaryLine,
                footerDetail: m.FooterLine);
        }

        UpdateCompatibilityFilterButtonStyles();
        RenderFilteredCompatibilityEntries();
    }

    private void OnCompatFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            _compatCategoryFilter = tag;
            UpdateCompatibilityFilterButtonStyles();
            RenderFilteredCompatibilityEntries();
        }
    }

    private void OnCompatibilitySearchChanged(object sender, TextChangedEventArgs e)
    {
        RenderFilteredCompatibilityEntries();
    }

    private void UpdateCompatibilityFilterButtonStyles()
    {
        var primary = (Style)Application.Current.Resources["PrimaryActionButtonStyle"];
        var secondary = (Style)Application.Current.Resources["SecondaryActionButtonStyle"];

        CompatAllBtn.Style = _compatCategoryFilter == "all" ? primary : secondary;
        CompatAvailableBtn.Style = _compatCategoryFilter == "available" ? primary : secondary;
        CompatUnavailableBtn.Style = _compatCategoryFilter == "unavailable" ? primary : secondary;
        CompatUnsupportedBtn.Style = _compatCategoryFilter == "unsupported" ? primary : secondary;
        CompatErrorsBtn.Style = _compatCategoryFilter == "errors" ? primary : secondary;
    }

    private void RenderFilteredCompatibilityEntries()
    {
        var query = CompatibilitySearchBox.Text.Trim();
        var filtered = _snapshot.CompatibilityEntries.Where(entry =>
        {
            var matchesCategory = _compatCategoryFilter switch
            {
                "available" => entry.State == DataAvailabilityState.Normal,
                "unavailable" => entry.State is DataAvailabilityState.Unavailable or DataAvailabilityState.PermissionRequired,
                "unsupported" => entry.State == DataAvailabilityState.Unsupported,
                "errors" => entry.State is DataAvailabilityState.Error or DataAvailabilityState.Stale,
                _ => true,
            };

            if (!matchesCategory)
            {
                return false;
            }

            if (string.IsNullOrEmpty(query))
            {
                return true;
            }

            return entry.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.DeviceName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (entry.DetailNote?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
        }).ToList();

        CompatibilityCard.Subtitle = $"Showing {filtered.Count} of {_snapshot.CompatibilityEntries.Count} sensor compatibility entries";

        BindSensorList(
            CompatibilityPanel,
            filtered,
            "No supported sensor data found",
            string.IsNullOrEmpty(query)
                ? $"No sensor records belong to the '{_compatCategoryFilter}' compatibility category."
                : $"No sensor records matched \"{query}\" in the '{_compatCategoryFilter}' category.");
    }

    private void PopulateKpiGridInPlace(Grid grid, List<MetricTile> cache, IReadOnlyList<MetricSnapshot> items, MetricAccentTone accent, int columns = 3)
    {
        var cols = Math.Max(1, columns);
        if (cache.Count != items.Count)
        {
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            cache.Clear();

            var rows = (int)Math.Ceiling(items.Count / (double)cols);
            for (var r = 0; r < rows; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (var i = 0; i < items.Count; i++)
            {
                var tile = new MetricTile();
                Grid.SetRow(tile, i / cols);
                Grid.SetColumn(tile, i % cols);
                grid.Children.Add(tile);
                cache.Add(tile);
            }
        }

        for (var i = 0; i < items.Count; i++)
        {
            var m = items[i];
            var tile = cache[i];
            tile.Apply(
                title: m.Title,
                deviceSubtitle: m.Subtitle,
                iconGlyph: m.IconGlyph,
                primaryValue: m.PrimaryValue,
                secondaryValue: m.Unit,
                statusText: m.StatusText,
                statusTone: _snapshot.Header.IsDesignPreview ? StatusChipTone.Info : StatusToneMapper.FromAvailability(m.State),
                accentTone: i == 0 ? accent : MetricAccentTone.Neutral,
                trendHint: m.SecondaryLine,
                footerDetail: m.FooterLine,
                sparklinePoints: m.SparklinePoints);
        }
    }

    private void BindChart(TelemetryChartFrame chart, ChartSeriesSnapshot data)
    {
        if (!_snapshot.Header.IsDesignPreview)
        {
            var windowSeconds = Math.Max(30, (int)Math.Round(_pollingService.PollingInterval.TotalSeconds * 60));
            chart.SetTimeWindowSeconds(windowSeconds);
        }

        chart.ApplyMetadata(
            data.Title,
            data.PrimaryLabel,
            data.SecondaryLabel,
            data.UnitSuffix,
            data.EmptyMessage);
        chart.SetSeries(data.PrimaryPoints, data.SecondaryPoints);
    }

    private static HardwareCompatibilitySummary ComputeFallbackSummary(IReadOnlyList<SensorReadingSnapshot> entries)
    {
        var available = entries.Count(e => e.State == DataAvailabilityState.Normal);
        var unavailable = entries.Count(e => e.State is DataAvailabilityState.Unavailable or DataAvailabilityState.PermissionRequired);
        var unsupported = entries.Count(e => e.State == DataAvailabilityState.Unsupported);
        var errors = entries.Count(e => e.State is DataAvailabilityState.Error or DataAvailabilityState.Stale);
        return new HardwareCompatibilitySummary(available, unavailable, unsupported, errors, 0, "Provider capability summary.");
    }

    private static void BindSensorList(StackPanel host, IReadOnlyList<SensorReadingSnapshot> sensors, string emptyTitle, string emptyDesc)
    {
        if (sensors.Count == 0)
        {
            host.Children.Clear();
            host.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE9CA",
                Title = emptyTitle,
                Description = emptyDesc,
                StatusText = "UNAVAILABLE",
                StatusTone = StatusChipTone.Neutral,
            });
            return;
        }

        // Reuse existing SensorRow controls in-place on live ticks to avoid destroying/recreating visual trees every 2s.
        var canReuseInPlace = host.Children.Count == sensors.Count;
        if (canReuseInPlace)
        {
            for (var i = 0; i < sensors.Count; i++)
            {
                if (host.Children[i] is not SensorRow)
                {
                    canReuseInPlace = false;
                    break;
                }
            }
        }

        if (!canReuseInPlace)
        {
            host.Children.Clear();
            for (var i = 0; i < sensors.Count; i++)
            {
                host.Children.Add(new SensorRow());
            }
        }

        for (var i = 0; i < sensors.Count; i++)
        {
            var s = sensors[i];
            var row = (SensorRow)host.Children[i];
            var detailSuffix = string.IsNullOrWhiteSpace(s.DetailNote) ? string.Empty : $"  •  {s.DetailNote}";
            row.IconGlyph = s.IconGlyph;
            row.Label = s.Label;
            row.SourceLabel = $"{s.Source}  •  {s.State}{detailSuffix}";
            row.ValueDisplay = s.ValueDisplay;
            row.Unit = s.Unit;
        }
    }
}
