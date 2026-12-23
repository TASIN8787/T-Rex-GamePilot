using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;

namespace TRex.GamePilot.App.Views;

public sealed partial class CoolingPage : UserControl, IActivatablePage
{
    private static readonly CoolingCurveProfile QuietCurve = new(
        "Quiet (Reference Preview)",
        [new(30, 25), new(50, 35), new(70, 55), new(85, 80), new(95, 100)],
        25, 70, 85, 4, 3);

    private static readonly CoolingCurveProfile BalancedCurve = new(
        "Balanced (Reference Preview)",
        [new(30, 30), new(50, 45), new(68, 65), new(80, 88), new(90, 100)],
        30, 68, 90, 3, 2);

    private static readonly CoolingCurveProfile PerformanceCurve = new(
        "Performance (Reference Preview)",
        [new(30, 40), new(45, 55), new(62, 78), new(75, 95), new(85, 100)],
        40, 62, 100, 2, 1);

    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ISensorPollingService _pollingService;
    private readonly IHardwareProjectionService _projectionService;
    private readonly ICoolingControlService _coolingControlService;
    private readonly IIntegrationHubService _integrationHubService;
    private readonly IAppDialogService _dialogService;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private CoolingSnapshot _snapshot;
    private CoolingCurveProfile _previewProfile = BalancedCurve;
    private bool _isSubscribed;
    private int _pendingUiUpdate;

