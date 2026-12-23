using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure.Performance;

namespace TRex.GamePilot.App.Views;

public sealed partial class PerformancePage : UserControl, IActivatablePage
{
    private static readonly int[] SnapshotIntervalChoices = [2, 5, 10, 15, 30];

    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly IPerformanceSessionService _performanceService;
    private readonly ISensorPollingService _pollingService;
    private readonly ISettingsStore _settingsStore;
    private readonly IFilePickerService _filePickerService;
    private readonly IAppDialogService _dialogService;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private readonly List<MetricTile> _liveMetricTiles = [];
    private readonly PerformanceSnapshot? _previewSnapshot;
    private readonly bool _isDesignPreview;

    private bool _isInitialized;
    private bool _isActive;
    private bool _suppressEvents;
    private int _liveRenderQueued;

    private PerformanceTimeWindow _selectedWindow = PerformanceTimeWindow.Minutes5;
    private AppOptions _options = new();
    private DatabaseHealthSnapshot _dbHealth;
    private IReadOnlyList<PersistedGamingSessionRecord> _sessions = [];
    private PersistedGamingSessionRecord? _selectedSession;
    private IReadOnlyList<PersistedPerformanceSnapshotRecord> _selectedSessionSnapshots = [];

    public PerformancePage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        IPerformanceSessionService performanceService,
        ISensorPollingService pollingService,
        ISettingsStore settingsStore,
        IFilePickerService filePickerService,
        IAppDialogService dialogService,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _performanceService = performanceService ?? throw new ArgumentNullException(nameof(performanceService));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _isDesignPreview = _dataProvider.IsDesignPreviewMode;
        _dbHealth = _databaseService.CurrentHealth;
        if (_isDesignPreview)
        {
            _previewSnapshot = _dataProvider.GetPerformance();
        }

        InitializeComponent();
        InitializeTabsAndControls();
        _isInitialized = true;

