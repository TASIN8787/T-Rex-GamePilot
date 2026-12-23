using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.ViewModels;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.App.Views;

public sealed partial class OverviewPage : UserControl, IActivatablePage
{
    private readonly ISensorPollingService _pollingService;
    private readonly IGameProcessMonitorService _processMonitor;
    private readonly List<MetricTile> _kpiTiles = [];
    private readonly List<SensorRow> _healthRows = [];
    private bool _isSubscribed;
    private int _pendingUiUpdate;

    public OverviewPage(
        OverviewViewModel viewModel,
        ISensorPollingService pollingService,
        IGameProcessMonitorService processMonitor)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _processMonitor = processMonitor ?? throw new ArgumentNullException(nameof(processMonitor));
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        BindSnapshot();
    }

    public OverviewViewModel ViewModel { get; }

    public void OnNavigatedTo()
    {
        Subscribe();
        ViewModel.RefreshProjection();
        BindSnapshot();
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
        ViewModel.RefreshProjection();
        BindSnapshot();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
    }

    private void Subscribe()
    {
        if (_isSubscribed || ViewModel.IsDesignPreview)
        {
            return;
        }

        _isSubscribed = true;
        _pollingService.SnapshotUpdated += OnPollingSnapshotUpdated;
        _processMonitor.ActiveGameChanged += OnActiveGameChanged;
    }

    private void Unsubscribe()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        _pollingService.SnapshotUpdated -= OnPollingSnapshotUpdated;
        _processMonitor.ActiveGameChanged -= OnActiveGameChanged;
    }

    private void OnActiveGameChanged(object? sender, ActiveGameSessionState? session)
    {
        OnPollingSnapshotUpdated(sender, _pollingService.LatestSnapshot);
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
                ViewModel.RefreshProjection();
                BindSnapshot();
            }
        }))
        {
            Interlocked.Exchange(ref _pendingUiUpdate, 0);
        }
    }

    private void BindSnapshot()
    {
        var snap = ViewModel.Snapshot;

        var isHealthyLive = !snap.Header.IsDesignPreview
            && snap.Header.State == DataAvailabilityState.Normal
            && string.IsNullOrWhiteSpace(snap.BannerChipText);

        HealthyStatusStrip.Visibility = isHealthyLive ? Visibility.Visible : Visibility.Collapsed;
        AlertStatusBanner.Visibility = isHealthyLive ? Visibility.Collapsed : Visibility.Visible;

        if (isHealthyLive)
        {
            SlimStatusTitleText.Text = snap.BannerTitle;
            SlimStatusDetailText.Text = snap.BannerDescription;
        }
        else
        {
            BannerTitleText.Text = snap.BannerTitle;
            BannerDescriptionText.Text = snap.BannerDescription;
            BannerStatusChip.Text = snap.BannerChipText;
            BannerStatusChip.Tone = snap.Header.IsDesignPreview
                ? StatusChipTone.Info
                : StatusToneMapper.FromAvailability(snap.Header.State);
        }

        // Reuse the 4 KPI MetricTiles in-place to minimize visual-tree allocations on live ticks.
        var count = Math.Min(4, snap.KpiMetrics.Count);
        if (_kpiTiles.Count != count)
        {
            KpiGrid.Children.Clear();
            _kpiTiles.Clear();
            for (var i = 0; i < count; i++)
            {
                var tile = new MetricTile();
                Grid.SetColumn(tile, i);
                KpiGrid.Children.Add(tile);
                _kpiTiles.Add(tile);
            }
        }

        for (var i = 0; i < count; i++)
        {
            var m = snap.KpiMetrics[i];
            var tile = _kpiTiles[i];
            var visualMode = m.Id switch
            {
                "ram" => MetricVisualMode.RingGauge,
                "storage" => MetricVisualMode.CapacityBar,
                _ => MetricVisualMode.Sparkline,
            };

            tile.Apply(
                title: m.Title,
                deviceSubtitle: m.Subtitle,
                iconGlyph: m.IconGlyph,
                primaryValue: m.PrimaryValue,
                secondaryValue: m.Unit,
                statusText: m.StatusText,
                statusTone: snap.Header.IsDesignPreview ? StatusChipTone.Info : StatusToneMapper.FromAvailability(m.State),
                accentTone: i == 0 ? MetricAccentTone.Lime : i == 1 ? MetricAccentTone.Blue : MetricAccentTone.Neutral,
                trendHint: m.SecondaryLine,
                footerDetail: m.FooterLine,
                sparklinePoints: m.SparklinePoints,
                visualMode: visualMode,
                gaugePercent: m.UtilizationPercent);
        }

        if (!snap.Header.IsDesignPreview)
        {
            var windowSec = ViewModel.ChartWindowSeconds;
            UtilizationChart.SetTimeWindowSeconds(windowSec);
            ThermalChart.SetTimeWindowSeconds(windowSec);
        }

        UtilizationChart.ApplyMetadata(
            snap.UtilizationChart.Title,
            snap.UtilizationChart.PrimaryLabel,
            snap.UtilizationChart.SecondaryLabel,
            snap.UtilizationChart.UnitSuffix,
            snap.UtilizationChart.EmptyMessage);
        UtilizationChart.SetSeries(snap.UtilizationChart.PrimaryPoints, snap.UtilizationChart.SecondaryPoints);

        ThermalChart.ApplyMetadata(
            snap.ThermalChart.Title,
            snap.ThermalChart.PrimaryLabel,
            snap.ThermalChart.SecondaryLabel,
            snap.ThermalChart.UnitSuffix,
            snap.ThermalChart.EmptyMessage);
        ThermalChart.SetSeries(snap.ThermalChart.PrimaryPoints, snap.ThermalChart.SecondaryPoints);

        ActiveGamePanel.Children.Clear();
        if (ViewModel.HasActiveGame)
        {
            var isAmbiguous = ViewModel.LiveGameSession?.IsAmbiguous == true;
            ActiveGamePanel.Children.Add(new TextBlock { Text = snap.ActiveGameTitle, Style = (Style)Application.Current.Resources["CardTitleTextStyle"], TextWrapping = TextWrapping.Wrap });
            ActiveGamePanel.Children.Add(new TextBlock { Text = snap.ActiveGameDuration, Style = (Style)Application.Current.Resources["CaptionTextStyle"], TextWrapping = TextWrapping.Wrap });
            ActiveGamePanel.Children.Add(new TextBlock { Text = snap.ActiveGameProfile, Style = (Style)Application.Current.Resources["CaptionTextStyle"], TextWrapping = TextWrapping.Wrap });
            ActiveGamePanel.Children.Add(new StatusChip
            {
                Text = snap.Header.IsDesignPreview ? "PREVIEW SESSION" : isAmbiguous ? "AMBIGUOUS MATCH" : "LIVE GAME DETECTED",
                Tone = snap.Header.IsDesignPreview ? StatusChipTone.Info : isAmbiguous ? StatusChipTone.Warning : StatusChipTone.Healthy,
                Margin = new Thickness(0, 4, 0, 0),
            });
            SessionCtaButton.Content = isAmbiguous ? "Resolve in Game Library" : "Open Game Library";
            SessionCtaButton.Command = ViewModel.OpenGameLibraryCommand;
        }
        else
        {
            ActiveGamePanel.Children.Add(new TextBlock { Text = "No active game", Style = (Style)Application.Current.Resources["CardTitleTextStyle"] });
            ActiveGamePanel.Children.Add(new TextBlock
            {
                Text = _processMonitor.IsRunning
                    ? "Launch any game from your library to track live sessions and apply its profile automatically."
                    : "Game detection is paused. Enable it in Settings or scan games in Game Library.",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            SessionCtaButton.Content = "Open Game Library";
            SessionCtaButton.Command = ViewModel.OpenGameLibraryCommand;
        }

        // Reuse System Health SensorRows in-place.
        if (_healthRows.Count != snap.HealthRows.Count)
        {
            HealthRowsPanel.Children.Clear();
            _healthRows.Clear();
            for (var i = 0; i < snap.HealthRows.Count; i++)
            {
                var sr = new SensorRow();
                HealthRowsPanel.Children.Add(sr);
                _healthRows.Add(sr);
            }
        }

        for (var i = 0; i < snap.HealthRows.Count; i++)
        {
            var row = snap.HealthRows[i];
            var sr = _healthRows[i];
            sr.IconGlyph = row.IconGlyph;
            sr.Label = row.Label;
            sr.SourceLabel = row.Source;
            sr.ValueDisplay = row.ValueDisplay;
            sr.Unit = row.Unit;
        }

        RecentActivityPanel.Children.Clear();
        var resources = Application.Current.Resources;
        foreach (var ev in snap.RecentActivity)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var (glyph, brushKey) = ev.Severity switch
            {
                DiagnosticSeverity.Healthy => ("\uE73E", "AccentLimeBrush"),
                DiagnosticSeverity.Warning => ("\uE7BA", "StatusWarningBrush"),
                DiagnosticSeverity.Critical => ("\uEA39", "StatusCriticalBrush"),
                _ => ("\uE946", "AccentSecondaryBrush"),
            };

            var icon = new FontIcon
            {
                FontFamily = (FontFamily)resources["AppIconFontFamily"],
                FontSize = 13,
                Glyph = glyph,
                Foreground = (Brush)resources[brushKey],
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
            };
            Grid.SetColumn(icon, 0);

            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(new TextBlock
            {
                Text = ev.Title,
                Style = (Style)resources["BodyTextStyle"],
                Foreground = (Brush)resources["TextPrimaryBrush"],
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{ev.Detail} • {ev.TimestampLabel}",
                Style = (Style)resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            Grid.SetColumn(stack, 1);

            grid.Children.Add(icon);
            grid.Children.Add(stack);
            RecentActivityPanel.Children.Add(grid);
        }
    }
}