    public CoolingPage(
        IWorkspacePageDataProvider dataProvider,
        ISensorPollingService pollingService,
        IHardwareProjectionService projectionService,
        ICoolingControlService coolingControlService,
        IIntegrationHubService integrationHubService,
        IAppDialogService dialogService,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _projectionService = projectionService ?? throw new ArgumentNullException(nameof(projectionService));
        _coolingControlService = coolingControlService ?? throw new ArgumentNullException(nameof(coolingControlService));
        _integrationHubService = integrationHubService ?? throw new ArgumentNullException(nameof(integrationHubService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _snapshot = BuildCurrentSnapshot();

        InitializeComponent();
        SubNavBar.SetTabs(
        [
            new("overview", "Cooling Overview"),
            new("curve", "Fan-Curve Editor"),
        ], "overview");
        SubNavBar.SelectionChanged += (_, key) => ApplySubTabVisibility(key);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        BindSnapshot();
        RenderCurvePreview();
    }

    public void SelectSubTab(string key)
    {
        var normalized = string.Equals(key, "curve", StringComparison.OrdinalIgnoreCase) ? "curve" : "overview";
        SubNavBar.SelectTab(normalized);
        ApplySubTabVisibility(normalized);
    }

    public void OnNavigatedTo()
    {
        Subscribe();
        _snapshot = BuildCurrentSnapshot();
        BindSnapshot();
        _ = InspectCoolingCapabilityAsync();
    }

    public void OnNavigatedFrom()
    {
        Unsubscribe();
    }

    private void ApplySubTabVisibility(string key)
    {
        OverviewSection.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
        CurveEditorSection.Visibility = key == "curve" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        _snapshot = BuildCurrentSnapshot();
        BindSnapshot();
        _ = InspectCoolingCapabilityAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

    private async Task InspectCoolingCapabilityAsync()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return;
        }

        await _coolingControlService.InspectCapabilityAsync();
        BindCapabilityState();
        RenderCurvePreview();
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
        if (dispatcher is null || Interlocked.Exchange(ref _pendingUiUpdate, 1) != 0)
        {
            return;
        }

        if (!dispatcher.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _pendingUiUpdate, 0);
            if (_isSubscribed)
            {
                _snapshot = BuildCurrentSnapshot();
                BindSnapshot();
            }
        }))
        {
            Interlocked.Exchange(ref _pendingUiUpdate, 0);
        }
    }

    private CoolingSnapshot BuildCurrentSnapshot()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return _dataProvider.GetCooling();
        }

        return _projectionService.ProjectCooling(
            _pollingService.LatestSnapshot,
            _pollingService.IsRunning);
    }

    private void BindSnapshot()
    {
        CoolingStatusChip.Text = _snapshot.Header.StatusLabel;
        CoolingStatusChip.Tone = _snapshot.Header.IsDesignPreview
            ? StatusChipTone.Info
            : StatusToneMapper.FromAvailability(_snapshot.Header.State);

        BindCapabilityState();

        FansHost.Children.Clear();
        if (_snapshot.Fans.Count == 0)
        {
            FansHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uE9CA",
                Title = "No Supported Fan RPM Sensors Found",
                Description = "No read-only fan tachometer channels were exposed in standard-user mode. Direct fan curve writes remain disabled; motherboard BIOS/VBIOS curves stay active.",
                StatusText = "READ-ONLY • UNAVAILABLE",
                StatusTone = StatusChipTone.Neutral,
            });
        }
        else
        {
            var stack = new StackPanel { Spacing = 8 };
            foreach (var fan in _snapshot.Fans)
            {
                stack.Children.Add(new SensorRow
                {
                    IconGlyph = "\uE9CA",
                    Label = fan.Name,
                    SourceLabel = $"Source: {fan.SourceSensor}  •  {fan.ControlMode}",
                    ValueDisplay = $"{fan.RpmDisplay} ({fan.DutyDisplay})",
                });
            }

            FansHost.Children.Add(stack);
        }
    }

    private void BindCapabilityState()
    {
        var cap = _coolingControlService.CurrentCapability;

        CapabilityBanner.Title = cap.DirectControlSupported
            ? $"Control Provider Active: {cap.ProviderName}"
            : "Read-Only Fan Monitoring  •  Direct Control Disabled";
        CapabilityBanner.Message = cap.StatusMessage;
        CapabilityBanner.Tone = cap.DirectControlSupported ? StatusChipTone.Healthy : StatusChipTone.Warning;

        FanControlHandoffText.Text = cap.CompanionHandoffAvailable
            ? $"Detected installed FanControl at: {cap.DetectedCompanionPath}. Click Open FanControl to adjust fan curves safely inside FanControl."
            : "FanControl is not installed on this PC. FanControl exposes in-process plugins rather than an external IPC control API, so GamePilot keeps monitoring read-only and uses a safe companion hand-off when installed.";

        OpenFanControlButton.IsEnabled = cap.CompanionHandoffAvailable;
        ToolTipService.SetToolTip(OpenFanControlButton, cap.CompanionHandoffAvailable
            ? $"Launch verified local FanControl ({cap.DetectedCompanionPath})"
            : "Install FanControl separately or configure its path in Integrations to enable hand-off.");
    }

    private void RenderCurvePreview()
    {
        var preview = _coolingControlService.PreviewCurve(_previewProfile);

        CurvePreviewBanner.Tone = preview.CanApplyDirectly ? StatusChipTone.Healthy : StatusChipTone.Warning;
        CurvePreviewBanner.Title = preview.CanApplyDirectly
            ? $"Preview Ready: {_previewProfile.Name}"
            : $"Read-Only Preview: {_previewProfile.Name} (Direct Apply Disabled)";
        CurvePreviewBanner.Message = preview.CanApplyDirectly
            ? $"{preview.ExactChangeSummary} Fail-safe: {preview.FailSafeFallback}"
            : $"{preview.ExactChangeSummary} {preview.BlockedReason}";

        FanCurveChart.Title = $"Fan Speed (%) vs. Temperature (°C) — {_previewProfile.Name}";
        FanCurveChart.PrimaryLegend = preview.CanApplyDirectly ? "Staged Curve (%)" : "Reference Preview (%)";
        FanCurveChart.SecondaryLegend = string.Empty;
        FanCurveChart.UnitSuffix = "%";
        FanCurveChart.SetXAxisLabels("30°C", "50°C", "68°C", "80°C", "95°C");
        FanCurveChart.SetSeries(_previewProfile.Points.Select(p => p.DutyPercent).ToList());

        MinSpeedRow.ValueDisplay = $"{_previewProfile.MinSpeedPercent}%";
        TargetTempRow.ValueDisplay = $"{_previewProfile.TargetTempCelsius}°C";
        MaxSpeedRow.ValueDisplay = $"{_previewProfile.MaxSpeedPercent}%";
        HysteresisRow.ValueDisplay = $"{_previewProfile.HysteresisCelsius}°C";
        ResponseRow.ValueDisplay = $"{_previewProfile.ResponseSeconds}s";

        ApplyCurveButton.IsEnabled = preview.CanApplyDirectly;
        RestoreCurveButton.IsEnabled = preview.CanApplyDirectly && _coolingControlService.AppliedCurve is not null;
    }

    private void OnPreviewQuietClick(object sender, RoutedEventArgs e)
    {
        _previewProfile = QuietCurve;
        RenderCurvePreview();
        SelectSubTab("curve");
    }

    private void OnPreviewBalancedClick(object sender, RoutedEventArgs e)
    {
        _previewProfile = BalancedCurve;
        RenderCurvePreview();
        SelectSubTab("curve");
    }

    private void OnPreviewPerformanceClick(object sender, RoutedEventArgs e)
    {
        _previewProfile = PerformanceCurve;
        RenderCurvePreview();
        SelectSubTab("curve");
    }

    private async void OnApplyCurveClick(object sender, RoutedEventArgs e)
    {
        var preview = _coolingControlService.PreviewCurve(_previewProfile);
        if (!preview.CanApplyDirectly)
        {
            _toastService.Show("Direct Control Disabled", preview.BlockedReason ?? "No verified control provider connected.", DiagnosticSeverity.Warning);
            return;
        }

        var approved = await _dialogService.ShowConfirmationAsync(
            $"Apply Cooling Curve '{_previewProfile.Name}'?",
            $"{preview.ExactChangeSummary}\n\nFail-safe fallback:\n{preview.FailSafeFallback}",
            "Apply Curve");
        if (!approved)
        {
            return;
        }

        var res = await _coolingControlService.ApplyCurveAsync(_previewProfile, explicitUserApproval: true);
        if (res.IsSuccess)
        {
            _toastService.Show("Cooling Curve Applied", $"Confirmed '{_previewProfile.Name}'.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Cooling Apply Failed", res.Error?.Message ?? "Provider rejected curve.", DiagnosticSeverity.Warning);
        }

        RenderCurvePreview();
    }

    private async void OnRestoreCurveClick(object sender, RoutedEventArgs e)
    {
        var res = await _coolingControlService.RestoreDefaultsAsync();
        if (res.IsSuccess)
        {
            _toastService.Show("BIOS Defaults Restored", "Custom cooling curve cleared; hardware BIOS fallback active.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Restore Notice", res.Error?.Message ?? "BIOS defaults remain active.", DiagnosticSeverity.Information);
        }

        RenderCurvePreview();
    }

    private async void OnOpenFanControlClick(object sender, RoutedEventArgs e)
    {
        var res = await _coolingControlService.LaunchFanControlHandoffAsync();
        if (res.IsSuccess)
        {
            _toastService.Show("FanControl Launched", "Opened installed FanControl companion application safely.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("FanControl Hand-Off Unavailable", res.Error?.Message ?? "FanControl.exe not found.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnOpenFanControlDocsClick(object sender, RoutedEventArgs e)
    {
        var res = await _integrationHubService.OpenDocumentationAsync("fancontrol");
        if (res.IsFailure)
        {
            _toastService.Show("Documentation Notice", res.Error?.Message ?? "Visit https://getfancontrol.com/.", DiagnosticSeverity.Information);
        }
    }

    private void OnOpenCurveTabClick(object sender, RoutedEventArgs e) => SelectSubTab("curve");

    private void OnOpenProfilesClick(object sender, RoutedEventArgs e) => _navigationService.NavigateTo(NavigationRoute.Profiles);

    private void OnOpenIntegrationsClick(object sender, RoutedEventArgs e) => _navigationService.NavigateTo(NavigationRoute.Integrations);
}
