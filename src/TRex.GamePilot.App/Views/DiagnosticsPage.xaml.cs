using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.App.Views;

public sealed partial class DiagnosticsPage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly ISensorPollingService _pollingService;
    private readonly ISettingsStore _settingsStore;
    private readonly IFilePickerService _filePickerService;
    private readonly IAppDialogService _dialogService;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private readonly bool _isDesignPreview;
    private readonly DiagnosticsSnapshot? _previewSnapshot;

    private bool _isActive;
    private Action? _cancelActiveScan;
    private AppOptions _options = new();
    private IReadOnlyList<PersistedDiagnosticReportRecord> _persistedReports = [];
    private DiagnosticReportDocument? _selectedReport;

    public DiagnosticsPage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        IDiagnosticsService diagnosticsService,
        ISensorPollingService pollingService,
        ISettingsStore settingsStore,
        IFilePickerService filePickerService,
        IAppDialogService dialogService,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _diagnosticsService = diagnosticsService ?? throw new ArgumentNullException(nameof(diagnosticsService));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _isDesignPreview = _dataProvider.IsDesignPreviewMode;
        if (_isDesignPreview)
        {
            _previewSnapshot = _dataProvider.GetDiagnostics();
        }

        InitializeComponent();
        SubNavBar.SetTabs(
        [
            new("overview", "Diagnostics Overview"),
            new("scan", "Scan Progress"),
            new("report", "Report Details"),
        ], "overview");
        SubNavBar.SelectionChanged += (_, key) => ApplySubTabVisibility(key);

        if (_isDesignPreview && _previewSnapshot is not null)
        {
            BindDesignPreview(_previewSnapshot);
        }
        else
        {
            RenderIdleProgressMatrix();
            RenderOverview();
            RenderReportDetails();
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
            "overview" => "overview",
            "scan" or "progress" => "scan",
            "report" or "reports" or "details" => "report",
            _ => "overview",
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
        _diagnosticsService.ReportsChanged += OnReportsChanged;
        _ = LoadSavedReportsAsync();
    }

    public void OnNavigatedFrom()
    {
        if (!_isActive)
        {
            return;
        }

        _isActive = false;
        _diagnosticsService.ReportsChanged -= OnReportsChanged;
    }

    private void ApplySubTabVisibility(string key)
    {
        OverviewSection.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ScanProgressSection.Visibility = key == "scan" ? Visibility.Visible : Visibility.Collapsed;
        ReportDetailsSection.Visibility = key == "report" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnReportsChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isActive)
            {
                _ = LoadSavedReportsAsync();
            }
        });
    }

    private async Task LoadSavedReportsAsync()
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
            _persistedReports = await _diagnosticsService.GetRecentReportsAsync(50);

            if (_selectedReport is not null)
            {
                var stillExists = _persistedReports.Any(r => string.Equals(r.Id, _selectedReport.ReportId, StringComparison.OrdinalIgnoreCase));
                if (!stillExists)
                {
                    _selectedReport = null;
                }
            }

            if (_selectedReport is null && _persistedReports.Count > 0)
            {
                var parsed = _diagnosticsService.DeserializeReport(_persistedReports[0]);
                if (parsed.IsSuccess)
                {
                    _selectedReport = parsed.Value;
                }
            }

            RenderOverview();
            RenderReportDetails();
        }
        catch (Exception ex)
        {
            _toastService.Show("Diagnostics Load Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private async void OnRunQuickScanClick(object sender, RoutedEventArgs e) => await ExecuteScanAsync(DiagnosticScanType.Quick);

    private async void OnRunFullScanClick(object sender, RoutedEventArgs e) => await ExecuteScanAsync(DiagnosticScanType.Full);

    private void OnCancelScanClick(object sender, RoutedEventArgs e)
    {
        _cancelActiveScan?.Invoke();
        CancelScanButton.IsEnabled = false;
    }

    private void OnViewReportsClick(object sender, RoutedEventArgs e) => SelectSubTab("report");

    private async Task ExecuteScanAsync(DiagnosticScanType scanType)
    {
        if (_isDesignPreview || _diagnosticsService.IsScanRunning)
        {
            return;
        }

        if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
        {
            await _databaseService.InitializeAsync();
        }

        SelectSubTab("scan");
        SetScanButtonsState(isRunning: true);

        using var scanCts = new CancellationTokenSource();
        _cancelActiveScan = scanCts.Cancel;

        var progress = new Progress<DiagnosticScanProgress>(RenderScanProgress);

        try
        {
            var result = await _diagnosticsService.RunScanAsync(scanType, progress, scanCts.Token);
            if (result.IsSuccess && result.Value is not null)
            {
                _selectedReport = result.Value;
                await LoadSavedReportsAsync();

                var severity = result.Value.HighestSeverity == DiagnosticSeverity.Critical
                    ? DiagnosticSeverity.Warning
                    : result.Value.IsPartial
                        ? DiagnosticSeverity.Information
                        : DiagnosticSeverity.Healthy;

                _toastService.Show(
                    result.Value.IsPartial ? "Diagnostic Scan Saved (Partial)" : "Diagnostic Scan Complete",
                    result.Value.Summary,
                    severity);
                OpenLatestFromProgressButton.IsEnabled = true;
            }
            else
            {
                _toastService.Show("Scan Could Not Start", result.Error?.Message ?? "Diagnostic scan failed.", DiagnosticSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            _toastService.Show("Diagnostic Scan Error", ex.Message, DiagnosticSeverity.Warning);
        }
        finally
        {
            _cancelActiveScan = null;
            SetScanButtonsState(isRunning: false);
        }
    }

    private void SetScanButtonsState(bool isRunning)
    {
        RunQuickScanButton.IsEnabled = !isRunning;
        RunFullScanButton.IsEnabled = !isRunning;
        CancelScanButton.IsEnabled = isRunning;
    }

    private void RenderOverview()
    {
        if (_selectedReport is null)
        {
            DiagnosticsBanner.Tone = StatusChipTone.Info;
            DiagnosticsBanner.Title = "No Local Diagnostic Scan Run Yet";
            DiagnosticsBanner.Message = "Run a Quick Scan (recent sensors, volumes, System events) or Full Scan (7-day Application + System logs & app logs). Every finding cites local evidence and a deterministic rule ID.";
        }
        else
        {
            var r = _selectedReport;
            DiagnosticsBanner.Tone = r.HighestSeverity switch
            {
                DiagnosticSeverity.Critical => StatusChipTone.Critical,
                DiagnosticSeverity.Warning => StatusChipTone.Warning,
                DiagnosticSeverity.Healthy => StatusChipTone.Healthy,
                _ => StatusChipTone.Info,
            };
            DiagnosticsBanner.Title = $"{r.ScanType} Scan  •  {r.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}{(r.IsPartial ? " (Partial Coverage)" : string.Empty)}";
            DiagnosticsBanner.Message = r.Summary;
        }

        RenderHealthCards();
        RenderObservationsBreakdown();
        RenderRecentReportsList();
    }

    private void RenderHealthCards()
    {
        HealthCardsGrid.Children.Clear();
        var findings = _selectedReport?.Findings ?? [];

        var cards = new (string CategoryLabel, string Icon, string DeviceName, string Summary, string Detail, string Chip, StatusChipTone Tone)[]
        {
            BuildHealthCard(
                "Hardware", "\uE950",
                findings,
                [DiagnosticCategory.SensorsAndHardware, DiagnosticCategory.Thermal, DiagnosticCategory.CoolingAndFans, DiagnosticCategory.Memory, DiagnosticCategory.Storage],
                _pollingService.LatestSnapshot.ProviderName),
            BuildHealthCard(
                "Windows OS", "\uE770",
                findings,
                [DiagnosticCategory.WindowsEnvironment, DiagnosticCategory.ApplicationLogs],
                "Permitted Event & App Logs"),
            BuildHealthCard(
                "Game Sessions", "\uE7FC",
                findings,
                [DiagnosticCategory.GameCrashes, DiagnosticCategory.GameDetection, DiagnosticCategory.PerformanceAndFps],
                "Sessions, Library & FPS Probe"),
            BuildHealthCard(
                "Storage & Sync", "\uEDA2",
                findings,
                [DiagnosticCategory.Integrations],
                "SQLite WAL & Isolated Providers"),
        };

        for (var i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(new TextBlock { Text = c.DeviceName, Style = (Style)Application.Current.Resources["CardTitleTextStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            body.Children.Add(new TextBlock { Text = c.Summary, Style = (Style)Application.Current.Resources["CaptionTextStyle"], TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = c.Detail, Style = (Style)Application.Current.Resources["CaptionTextStyle"] });

            var card = new SurfaceCard
            {
                Title = c.CategoryLabel,
                IconGlyph = c.Icon,
                HeaderRight = new StatusChip { Text = c.Chip, Tone = c.Tone },
                CardContent = body,
            };
            Grid.SetColumn(card, i);
            HealthCardsGrid.Children.Add(card);
        }
    }

    private static (string CategoryLabel, string Icon, string DeviceName, string Summary, string Detail, string Chip, StatusChipTone Tone) BuildHealthCard(
        string label,
        string icon,
        IReadOnlyList<DiagnosticFinding> allFindings,
        DiagnosticCategory[] categories,
        string subtitle)
    {
        if (allFindings.Count == 0)
        {
            return (label, icon, subtitle, "Not scanned yet", "Run Quick or Full Scan", "IDLE", StatusChipTone.Neutral);
        }

        var matching = allFindings.Where(f => categories.Contains(f.Category)).ToList();
        var crit = matching.Count(f => f.Severity == DiagnosticSeverity.Critical);
        var warn = matching.Count(f => f.Severity == DiagnosticSeverity.Warning);

        if (crit > 0)
        {
            return (label, icon, subtitle, $"{crit} critical finding(s), {warn} warning(s)", $"{matching.Count} total rule check(s)", "CRITICAL", StatusChipTone.Critical);
        }

        if (warn > 0)
        {
            return (label, icon, subtitle, $"{warn} warning(s) to review", $"{matching.Count} total rule check(s)", "WARNING", StatusChipTone.Warning);
        }

        return (label, icon, subtitle, "No warnings observed", $"{matching.Count} verified observation(s)", "HEALTHY", StatusChipTone.Healthy);
    }

    private void RenderObservationsBreakdown()
    {
        var findings = _selectedReport?.Findings ?? [];
        var observations = findings.Count(f => f.Classification == DiagnosticClassification.Observation);
        var possibleOrSuspected = findings.Count(f => f.Classification is DiagnosticClassification.PossibleIssue or DiagnosticClassification.SuspectedCause);
        var warnings = findings.Count(f => f.Severity == DiagnosticSeverity.Warning);
        var criticals = findings.Count(f => f.Severity == DiagnosticSeverity.Critical);

        ConfirmedObsRow.ValueDisplay = observations.ToString(CultureInfo.InvariantCulture);
        PotentialIssuesRow.ValueDisplay = possibleOrSuspected.ToString(CultureInfo.InvariantCulture);
        WarningsRow.ValueDisplay = warnings.ToString(CultureInfo.InvariantCulture);
        CriticalRow.ValueDisplay = criticals.ToString(CultureInfo.InvariantCulture);
    }

    private void RenderRecentReportsList()
    {
        RecentReportsHost.Children.Clear();
        if (_persistedReports.Count == 0)
        {
            RecentReportsHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE95E",
                Title = "No Local Diagnostic Reports",
                Description = "Run a Quick or Full scan above. All reports stay strictly local in SQLite with personal file paths redacted.",
                StatusText = "0 REPORTS",
                StatusTone = StatusChipTone.Neutral,
            });
            return;
        }

        foreach (var report in _persistedReports.Take(6))
        {
            var captured = report;
            var rowPanel = new Grid { ColumnSpacing = 8 };
            rowPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sensorRow = new SensorRow
            {
                IconGlyph = "\uE95E",
                Label = $"{report.ScanType} Scan  •  {report.FindingsCount} finding(s)",
                SourceLabel = $"{report.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  •  {report.HighestSeverity}",
                ValueDisplay = report.HighestSeverity.ToString().ToUpperInvariant(),
            };
            Grid.SetColumn(sensorRow, 0);
            rowPanel.Children.Add(sensorRow);

            var openBtn = new Button
            {
                Content = "Open",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(openBtn, $"Open {report.ScanType} diagnostic report from {report.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
            openBtn.Click += (_, _) =>
            {
                var parsed = _diagnosticsService.DeserializeReport(captured);
                if (parsed.IsSuccess && parsed.Value is not null)
                {
                    _selectedReport = parsed.Value;
                    RenderOverview();
                    RenderReportDetails();
                    SelectSubTab("report");
                }
            };
            Grid.SetColumn(openBtn, 1);
            rowPanel.Children.Add(openBtn);

            RecentReportsHost.Children.Add(rowPanel);
        }
    }

    private void RenderIdleProgressMatrix()
    {
        ScanStageText.Text = "Ready — click Quick Scan or Full Scan to run deterministic local diagnostics.";
        ScanPercentText.Text = "0%";
        ScanProgressBar.Value = 0;

        var idleStages = new DiagnosticStageStatus[]
        {
            new("hardware", "Hardware Telemetry", "Read-only sensors & fixed OS volumes", DiagnosticStageState.Pending, "Ready"),
            new("thermal", "Cooling & Thermal", "Sustained thermal trend & fan checks", DiagnosticStageState.Pending, "Ready"),
            new("windows", "Windows Environment", "Permitted Event Log & local app logs", DiagnosticStageState.Pending, "Ready"),
            new("games", "Game Processes", "Library, sessions & restoration journal", DiagnosticStageState.Pending, "Ready"),
            new("integrations", "Integrations & Storage", "PresentMon probe, SQLite & rule engine", DiagnosticStageState.Pending, "Ready"),
        };

        RenderMatrixCards(idleStages);
        RenderScanLogLines(["[Ready] Deterministic local rule engine loaded. Zero network uploads; personal file paths redacted."]);
    }

    private void RenderScanProgress(DiagnosticScanProgress p)
    {
        ScanStageText.Text = p.CurrentStageTitle;
        ScanPercentText.Text = $"{p.PercentComplete}%";
        ScanProgressBar.Value = p.PercentComplete;
        RenderMatrixCards(p.Stages);
        RenderScanLogLines(p.LogLines);
    }

    private void RenderMatrixCards(IReadOnlyList<DiagnosticStageStatus> stages)
    {
        ScanMatrixGrid.Children.Clear();
        for (var i = 0; i < Math.Min(5, stages.Count); i++)
        {
            var st = stages[i];
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock { Text = st.Detail, Style = (Style)Application.Current.Resources["CaptionTextStyle"], TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new StatusChip { Text = st.State.ToString().ToUpperInvariant(), Tone = MapStageTone(st.State) });
            var card = new SurfaceCard { Title = st.DisplayName, CardContent = body };
            Grid.SetColumn(card, i);
            ScanMatrixGrid.Children.Add(card);
        }
    }

    private void RenderScanLogLines(IReadOnlyList<string> lines)
    {
        ScanLogHost.Children.Clear();
        foreach (var line in lines.TakeLast(12))
        {
            var tb = new TextBlock
            {
                Text = line,
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            };
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            ScanLogHost.Children.Add(tb);
        }
    }

    private void RenderReportDetails()
    {
        FindingsListHost.Children.Clear();
        var hasReport = _selectedReport is not null;
        ExportReportButton.IsEnabled = hasReport;
        QuickExportReportButton.IsEnabled = hasReport;
        DeleteReportButton.IsEnabled = hasReport;

        if (_selectedReport is null)
        {
            ReportSubtitleText.Text = "No diagnostic report selected.";
            FindingsListHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE95E",
                Title = "No Diagnostic Findings Yet",
                Description = "Click Quick Scan or Full Scan to inspect local hardware trends, storage volumes, permitted Windows Event Log records, and session integrity.",
                StatusText = "EMPTY",
                StatusTone = StatusChipTone.Neutral,
            });
            return;
        }

        var report = _selectedReport;
        var partialTag = report.IsPartial ? $"  •  Partial ({report.PartialReason})" : string.Empty;
        ReportSubtitleText.Text = $"{report.ScanType} Scan ({report.ReportId})  •  {report.GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}  •  {report.Findings.Count} finding(s)  •  Paths Redacted{partialTag}";
        ReportDisclaimerBanner.Message = report.ReasoningDisclaimer;

        foreach (var f in report.Findings)
        {
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock
            {
                Text = $"Evidence ({f.DataSource}): {f.Evidence}",
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                Foreground = (Brush)Application.Current.Resources["TextPrimaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });

            var meta = $"Rule: {f.RuleId} v{f.RuleVersion}  •  Classification: {f.Classification}  •  Confidence: {f.Confidence}";
            if (!string.IsNullOrWhiteSpace(f.RelatedHardware))
            {
                meta += $"  •  Hardware: {f.RelatedHardware}";
            }

            if (!string.IsNullOrWhiteSpace(f.RelatedGameOrSession))
            {
                meta += $"  •  Related: {f.RelatedGameOrSession}";
            }

            body.Children.Add(new TextBlock
            {
                Text = meta,
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = $"Recommended Next Investigation: {f.RecommendedNextInvestigation}",
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            if (f.ProposedAction is { } action)
            {
                var actionPanel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
                actionPanel.Children.Add(new TextBlock
                {
                    Text = $"Optional Reversible Action: {action.Title}",
                    Style = (Style)Application.Current.Resources["CardTitleTextStyle"],
                });
                actionPanel.Children.Add(new TextBlock
                {
                    Text = $"Exact Change: {action.ExactChangeDescription}  |  Risk: {action.RiskAssessment}",
                    Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                    TextWrapping = TextWrapping.Wrap,
                });

                var approveBtn = new Button
                {
                    Content = "Review & Approve...",
                    Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                AutomationProperties.SetName(approveBtn, $"Review and approve optional action: {action.Title}");
                approveBtn.Click += async (_, _) => await ReviewAndApproveActionAsync(action);
                actionPanel.Children.Add(approveBtn);
                body.Children.Add(actionPanel);
            }

            FindingsListHost.Children.Add(new SurfaceCard
            {
                Title = f.Title,
                Subtitle = $"{f.Category}  •  {f.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
                IconGlyph = "\uE95E",
                HeaderRight = new StatusChip
                {
                    Text = $"{f.Severity.ToString().ToUpperInvariant()} • {f.Classification.ToString().ToUpperInvariant()}",
                    Tone = StatusToneMapper.FromSeverity(f.Severity),
                },
                CardContent = body,
            });
        }
    }

    private async Task ReviewAndApproveActionAsync(DiagnosticProposedAction action)
    {
        var details = $"Exact Change:\n{action.ExactChangeDescription}\n\n" +
                      $"Evidence:\n{action.EvidenceReference}\n\n" +
                      $"Risk Assessment:\n{action.RiskAssessment}\n\n" +
                      $"Reversible: {(action.IsReversible ? "Yes" : "No")}";

        var approved = await _dialogService.ShowConfirmationAsync(
            $"Approve Optional Action: {action.Title}?",
            details,
            "Approve Action");

        if (!approved)
        {
            return;
        }

        if (string.Equals(action.ActionId, "enable-readonly-monitoring", StringComparison.OrdinalIgnoreCase))
        {
            var opts = await _settingsStore.LoadAsync();
            var saved = await _settingsStore.SaveAsync(opts with { MonitoringEnabled = true, MonitoringPreset = MonitoringPreset.LowResource, PollingIntervalMs = 2000 });
            if (saved.IsSuccess)
            {
                _pollingService.SetPreset(MonitoringPreset.LowResource, 2000);
                await _pollingService.StartAsync();
                _toastService.Show("Read-Only Monitoring Enabled", "Low Resource (2.0s) hardware monitoring started after your explicit approval.", DiagnosticSeverity.Healthy);
            }
        }
        else if (string.Equals(action.ActionId, "review-profile-recovery", StringComparison.OrdinalIgnoreCase))
        {
            _navigationService.NavigateTo(NavigationRoute.Profiles);
        }
    }

    private async void OnExportReportClick(object sender, RoutedEventArgs e)
    {
        if (_selectedReport is null)
        {
            return;
        }

        var suggested = $"gamepilot-diagnostics-{_selectedReport.ScanType.ToString().ToLowerInvariant()}-{_selectedReport.GeneratedUtc:yyyyMMdd-HHmmss}.json";
        var path = await _filePickerService.PickJsonSavePathAsync(suggested);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var res = await _diagnosticsService.ExportReportAsync(_selectedReport, path);
        if (res.IsSuccess && res.Value is not null)
        {
            _toastService.Show("Diagnostic Report Exported", $"Saved redacted local JSON ({res.Value.FindingsCount} findings) to {res.Value.FilePath}.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Export Failed", res.Error?.Message ?? "Could not export diagnostic report.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnQuickExportReportClick(object sender, RoutedEventArgs e)
    {
        if (_selectedReport is null)
        {
            return;
        }

        var res = await _diagnosticsService.ExportReportAsync(_selectedReport, destinationFilePath: null);
        if (res.IsSuccess && res.Value is not null)
        {
            _toastService.Show("Diagnostic Report Exported", $"Saved redacted local JSON to {res.Value.FilePath}.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Export Failed", res.Error?.Message ?? "Could not export diagnostic report.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnDeleteReportClick(object sender, RoutedEventArgs e)
    {
        if (_selectedReport is null)
        {
            return;
        }

        if (_options.ConfirmDestructiveActions)
        {
            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"Delete Diagnostic Report '{_selectedReport.ReportId}'?",
                "This permanently removes the selected local diagnostic report from SQLite storage.",
                "Delete Report");
            if (!confirmed)
            {
                return;
            }
        }

        var deletedId = _selectedReport.ReportId;
        var res = await _diagnosticsService.DeleteReportAsync(deletedId);
        if (res.IsSuccess && res.Value)
        {
            _selectedReport = null;
            await LoadSavedReportsAsync();
            _toastService.Show("Report Deleted", $"Removed diagnostic report '{deletedId}' locally.", DiagnosticSeverity.Information);
        }
        else
        {
            _toastService.Show("Delete Failed", res.Error?.Message ?? "Could not delete diagnostic report.", DiagnosticSeverity.Warning);
        }
    }

    private void BindDesignPreview(DiagnosticsSnapshot preview)
    {
        RunQuickScanButton.IsEnabled = false;
        RunFullScanButton.IsEnabled = false;
        CancelScanButton.IsEnabled = false;
        ExportReportButton.IsEnabled = false;
        QuickExportReportButton.IsEnabled = false;
        DeleteReportButton.IsEnabled = false;

        DiagnosticsBanner.Title = $"{preview.OverallHealthSummary}  •  {preview.LastScanLabel}";
        DiagnosticsBanner.Message = preview.Header.Message;
        DiagnosticsBanner.Tone = StatusChipTone.Info;

        ConfirmedObsRow.ValueDisplay = preview.ConfirmedObservationsCount.ToString(CultureInfo.InvariantCulture);
        PotentialIssuesRow.ValueDisplay = preview.PotentialIssuesCount.ToString(CultureInfo.InvariantCulture);
        WarningsRow.ValueDisplay = preview.WarningsCount.ToString(CultureInfo.InvariantCulture);
        CriticalRow.ValueDisplay = preview.CriticalErrorsCount.ToString(CultureInfo.InvariantCulture);
    }

    private static StatusChipTone MapStageTone(DiagnosticStageState state) => state switch
    {
        DiagnosticStageState.Completed => StatusChipTone.Healthy,
        DiagnosticStageState.Running => StatusChipTone.Info,
        DiagnosticStageState.Partial or DiagnosticStageState.Restricted => StatusChipTone.Warning,
        DiagnosticStageState.Failed => StatusChipTone.Critical,
        _ => StatusChipTone.Neutral,
    };
}