        if (_isDesignPreview && _previewSnapshot is not null)
        {
            BindDesignPreview(_previewSnapshot);
        }
        else
        {
            InitializeLiveMetricTiles();
            RenderLiveSection();
            RenderPresentMonSection();
            RenderDataManagementSection();
        }
    }

    public void SelectSubTab(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var normalized = key.Trim().ToLowerInvariant() switch
        {
            "live" => "live",
            "sessions" => "sessions",
            "detail" or "details" => "detail",
            "compare" or "comparisons" => "compare",
            "data" or "export" or "storage" => "data",
            _ => "live",
        };

        SubNavBar.SelectTab(normalized);
        ApplySubTabVisibility(normalized);
    }

    public void OnNavigatedTo()
    {
        if (_isDesignPreview || _isActive)
        {
            return;
        }

        _isActive = true;
        _performanceService.LiveSampleRecorded += OnLiveSampleRecorded;
        _performanceService.ActiveSessionChanged += OnActiveSessionChanged;
        _performanceService.SessionsChanged += OnSessionsChanged;

        RenderLiveSection();
        RenderPresentMonSection();
        _ = LoadPersistedStateAsync();
    }

    public void OnNavigatedFrom()
    {
        if (!_isActive)
        {
            return;
        }

        _isActive = false;
        _performanceService.LiveSampleRecorded -= OnLiveSampleRecorded;
        _performanceService.ActiveSessionChanged -= OnActiveSessionChanged;
        _performanceService.SessionsChanged -= OnSessionsChanged;
    }

    private void InitializeTabsAndControls()
    {
        SubNavBar.SetTabs(
        [
            new("live", "Live Performance"),
            new("sessions", "Gaming Sessions"),
            new("detail", "Session Details"),
            new("compare", "Comparisons"),
            new("data", "Export & Storage"),
        ], "live");
        SubNavBar.SelectionChanged += (_, key) => ApplySubTabVisibility(key);

        WindowRangeBar.SetTabs(
        [
            new("30s", "30s"),
            new("1m", "1m"),
            new("5m", "5m"),
            new("15m", "15m"),
            new("session", "Session"),
        ], "5m");
        WindowRangeBar.SelectionChanged += (_, key) =>
        {
            if (!_isInitialized || _isDesignPreview)
            {
                return;
            }

            _selectedWindow = key switch
            {
                "30s" => PerformanceTimeWindow.Seconds30,
                "1m" => PerformanceTimeWindow.Minute1,
                "5m" => PerformanceTimeWindow.Minutes5,
                "15m" => PerformanceTimeWindow.Minutes15,
                "session" => PerformanceTimeWindow.CurrentSession,
                _ => PerformanceTimeWindow.Minutes5,
            };
            RenderLiveSection();
        };

        _suppressEvents = true;
        try
        {
            SnapshotIntervalCombo.ItemsSource = SnapshotIntervalChoices.Select(s => $"Every {s} seconds").ToList();
            SnapshotIntervalCombo.SelectedIndex = Math.Max(0, Array.IndexOf(SnapshotIntervalChoices, _options.SessionSnapshotIntervalSeconds));
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ApplySubTabVisibility(string key)
    {
        LiveSection.Visibility = key == "live" ? Visibility.Visible : Visibility.Collapsed;
        SessionsSection.Visibility = key == "sessions" ? Visibility.Visible : Visibility.Collapsed;
        SessionDetailSection.Visibility = key == "detail" ? Visibility.Visible : Visibility.Collapsed;
        ComparisonSection.Visibility = key == "compare" ? Visibility.Visible : Visibility.Collapsed;
        DataManagementSection.Visibility = key == "data" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InitializeLiveMetricTiles()
    {
        LiveKpiGrid.Children.Clear();
        LiveKpiGrid.RowDefinitions.Clear();
        _liveMetricTiles.Clear();

        LiveKpiGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        LiveKpiGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var defs = new (string Title, string Sub, string Glyph, MetricAccentTone Accent)[]
        {
            ("CPU Utilization", "Processor package load", "\uE950", MetricAccentTone.Lime),
            ("GPU Utilization", "3D graphics engine", "\uE7F4", MetricAccentTone.Blue),
            ("Physical Memory", "System RAM in use", "\uE964", MetricAccentTone.Neutral),
            ("GPU Memory", "VRAM & shared memory", "\uE964", MetricAccentTone.Neutral),
            ("Cooling Fans", "Highest active fan RPM", "\uE9CA", MetricAccentTone.Neutral),
            ("Network Download", "Active network adapter", "\uE701", MetricAccentTone.Neutral),
        };

        for (var i = 0; i < defs.Length; i++)
        {
            var tile = new MetricTile
            {
                Title = defs[i].Title,
                DeviceSubtitle = defs[i].Sub,
                IconGlyph = defs[i].Glyph,
                AccentTone = defs[i].Accent,
                PrimaryValue = "—",
                SecondaryValue = string.Empty,
                StatusText = string.Empty,
                StatusTone = StatusChipTone.Neutral,
                TrendHint = "Waiting for sample",
                FooterDetail = "Live feed",
            };

            Grid.SetRow(tile, i / 3);
            Grid.SetColumn(tile, i % 3);
            LiveKpiGrid.Children.Add(tile);
            _liveMetricTiles.Add(tile);
        }
    }

    private void OnLiveSampleRecorded(object? sender, TelemetrySamplePoint e)
    {
        QueueLiveRender();
    }

    private void OnActiveSessionChanged(object? sender, ActiveRecordingSessionState? e)
    {
        QueueLiveRender();
    }

    private void OnSessionsChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isActive)
            {
                _ = LoadPersistedStateAsync();
            }
        });
    }

    private void QueueLiveRender()
    {
        if (!_isActive || Interlocked.Exchange(ref _liveRenderQueued, 1) != 0)
        {
            return;
        }

        var dispatcher = DispatcherQueue;
        if (dispatcher is null || !dispatcher.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _liveRenderQueued, 0);
            if (_isActive)
            {
                RenderLiveSection();
            }
        }))
        {
            Interlocked.Exchange(ref _liveRenderQueued, 0);
        }
    }

    private async Task LoadPersistedStateAsync()
    {
        if (_isDesignPreview)
        {
            return;
        }

        try
        {
            if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
            {
                await _databaseService.InitializeAsync();
            }

            _options = await _settingsStore.LoadAsync();
            var healthResult = await _databaseService.GetHealthAsync();
            _dbHealth = healthResult.IsSuccess && healthResult.Value is not null
                ? healthResult.Value
                : _databaseService.CurrentHealth;

            _sessions = await _performanceService.GetRecentSessionsAsync(100);

            if (_selectedSession is not null)
            {
                _selectedSession = _sessions.FirstOrDefault(s =>
                    string.Equals(s.Id, _selectedSession.Id, StringComparison.OrdinalIgnoreCase));
            }

            if (_selectedSession is null && _sessions.Count > 0)
            {
                _selectedSession = _sessions[0];
            }

            _selectedSessionSnapshots = _selectedSession is not null
                ? await _performanceService.GetSessionSnapshotsAsync(_selectedSession.Id)
                : [];

            _suppressEvents = true;
            try
            {
                SnapshotIntervalCombo.SelectedIndex = Math.Max(0, Array.IndexOf(SnapshotIntervalChoices, _options.SessionSnapshotIntervalSeconds));
            }
            finally
            {
                _suppressEvents = false;
            }

            RenderSessionsSection();
            RenderSessionDetailSection();
            PopulateComparisonSelectors();
            await RenderComparisonReportAsync();
            RenderDataManagementSection();
        }
        catch (Exception ex)
        {
            _toastService.Show("Performance History Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private void RenderLiveSection()
    {
        var active = _performanceService.ActiveSession;
        var latest = _performanceService.LatestSample;
        var windowSamples = _performanceService.GetLiveWindowSamples(_selectedWindow);
        var isRunning = _pollingService.IsRunning;

        if (active is not null)
        {
            var elapsed = DateTimeOffset.UtcNow - active.StartedUtc;
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }

            PerfStatusChip.Text = $"Recording • {FormatDuration(elapsed)}";
            PerfStatusChip.Tone = StatusChipTone.Healthy;
            PerfBanner.Visibility = Visibility.Visible;
            PerfBanner.Tone = StatusChipTone.Healthy;
            PerfBanner.Title = $"Recording {active.GameTitle} ({FormatDuration(elapsed)})";
            PerfBanner.Message = $"Profile: {active.ProfileName}  •  {active.PersistedSnapshotCount} saved snapshots";
            RecordSessionButton.Content = "Stop Session";
        }
        else if (!isRunning)
        {
            PerfStatusChip.Text = "Paused";
            PerfStatusChip.Tone = StatusChipTone.Warning;
            PerfBanner.Visibility = Visibility.Visible;
            PerfBanner.Tone = StatusChipTone.Warning;
            PerfBanner.Title = "Hardware monitoring paused";
            PerfBanner.Message = "Click Resume to continue capturing live telemetry.";
            RecordSessionButton.Content = "Start Session";
        }
        else
        {
            PerfStatusChip.Text = $"{windowSamples.Count} samples";
            PerfStatusChip.Tone = StatusChipTone.Neutral;
            PerfBanner.Visibility = Visibility.Collapsed;
            RecordSessionButton.Content = "Start Session";
        }

        ToggleMonitoringButton.Content = isRunning ? "Pause" : "Resume";

        UpdateLiveMetricTiles(windowSamples, latest, isRunning);
        UpdateLiveCharts(windowSamples, latest, isRunning);
    }

    private void UpdateLiveMetricTiles(IReadOnlyList<TelemetrySamplePoint> samples, TelemetrySamplePoint? latest, bool isRunning)
    {
        if (_liveMetricTiles.Count < 6)
        {
            return;
        }

        var cpuSpark = ExtractSparkSeries(samples, s => s.CpuLoadPercent);
        var gpuSpark = ExtractSparkSeries(samples, s => s.GpuLoadPercent);
        var ramSpark = ExtractSparkSeries(samples, s => s.MemoryUsedGb);
        var vramSpark = ExtractSparkSeries(samples, s => s.GpuVramUsedMb);
        var fanSpark = ExtractSparkSeries(samples, s => s.FanRpm);
        var netSpark = ExtractSparkSeries(samples, s => s.NetworkDownloadMbps);

        var stamp = latest.HasValue
            ? $"Updated {latest.Value.TimestampUtc.ToLocalTime():HH:mm:ss}"
            : (isRunning ? "Waiting for next poll" : "Monitoring paused");

        ApplyNumericTile(_liveMetricTiles[0], latest?.CpuLoadPercent, "0", "%", latest?.CpuTempCelsius is { } ct ? $"CPU Temp: {ct:0}°C" : "Thermal sensor unavailable", stamp, latest?.IsStale == true, cpuSpark);
        ApplyNumericTile(_liveMetricTiles[1], latest?.GpuLoadPercent, "0", "%", latest?.GpuTempCelsius is { } gt ? $"GPU Temp: {gt:0}°C" : "Thermal sensor unavailable", stamp, latest?.IsStale == true, gpuSpark);

        var memHint = latest?.MemoryLoadPercent is { } mp ? $"{mp:0}% physical memory used" : "Memory load unavailable";
        ApplyNumericTile(_liveMetricTiles[2], latest?.MemoryUsedGb, "0.0", "GB", memHint, stamp, latest?.IsStale == true, ramSpark);

        if (latest?.GpuVramUsedMb is { } vramMb && double.IsFinite(vramMb))
        {
            var isGb = vramMb >= 1024.0;
            ApplyNumericTile(_liveMetricTiles[3], isGb ? vramMb / 1024.0 : vramMb, isGb ? "0.00" : "0", isGb ? "GB" : "MB", "VRAM / shared memory footprint", stamp, latest.Value.IsStale, vramSpark);
        }
        else
        {
            ApplyNumericTile(_liveMetricTiles[3], null, "0", "MB", "GPU memory sensor unavailable", stamp, false, []);
        }

        ApplyNumericTile(_liveMetricTiles[4], latest?.FanRpm, "0", "RPM", latest?.FanRpm is not null ? "Active fan sensor" : "No fan RPM exposed", stamp, latest?.IsStale == true, fanSpark);
        ApplyNumericTile(_liveMetricTiles[5], latest?.NetworkDownloadMbps, "0.00", "Mbps", latest?.NetworkDownloadMbps is not null ? "Active network adapter" : "No active network throughput", stamp, latest?.IsStale == true, netSpark);
    }

    private static List<double> ExtractSparkSeries(IReadOnlyList<TelemetrySamplePoint> samples, Func<TelemetrySamplePoint, double?> selector)
    {
        var list = new List<double>(Math.Min(30, samples.Count));
        var start = Math.Max(0, samples.Count - 30);
        for (var i = start; i < samples.Count; i++)
        {
            if (selector(samples[i]) is { } val && double.IsFinite(val))
            {
                list.Add(val);
            }
        }

        return list;
    }

    private static void ApplyNumericTile(
        MetricTile tile,
        double? value,
        string format,
        string unit,
        string hint,
        string footer,
        bool isStale,
        IReadOnlyList<double> sparklinePoints)
    {
        if (value is { } v && double.IsFinite(v))
        {
            tile.Apply(
                title: tile.Title,
                deviceSubtitle: tile.DeviceSubtitle,
                iconGlyph: tile.IconGlyph,
                primaryValue: v.ToString(format, CultureInfo.InvariantCulture),
                secondaryValue: unit,
                statusText: isStale ? "Stale" : string.Empty,
                statusTone: isStale ? StatusChipTone.Warning : StatusChipTone.Healthy,
                accentTone: tile.AccentTone,
                trendHint: hint,
                footerDetail: footer,
                sparklinePoints: sparklinePoints);
        }
        else
        {
            tile.Apply(
                title: tile.Title,
                deviceSubtitle: tile.DeviceSubtitle,
                iconGlyph: tile.IconGlyph,
                primaryValue: "—",
                secondaryValue: string.Empty,
                statusText: "Unavailable",
                statusTone: StatusChipTone.Neutral,
                accentTone: tile.AccentTone,
                trendHint: hint,
                footerDetail: footer,
                sparklinePoints: []);
        }
    }

    private void UpdateLiveCharts(IReadOnlyList<TelemetrySamplePoint> samples, TelemetrySamplePoint? latest, bool isRunning)
    {
        var windowLabel = _selectedWindow switch
        {
            PerformanceTimeWindow.Seconds30 => "Last 30s",
            PerformanceTimeWindow.Minute1 => "Last 1m",
            PerformanceTimeWindow.Minutes5 => "Last 5m",
            PerformanceTimeWindow.Minutes15 => "Last 15m",
            PerformanceTimeWindow.CurrentSession => "Current Session",
            _ => "Last 5m",
        };

        var cpuUtil = new List<double>(samples.Count);
        var gpuUtil = new List<double>(samples.Count);
        var cpuTemp = new List<double>(samples.Count);
        var gpuTemp = new List<double>(samples.Count);

        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.CpuLoadPercent is { } c && double.IsFinite(c))
            {
                cpuUtil.Add(c);
            }

            if (s.GpuLoadPercent is { } g && double.IsFinite(g))
            {
                gpuUtil.Add(g);
            }

            if (s.CpuTempCelsius is { } ct && double.IsFinite(ct))
            {
                cpuTemp.Add(ct);
            }

            if (s.GpuTempCelsius is { } gt && double.IsFinite(gt))
            {
                gpuTemp.Add(gt);
            }
        }

        var windowSeconds = _selectedWindow switch
        {
            PerformanceTimeWindow.Seconds30 => 30,
            PerformanceTimeWindow.Minute1 => 60,
            PerformanceTimeWindow.Minutes5 => 300,
            PerformanceTimeWindow.Minutes15 => 900,
            PerformanceTimeWindow.CurrentSession => samples.Count >= 2
                ? Math.Max(10, (int)Math.Round((samples[^1].TimestampUtc - samples[0].TimestampUtc).TotalSeconds))
                : 60,
            _ => 300,
        };

        LiveUtilChart.ApplyMetadata(
            $"CPU & GPU Utilization ({windowLabel})",
            $"CPU: {FormatMetric(latest?.CpuLoadPercent, "0", "%")}",
            $"GPU: {FormatMetric(latest?.GpuLoadPercent, "0", "%")}",
            "%",
            isRunning
                ? "Collecting bounded live utilization samples..."
                : "Monitoring paused — click Resume to plot utilization.");
        LiveUtilChart.SetTimeWindowSeconds(windowSeconds);
        LiveUtilChart.SetSeries(DownsampleSeries(cpuUtil, 90), DownsampleSeries(gpuUtil, 90));

        LiveTempChart.ApplyMetadata(
            $"System Temperatures ({windowLabel})",
            $"CPU: {FormatMetric(latest?.CpuTempCelsius, "0", "°C")}",
            $"GPU: {FormatMetric(latest?.GpuTempCelsius, "0", "°C")}",
            "°C",
            "No supported sensor data found — thermal sensors unavailable in standard-user mode (never fabricated).");
        LiveTempChart.SetTimeWindowSeconds(windowSeconds);
        LiveTempChart.SetSeries(DownsampleSeries(cpuTemp, 90), DownsampleSeries(gpuTemp, 90));
    }

    private void RenderPresentMonSection()
    {
        PresentMonHost.Children.Clear();
        var status = _performanceService.FrameRateStatus;
        var latest = _performanceService.LatestSample;

        if (status.IsAvailable)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var fps = new SensorRow
            {
                IconGlyph = "\uE9D9",
                Label = "Average FPS",
                SourceLabel = $"{status.ProviderName} ({status.LicenseIdentifier})",
                ValueDisplay = FormatMetric(latest?.Fps, "0.0", " FPS"),
            };
            var low = new SensorRow
            {
                IconGlyph = "\uE9D9",
                Label = "1% Low FPS",
                SourceLabel = "Computed from active session stream",
                ValueDisplay = "Unavailable",
            };
            var ft = new SensorRow
            {
                IconGlyph = "\uE916",
                Label = "Frame-Time",
                SourceLabel = "Verified frame interval",
                ValueDisplay = FormatMetric(latest?.FrameTimeMs, "0.0", " ms"),
            };
            Grid.SetColumn(fps, 0);
            Grid.SetColumn(low, 1);
            Grid.SetColumn(ft, 2);
            grid.Children.Add(fps);
            grid.Children.Add(low);
            grid.Children.Add(ft);
            PresentMonHost.Children.Add(grid);
            return;
        }

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new InfoCalloutBanner
        {
            Tone = status.State == ProviderConnectionState.NotInstalled ? StatusChipTone.Neutral : StatusChipTone.Warning,
            Title = $"{status.ProviderName} ({status.LicenseIdentifier}) — {FormatProviderState(status.State)}",
            Message = status.DetectedPath is not null
                ? $"{status.StatusMessage} Detected path: {status.DetectedPath}"
                : status.StatusMessage,
        });

        var connectBtn = new Button
        {
            Content = "Open Integrations Catalogue",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(connectBtn, "Open Integrations Catalogue");
        connectBtn.Click += (_, _) => _navigationService.NavigateTo(NavigationRoute.Integrations);
        stack.Children.Add(connectBtn);
        PresentMonHost.Children.Add(stack);
    }

    private void RenderSessionsSection()
    {
        SessionsSummaryText.Text = $"{_sessions.Count} recorded session(s)  •  {_dbHealth.SnapshotsCount} persisted snapshot(s)  •  {FormatBytes(_dbHealth.SizeBytes)} SQLite storage";
        ExportLatestCsvButton.IsEnabled = _sessions.Count > 0;
        SessionsListHost.Children.Clear();

        if (_sessions.Count == 0)
        {
            var emptyStack = new StackPanel { Spacing = 10 };
            emptyStack.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE9D9",
                Title = "No Gaming Sessions Recorded Yet",
                Description = "Click 'Start Session' on Live Performance to capture a manual telemetry session, or enable automatic recording on game launch in Settings.",
                StatusText = "0 SESSIONS",
                StatusTone = StatusChipTone.Neutral,
            });
            SessionsListHost.Children.Add(emptyStack);
            return;
        }

        var activeId = _performanceService.ActiveSession?.SessionId;

        foreach (var session in _sessions)
        {
            var isRecording = string.Equals(session.Id, activeId, StringComparison.OrdinalIgnoreCase) && !session.EndedUtc.HasValue;
            var duration = ComputeSessionDuration(session);

            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = $"CPU Avg: {FormatMetric(session.AvgCpuPercent, "0.0", "%")}  •  GPU Avg: {FormatMetric(session.AvgGpuPercent, "0.0", "%")}  •  Max Temp: {FormatMetric(session.MaxTempCelsius, "0.0", "°C")}  •  Avg FPS: {FormatMetric(session.AvgFps, "0.0", " FPS")}  •  1% Low: {FormatMetric(session.OnePercentLowFps, "0.0", " FPS")}",
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var captured = session;

            var detailBtn = new Button
            {
                Content = "View Details",
                Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            };
            AutomationProperties.SetName(detailBtn, $"View session details for {session.GameTitle}");
            detailBtn.Click += async (_, _) => await SelectSessionAndOpenDetailAsync(captured);
            actions.Children.Add(detailBtn);

            var exportBtn = new Button
            {
                Content = "Export CSV...",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
            };
            AutomationProperties.SetName(exportBtn, $"Export CSV for {session.GameTitle}");
            exportBtn.Click += async (_, _) => await ExportSessionWithPickerAsync(captured);
            actions.Children.Add(exportBtn);

            var deleteBtn = new Button
            {
                Content = "Delete",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                IsEnabled = !isRecording,
            };
            AutomationProperties.SetName(deleteBtn, $"Delete session for {session.GameTitle}");
            deleteBtn.Click += async (_, _) => await DeleteSessionAsync(captured);
            actions.Children.Add(deleteBtn);

            body.Children.Add(actions);

            var chipTone = isRecording
                ? StatusChipTone.Healthy
                : string.Equals(session.ExitReason, "InterruptedByAppRestart", StringComparison.OrdinalIgnoreCase)
                    ? StatusChipTone.Warning
                    : StatusChipTone.Info;

            var chipText = isRecording ? "RECORDING" : session.ExitReason.ToUpperInvariant();

            SessionsListHost.Children.Add(new SurfaceCard
            {
                Title = session.GameTitle,
                Subtitle = $"{session.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  •  Duration: {FormatDuration(duration)}  •  Provider: {session.MetricsProvider ?? "System Hardware Only"}",
                IconGlyph = "\uE7FC",
                HeaderRight = new StatusChip { Text = chipText, Tone = chipTone },
                CardContent = body,
            });
        }
    }

    private async Task SelectSessionAndOpenDetailAsync(PersistedGamingSessionRecord session)
    {
        _selectedSession = session;
        _selectedSessionSnapshots = await _performanceService.GetSessionSnapshotsAsync(session.Id);
        RenderSessionDetailSection();
        SelectSubTab("detail");
    }

    private void RenderSessionDetailSection()
    {
        SessionDetailHost.Children.Clear();

        if (_selectedSession is null)
        {
            SessionDetailChartsGrid.Visibility = Visibility.Collapsed;
            SessionDetailHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE9D9",
                Title = "No Session Selected",
                Description = "Record a performance session or select one from the Gaming Sessions tab to inspect interval telemetry and export CSV data.",
                StatusText = "EMPTY",
                StatusTone = StatusChipTone.Neutral,
            });
            return;
        }

        var s = _selectedSession;
        var duration = ComputeSessionDuration(s);
        var stack = new StackPanel { Spacing = 10 };

        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE950",
            Label = "CPU & GPU Average Utilization",
            SourceLabel = $"Persisted interval snapshots: {_selectedSessionSnapshots.Count}  •  Exit reason: {s.ExitReason}",
            ValueDisplay = $"CPU {FormatMetric(s.AvgCpuPercent, "0.0", "%")}  /  GPU {FormatMetric(s.AvgGpuPercent, "0.0", "%")}",
        });
        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE9CA",
            Label = "Peak Observed Temperature",
            SourceLabel = s.MaxTempCelsius.HasValue ? "Highest valid CPU/GPU thermal reading recorded" : "Thermal sensors unavailable in standard-user mode (never fabricated)",
            ValueDisplay = FormatMetric(s.MaxTempCelsius, "0.0", "°C"),
        });
        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE9D9",
            Label = "Verified Frame-Rate Summary",
            SourceLabel = s.AvgFps.HasValue
                ? $"1% Low: {FormatMetric(s.OnePercentLowFps, "0.0", " FPS")}  •  Provider: {s.MetricsProvider ?? "Verified Provider"}"
                : "No verified FPS provider (e.g. Intel PresentMon) was connected during this session",
            ValueDisplay = FormatMetric(s.AvgFps, "0.0", " FPS"),
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var exportBtn = new Button
        {
            Content = "Export Session CSV...",
            Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
        };
        AutomationProperties.SetName(exportBtn, "Export Selected Session CSV");
        exportBtn.Click += async (_, _) => await ExportSessionWithPickerAsync(s);
        actions.Children.Add(exportBtn);

        var quickExportBtn = new Button
        {
            Content = "Quick Export (App Folder)",
            Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
        };
        AutomationProperties.SetName(quickExportBtn, "Quick Export Selected Session CSV to App Folder");
        quickExportBtn.Click += async (_, _) => await ExportSessionToManagedFolderAsync(s);
        actions.Children.Add(quickExportBtn);

        var backBtn = new Button
        {
            Content = "Back to Sessions",
            Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
        };
        AutomationProperties.SetName(backBtn, "Back to Gaming Sessions List");
        backBtn.Click += (_, _) => SelectSubTab("sessions");
        actions.Children.Add(backBtn);

        stack.Children.Add(actions);

        SessionDetailHost.Children.Add(new SurfaceCard
        {
            Title = $"Session Detail: {s.GameTitle}",
            Subtitle = $"{s.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  •  Duration: {FormatDuration(duration)}  •  Session ID: {s.Id[..Math.Min(8, s.Id.Length)]}",
            IconGlyph = "\uE9D9",
            CardContent = stack,
        });

        // Replay persisted snapshot charts
        var cpuSeries = new List<double>(_selectedSessionSnapshots.Count);
        var gpuSeries = new List<double>(_selectedSessionSnapshots.Count);
        var cpuTempSeries = new List<double>(_selectedSessionSnapshots.Count);
        var gpuTempSeries = new List<double>(_selectedSessionSnapshots.Count);

        for (var i = 0; i < _selectedSessionSnapshots.Count; i++)
        {
            var pt = _selectedSessionSnapshots[i];
            if (pt.CpuPercent is { } c && double.IsFinite(c))
            {
                cpuSeries.Add(c);
            }

            if (pt.GpuPercent is { } g && double.IsFinite(g))
            {
                gpuSeries.Add(g);
            }

            if (pt.CpuTempCelsius is { } ct && double.IsFinite(ct))
            {
                cpuTempSeries.Add(ct);
            }

            if (pt.GpuTempCelsius is { } gt && double.IsFinite(gt))
            {
                gpuTempSeries.Add(gt);
            }
        }

        var totalSec = Math.Max(5, (int)Math.Round(duration.TotalSeconds));
        var axisEnd = FormatCompactAxisSpan(totalSec);
        var axis75 = FormatCompactAxisSpan((int)Math.Round(totalSec * 0.75));
        var axis50 = FormatCompactAxisSpan((int)Math.Round(totalSec * 0.50));
        var axis25 = FormatCompactAxisSpan((int)Math.Round(totalSec * 0.25));

        SessionUtilChart.StretchToFill = true;
        SessionUtilChart.ApplyMetadata(
            "Recorded CPU & GPU Utilization",
            $"CPU Avg: {FormatMetric(s.AvgCpuPercent, "0.0", "%")}",
            $"GPU Avg: {FormatMetric(s.AvgGpuPercent, "0.0", "%")}",
            "%",
            "Fewer than 2 utilization snapshots were persisted for this session.");
        SessionUtilChart.SetXAxisLabels("0s", axis25, axis50, axis75, axisEnd);
        SessionUtilChart.SetSeries(DownsampleSeries(cpuSeries, 120), DownsampleSeries(gpuSeries, 120));

        SessionTempChart.StretchToFill = true;
        SessionTempChart.ApplyMetadata(
            "Recorded CPU & GPU Temperatures",
            $"Max Observed: {FormatMetric(s.MaxTempCelsius, "0.0", "°C")}",
            string.Empty,
            "°C",
            "Thermal sensors were unavailable during this session (explicitly exported as UNAVAILABLE in CSV).");
        SessionTempChart.SetXAxisLabels("0s", axis25, axis50, axis75, axisEnd);
        SessionTempChart.SetSeries(DownsampleSeries(cpuTempSeries, 120), DownsampleSeries(gpuTempSeries, 120));

        SessionDetailChartsGrid.Visibility = Visibility.Visible;
    }

    private void PopulateComparisonSelectors()
    {
        if (_sessions.Count < 2)
        {
            ComparisonPickerCard.Visibility = Visibility.Collapsed;
            return;
        }

        ComparisonPickerCard.Visibility = Visibility.Visible;
        var labels = _sessions
            .Select(s => $"{s.GameTitle} — {s.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({FormatDuration(ComputeSessionDuration(s))})")
            .ToList();

        var prevA = CompareSessionACombo.SelectedIndex;
        var prevB = CompareSessionBCombo.SelectedIndex;

        _suppressEvents = true;
        try
        {
            CompareSessionACombo.ItemsSource = labels;
            CompareSessionBCombo.ItemsSource = labels;
            CompareSessionACombo.SelectedIndex = prevA >= 0 && prevA < labels.Count ? prevA : 0;
            CompareSessionBCombo.SelectedIndex = prevB >= 0 && prevB < labels.Count && prevB != CompareSessionACombo.SelectedIndex
                ? prevB
                : Math.Min(1, labels.Count - 1);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private async Task RenderComparisonReportAsync()
    {
        ComparisonHost.Children.Clear();

        if (_sessions.Count < 2)
        {
            ComparisonHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE9D9",
                Title = "At Least Two Sessions Required to Compare",
                Description = "Record two or more gaming or manual telemetry sessions to inspect observed CPU, GPU, thermal, and verified FPS metrics side by side.",
                StatusText = "NEED 2+ SESSIONS",
                StatusTone = StatusChipTone.Neutral,
            });
            return;
        }

        var idxA = CompareSessionACombo.SelectedIndex;
        var idxB = CompareSessionBCombo.SelectedIndex;
        if (idxA < 0 || idxA >= _sessions.Count || idxB < 0 || idxB >= _sessions.Count)
        {
            return;
        }

        var result = await _performanceService.CompareSessionsAsync(_sessions[idxA].Id, _sessions[idxB].Id);
        if (result.IsFailure || result.Value is null)
        {
            ComparisonHost.Children.Add(new InfoCalloutBanner
            {
                Tone = StatusChipTone.Info,
                Title = "Select Two Distinct Sessions",
                Message = result.Error?.Message ?? "Choose two different sessions above to view their side-by-side summary.",
            });
            return;
        }

        var r = result.Value;
        var stack = new StackPanel { Spacing = 10 };

        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE81C",
            Label = "Session Duration (A vs B)",
            SourceLabel = $"{r.SessionA.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  vs  {r.SessionB.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
            ValueDisplay = $"{FormatDuration(r.DurationA)}  vs  {FormatDuration(r.DurationB)}",
        });
        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE950",
            Label = "Average CPU Utilization",
            SourceLabel = $"Delta (B − A): {FormatSignedDelta(r.CpuAvgDelta, "%")}",
            ValueDisplay = $"{FormatMetric(r.SessionA.AvgCpuPercent, "0.0", "%")}  vs  {FormatMetric(r.SessionB.AvgCpuPercent, "0.0", "%")}",
        });
        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE7F4",
            Label = "Average GPU Utilization",
            SourceLabel = $"Delta (B − A): {FormatSignedDelta(r.GpuAvgDelta, "%")}",
            ValueDisplay = $"{FormatMetric(r.SessionA.AvgGpuPercent, "0.0", "%")}  vs  {FormatMetric(r.SessionB.AvgGpuPercent, "0.0", "%")}",
        });
        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE9CA",
            Label = "Peak Observed Temperature",
            SourceLabel = $"Delta (B − A): {FormatSignedDelta(r.MaxTempDelta, "°C")}",
            ValueDisplay = $"{FormatMetric(r.SessionA.MaxTempCelsius, "0.0", "°C")}  vs  {FormatMetric(r.SessionB.MaxTempCelsius, "0.0", "°C")}",
        });
        stack.Children.Add(new SensorRow
        {
            IconGlyph = "\uE9D9",
            Label = "Verified Average FPS / 1% Low",
            SourceLabel = $"FPS Delta (B − A): {FormatSignedDelta(r.AvgFpsDelta, " FPS")}  •  1% Low Delta: {FormatSignedDelta(r.OnePercentLowDelta, " FPS")}",
            ValueDisplay = $"{FormatMetric(r.SessionA.AvgFps, "0.0", " FPS")}  vs  {FormatMetric(r.SessionB.AvgFps, "0.0", " FPS")}",
        });

        stack.Children.Add(new InfoCalloutBanner
        {
            Tone = StatusChipTone.Neutral,
            Title = "Correlation Disclaimer (No Causal Claims)",
            Message = r.CorrelationDisclaimer,
        });

        ComparisonHost.Children.Add(new SurfaceCard
        {
            Title = $"Observed Comparison: {r.SessionA.GameTitle} vs {r.SessionB.GameTitle}",
            Subtitle = "Missing sensors remain explicitly marked unavailable rather than substituted with 0",
            IconGlyph = "\uE9D9",
            CardContent = stack,
        });
    }

    private void RenderDataManagementSection()
    {
        DbSizeRow.ValueDisplay = FormatBytes(_dbHealth.SizeBytes);
        DbSizeRow.SourceLabel = $"Configured cap: {_options.DatabaseCapMb} MB  •  SQLite WAL v{_dbHealth.SchemaVersion}";

        SessionCountRow.ValueDisplay = _dbHealth.SessionsCount.ToString(CultureInfo.InvariantCulture);
        SessionCountRow.SourceLabel = $"{_dbHealth.SnapshotsCount} interval snapshot row(s) persisted";

        RetentionRow.ValueDisplay = $"{_options.DataRetentionDays} days";
        RetentionRow.SourceLabel = $"Live ring buffer: {_performanceService.LiveBufferCapacity} samples  •  Interval: {_options.SessionSnapshotIntervalSeconds}s";

        ExportLatestStorageBtn.IsEnabled = _sessions.Count > 0;
        ClearSessionsBtn.IsEnabled = _sessions.Count > 0;
    }

    private async void OnRecordSessionClicked(object sender, RoutedEventArgs e)
    {
        if (_isDesignPreview)
        {
            return;
        }

        if (_performanceService.ActiveSession is not null)
        {
            var stopped = await _performanceService.StopActiveSessionAsync("ManualStop");
            if (stopped.IsSuccess && stopped.Value is not null)
            {
                _selectedSession = stopped.Value;
                _toastService.Show(
                    "Performance Session Saved",
                    $"Finalized '{stopped.Value.GameTitle}' and flushed batched snapshots to SQLite.",
                    DiagnosticSeverity.Healthy);
            }
            else if (stopped.IsFailure)
            {
                _toastService.Show("Stop Failed", stopped.Error?.Message ?? "Could not stop active session.", DiagnosticSeverity.Warning);
            }
        }
        else
        {
            var started = await _performanceService.StartManualSessionAsync("Manual Telemetry Session");
            if (started.IsSuccess && started.Value is not null)
            {
                _toastService.Show(
                    "Session Recording Started",
                    $"Recording bounded {_options.SessionSnapshotIntervalSeconds}s interval snapshots in batches.",
                    DiagnosticSeverity.Healthy);
            }
            else
            {
                _toastService.Show("Start Failed", started.Error?.Message ?? "Could not start recording session.", DiagnosticSeverity.Warning);
            }
        }

        RenderLiveSection();
        await LoadPersistedStateAsync();
    }

    private async void OnToggleMonitoringClicked(object sender, RoutedEventArgs e)
    {
        if (_isDesignPreview)
        {
            return;
        }

        if (_pollingService.IsRunning)
        {
            await _pollingService.StopAsync();
            _toastService.Show("Monitoring Paused", "Hardware polling stopped (0 background loops active).", DiagnosticSeverity.Information);
        }
        else
        {
            await _pollingService.StartAsync();
            _toastService.Show("Monitoring Resumed", "Coordinated read-only hardware polling resumed.", DiagnosticSeverity.Healthy);
        }

        RenderLiveSection();
    }

    private async void OnRefreshSessionsClicked(object sender, RoutedEventArgs e)
    {
        await LoadPersistedStateAsync();
    }

    private async void OnExportLatestCsvClicked(object sender, RoutedEventArgs e)
    {
        if (_sessions.Count == 0)
        {
            return;
        }

        await ExportSessionWithPickerAsync(_sessions[0]);
    }

    private async void OnQuickExportLatestClicked(object sender, RoutedEventArgs e)
    {
        if (_sessions.Count == 0)
        {
            return;
        }

        await ExportSessionToManagedFolderAsync(_sessions[0]);
    }

    private async void OnCompareSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || _suppressEvents || _isDesignPreview)
        {
            return;
        }

        await RenderComparisonReportAsync();
    }

    private async void OnSnapshotIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || _suppressEvents || _isDesignPreview || SnapshotIntervalCombo.SelectedIndex < 0)
        {
            return;
        }

        var seconds = SnapshotIntervalChoices[SnapshotIntervalCombo.SelectedIndex];
        var save = await _settingsStore.SaveAsync(_options with { SessionSnapshotIntervalSeconds = seconds });
        if (save.IsSuccess && save.Value is not null)
        {
            _options = save.Value;
            RenderDataManagementSection();
            _toastService.Show("Interval Saved", $"Session snapshots will persist every {seconds}s in batches.", DiagnosticSeverity.Healthy);
        }
    }

    private async void OnBackupDatabaseClicked(object sender, RoutedEventArgs e)
    {
        var result = await _databaseService.CreateBackupAsync();
        if (result.IsSuccess)
        {
            _toastService.Show("SQLite Backup Created", $"Online WAL backup saved to {result.Value}", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Backup Failed", result.Error?.Message ?? "Could not create database backup.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnPruneHistoryClicked(object sender, RoutedEventArgs e)
    {
        var result = await _databaseService.PruneExpiredDataAsync(_options.DataRetentionDays);
        if (result.IsSuccess && result.Value is not null)
        {
            await LoadPersistedStateAsync();
            _toastService.Show(
                "Retention Cleanup Complete",
                $"Pruned {result.Value.PrunedSessions} session(s) and {result.Value.PrunedSnapshots} snapshot(s) older than {_options.DataRetentionDays} days.",
                DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Prune Failed", result.Error?.Message ?? "Retention cleanup failed.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnClearSessionsClicked(object sender, RoutedEventArgs e)
    {
        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                "Clear Completed Performance Sessions?",
                "This permanently deletes all completed gaming sessions and their persisted snapshots from SQLite (any actively recording session is kept).",
                "Clear Sessions");
            if (!confirmed)
            {
                return;
            }
        }

        var res = await _performanceService.ClearCompletedSessionsAsync();
        if (res.IsSuccess)
        {
            await LoadPersistedStateAsync();
            _toastService.Show("Sessions Cleared", $"Removed {res.Value} completed session(s) from local SQLite storage.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Clear Failed", res.Error?.Message ?? "Could not clear sessions.", DiagnosticSeverity.Warning);
        }
    }

    private async Task ExportSessionWithPickerAsync(PersistedGamingSessionRecord session)
    {
        var suggested = TelemetryCsvExporter.BuildSuggestedFileName(session);
        var chosenPath = await _filePickerService.PickCsvSavePathAsync(suggested);
        if (string.IsNullOrWhiteSpace(chosenPath))
        {
            return;
        }

        var result = await _performanceService.ExportSessionCsvAsync(session.Id, chosenPath);
        if (result.IsSuccess && result.Value is not null)
        {
            _toastService.Show(
                "Session CSV Exported",
                $"Wrote {result.Value.RowCount} snapshot row(s) ({FormatBytes(result.Value.SizeBytes)}) to {result.Value.FilePath}.",
                DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("CSV Export Failed", result.Error?.Message ?? "Could not export session CSV.", DiagnosticSeverity.Warning);
        }
    }

    private async Task ExportSessionToManagedFolderAsync(PersistedGamingSessionRecord session)
    {
        var result = await _performanceService.ExportSessionCsvAsync(session.Id, destinationFilePath: null);
        if (result.IsSuccess && result.Value is not null)
        {
            _toastService.Show(
                "Session CSV Exported",
                $"Wrote {result.Value.RowCount} snapshot row(s) ({FormatBytes(result.Value.SizeBytes)}) to {result.Value.FilePath}.",
                DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("CSV Export Failed", result.Error?.Message ?? "Could not export session CSV.", DiagnosticSeverity.Warning);
        }
    }

    private async Task DeleteSessionAsync(PersistedGamingSessionRecord session)
    {
        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"Delete Session '{session.GameTitle}'?",
                "This permanently deletes the recorded session and its interval snapshots from local SQLite storage.",
                "Delete Session");
            if (!confirmed)
            {
                return;
            }
        }

        var result = await _performanceService.DeleteSessionAsync(session.Id);
        if (result.IsSuccess && result.Value)
        {
            await LoadPersistedStateAsync();
            _toastService.Show("Session Deleted", $"Removed recorded session '{session.GameTitle}'.", DiagnosticSeverity.Information);
        }
        else
        {
            _toastService.Show("Delete Blocked", result.Error?.Message ?? "Could not delete session.", DiagnosticSeverity.Warning);
        }
    }

    private void BindDesignPreview(PerformanceSnapshot preview)
    {
        RecordSessionButton.IsEnabled = false;
        ToggleMonitoringButton.IsEnabled = false;
        RefreshSessionsButton.IsEnabled = false;
        ExportLatestCsvButton.IsEnabled = false;
        SnapshotIntervalCombo.IsEnabled = false;
        ExportLatestStorageBtn.IsEnabled = false;
        BackupDbBtn.IsEnabled = false;
        PruneHistoryBtn.IsEnabled = false;
        ClearSessionsBtn.IsEnabled = false;

        PerfStatusChip.Text = preview.Header.StatusLabel;
        PerfStatusChip.Tone = StatusChipTone.Info;
        PerfBanner.Title = preview.Header.ProviderName;
        PerfBanner.Message = preview.Header.Message;
        PerfBanner.Tone = StatusChipTone.Info;

        LiveKpiGrid.Children.Clear();
        LiveKpiGrid.RowDefinitions.Clear();
        var rows = (int)Math.Ceiling(preview.LiveMetrics.Count / 3.0);
        for (var r = 0; r < rows; r++)
        {
            LiveKpiGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < preview.LiveMetrics.Count; i++)
        {
            var m = preview.LiveMetrics[i];
            var tile = new MetricTile
            {
                Title = m.Title,
                DeviceSubtitle = m.Subtitle,
                IconGlyph = m.IconGlyph,
                PrimaryValue = m.PrimaryValue,
                SecondaryValue = m.Unit,
                StatusText = m.StatusText,
                StatusTone = StatusChipTone.Info,
                AccentTone = i == 0 ? MetricAccentTone.Lime : i == 1 ? MetricAccentTone.Blue : MetricAccentTone.Neutral,
                TrendHint = m.SecondaryLine,
                FooterDetail = m.FooterLine,
            };
            Grid.SetRow(tile, i / 3);
            Grid.SetColumn(tile, i % 3);
            LiveKpiGrid.Children.Add(tile);
        }

        LiveUtilChart.Title = preview.UtilizationChart.Title;
        LiveUtilChart.PrimaryLegend = preview.UtilizationChart.PrimaryLabel;
        LiveUtilChart.SecondaryLegend = preview.UtilizationChart.SecondaryLabel;
        LiveUtilChart.UnitSuffix = preview.UtilizationChart.UnitSuffix;
        LiveUtilChart.EmptyMessage = preview.UtilizationChart.EmptyMessage;
        LiveUtilChart.SetSeries(preview.UtilizationChart.PrimaryPoints, preview.UtilizationChart.SecondaryPoints);

        LiveTempChart.Title = preview.ThermalChart.Title;
        LiveTempChart.PrimaryLegend = preview.ThermalChart.PrimaryLabel;
        LiveTempChart.SecondaryLegend = preview.ThermalChart.SecondaryLabel;
        LiveTempChart.UnitSuffix = preview.ThermalChart.UnitSuffix;
        LiveTempChart.EmptyMessage = preview.ThermalChart.EmptyMessage;
        LiveTempChart.SetSeries(preview.ThermalChart.PrimaryPoints, preview.ThermalChart.SecondaryPoints);

        DbSizeRow.ValueDisplay = preview.DatabaseSizeDisplay;
        DbSizeRow.SourceLabel = preview.DatabaseCapDisplay;
        SessionCountRow.ValueDisplay = preview.RecordedSessionCount.ToString(CultureInfo.InvariantCulture);
        SessionCountRow.SourceLabel = "Design preview sample";
        RetentionRow.ValueDisplay = preview.RetentionPolicyLabel;
        RetentionRow.SourceLabel = "Design preview sample";
    }

    private static List<double> DownsampleSeries(List<double> raw, int maxPoints)
    {
        if (raw.Count <= maxPoints || maxPoints < 2)
        {
            return raw;
        }

        var result = new List<double>(maxPoints);
        var step = (double)(raw.Count - 1) / (maxPoints - 1);
        for (var i = 0; i < maxPoints; i++)
        {
            var idx = Math.Clamp((int)Math.Round(i * step), 0, raw.Count - 1);
            result.Add(raw[idx]);
        }

        return result;
    }

    private static TimeSpan ComputeSessionDuration(PersistedGamingSessionRecord session)
    {
        var end = session.EndedUtc ?? DateTimeOffset.UtcNow;
        var span = end - session.StartedUtc;
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    private static string FormatDuration(TimeSpan span)
    {
        if (span.TotalHours >= 1.0)
        {
            return $"{(int)span.TotalHours}h {span.Minutes:00}m {span.Seconds:00}s";
        }

        if (span.TotalMinutes >= 1.0)
        {
            return $"{span.Minutes}m {span.Seconds:00}s";
        }

        return $"{Math.Max(0, (int)Math.Round(span.TotalSeconds))}s";
    }

    private static string FormatCompactAxisSpan(int seconds)
    {
        if (seconds >= 3600)
        {
            return $"{seconds / 3600}h{(seconds % 3600) / 60:00}m";
        }

        if (seconds >= 60)
        {
            return $"{seconds / 60}m{seconds % 60:00}s";
        }

        return $"{seconds}s";
    }

    private static string FormatMetric(double? value, string format, string suffix) =>
        value is { } v && double.IsFinite(v)
            ? $"{v.ToString(format, CultureInfo.InvariantCulture)}{suffix}"
            : "Unavailable";

    private static string FormatSignedDelta(double? delta, string suffix)
    {
        if (delta is not { } d || !double.IsFinite(d))
        {
            return "Unavailable";
        }

        var sign = d > 0 ? "+" : string.Empty;
        return $"{sign}{d.ToString("0.0", CultureInfo.InvariantCulture)}{suffix}";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        var kb = bytes / 1024.0;
        return kb >= 1024.0
            ? $"{(kb / 1024.0).ToString("0.00", CultureInfo.InvariantCulture)} MB"
            : $"{kb.ToString("0.0", CultureInfo.InvariantCulture)} KB";
    }

    private static string FormatProviderState(ProviderConnectionState state) => state switch
    {
        ProviderConnectionState.Connected => "Connected",
        ProviderConnectionState.Disconnected => "Disconnected",
        ProviderConnectionState.NotInstalled => "Not Installed",
        ProviderConnectionState.Unsupported => "Unsupported",
        ProviderConnectionState.Error => "Error",
        _ => "Unavailable",
    };
}
