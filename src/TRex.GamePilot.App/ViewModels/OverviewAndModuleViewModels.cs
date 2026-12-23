using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.App.ViewModels;

public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ISensorPollingService _pollingService;
    private readonly IHardwareProjectionService _projectionService;
    private readonly IGameProcessMonitorService _processMonitor;
    private readonly IProfileEngineService _profileEngine;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    public OverviewViewModel(
        IWorkspacePageDataProvider dataProvider,
        ISensorPollingService pollingService,
        IHardwareProjectionService projectionService,
        IGameProcessMonitorService processMonitor,
        IProfileEngineService profileEngine,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _projectionService = projectionService ?? throw new ArgumentNullException(nameof(projectionService));
        _processMonitor = processMonitor ?? throw new ArgumentNullException(nameof(processMonitor));
        _profileEngine = profileEngine ?? throw new ArgumentNullException(nameof(profileEngine));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        Snapshot = BuildCurrentSnapshot();
    }

    public OverviewSnapshot Snapshot { get; private set; }

    public ActiveGameSessionState? LiveGameSession => _dataProvider.IsDesignPreviewMode ? null : _processMonitor.ActiveGame;

    public bool IsDesignPreview => _dataProvider.IsDesignPreviewMode;

    public bool HasActiveGame => !string.IsNullOrWhiteSpace(Snapshot.ActiveGameTitle);

    public int ChartWindowSeconds =>
        Math.Max(30, (int)Math.Round(_pollingService.PollingInterval.TotalSeconds * 60));

    public event EventHandler<OverviewSnapshot>? SnapshotRefreshed;

    public void RefreshProjection()
    {
        Snapshot = BuildCurrentSnapshot();
        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(HasActiveGame));
        SnapshotRefreshed?.Invoke(this, Snapshot);
    }

    private OverviewSnapshot BuildCurrentSnapshot()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            return _dataProvider.GetOverview();
        }

        var projected = _projectionService.ProjectOverview(
            _pollingService.LatestSnapshot,
            _pollingService.GetSensorHistory,
            _pollingService.ActivePreset,
            _pollingService.PollingInterval,
            _pollingService.IsRunning);

        var active = _processMonitor.ActiveGame;
        var activeProfile = _profileEngine.ActiveProfile;
        if (active is null)
        {
            if (activeProfile is not null)
            {
                return projected with
                {
                    ActiveGameTitle = $"Profile Active: {activeProfile.ProfileName}",
                    ActiveGameProfile = $"Activated manually ({activeProfile.ActiveJournalEntryIds.Count} journaled change(s))",
                    ActiveGameDuration = $"Active since {activeProfile.ActivatedUtc.ToLocalTime():HH:mm:ss}",
                };
            }

            return projected;
        }

        var elapsed = DateTimeOffset.UtcNow - active.StartedUtc;
        var durationLabel = elapsed.TotalMinutes >= 1
            ? $"Running {(int)elapsed.TotalMinutes}m • PID {active.ProcessId} ({active.ProcessName})"
            : $"Running <1m • PID {active.ProcessId} ({active.ProcessName})";
        var profileLabel = activeProfile?.ProfileName ?? "Global Default";

        return projected with
        {
            ActiveGameTitle = active.IsAmbiguous
                ? $"Ambiguous Process: {active.ProcessName}"
                : active.GameTitle,
            ActiveGameProfile = active.IsAmbiguous
                ? "Confirm game association in Game Library"
                : $"{profileLabel} • {GameLauncherDisplay.ToConfidenceLabel(active.MatchConfidence)}",
            ActiveGameDuration = active.TransitionNote ?? durationLabel,
        };
    }

    [RelayCommand]
    private async Task RefreshNowAsync()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            _toastService.Show("Design Preview Active", "Manual refresh is disabled in debug design-preview mode.", DiagnosticSeverity.Information);
            return;
        }

        await _pollingService.PollOnceAsync();
        RefreshProjection();
        _toastService.Show(
            "Sensors Refreshed",
            $"Read-only poll completed via {_pollingService.LatestSnapshot.ProviderName}.",
            DiagnosticSeverity.Healthy);
    }

    [RelayCommand]
    private void OpenHardware() => _navigationService.NavigateTo(NavigationRoute.Hardware);

    [RelayCommand]
    private void OpenGameLibrary() => _navigationService.NavigateTo(NavigationRoute.GameLibrary);

    [RelayCommand]
    private void OpenDiagnostics() => _navigationService.NavigateTo(NavigationRoute.Diagnostics);

    [RelayCommand]
    private void OpenProfiles() => _navigationService.NavigateTo(NavigationRoute.Profiles);

    [RelayCommand]
    private void OpenRgbLighting() => _navigationService.NavigateTo(NavigationRoute.RgbLighting);

    [RelayCommand]
    private void OpenPerformance() => _navigationService.NavigateTo(NavigationRoute.Performance);

    [RelayCommand]
    private void ShowProviderInfo()
    {
        var title = Snapshot.Header.IsDesignPreview
            ? "Design Preview Active (DEBUG Only)"
            : $"Hardware Provider: {Snapshot.Header.ProviderName}";
        _toastService.Show(title, Snapshot.Header.Message, DiagnosticSeverity.Information);
    }
}
