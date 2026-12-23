using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Performance;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.Infrastructure.Lifecycle;

internal static partial class LifecycleLog
{
    [LoggerMessage(EventId = 12101, Level = LogLevel.Information, Message = "Clean shutdown complete (sessionStopped={Session}, profileRestored={Profile}, pollingStopped={Polling}, processStopped={Process}, integrationsDisconnected={Integrations}).")]
    public static partial void ShutdownComplete(ILogger logger, bool session, bool profile, bool polling, bool process, int integrations);

    [LoggerMessage(EventId = 12102, Level = LogLevel.Warning, Message = "Shutdown step '{Step}' encountered a non-fatal error: {Error}")]
    public static partial void ShutdownStepWarning(ILogger logger, string step, string error);
}

/// <summary>
/// Orchestrates the full Phase 12 clean shutdown sequence:
/// 1) Finalize & persist any active recording session,
/// 2) Restore any active reversible profile overrides,
/// 3) Stop background game process monitoring,
/// 4) Stop hardware sensor polling,
/// 5) Disconnect all optional third-party integrations.
/// Each step is isolated so a failure in one stage never strands subsequent cleanup.
/// </summary>
public sealed class AppLifecycleCoordinator : IAppLifecycleCoordinator
{
    private readonly IPerformanceSessionService _performanceService;
    private readonly IProfileEngineService _profileEngine;
    private readonly IGameProcessMonitorService _processMonitor;
    private readonly ISensorPollingService? _pollingService;
    private readonly IIntegrationHubService? _integrationHub;
    private readonly ILogger<AppLifecycleCoordinator> _logger;

    public AppLifecycleCoordinator(
        IPerformanceSessionService performanceService,
        IProfileEngineService profileEngine,
        IGameProcessMonitorService processMonitor,
        ILogger<AppLifecycleCoordinator> logger,
        ISensorPollingService? pollingService = null,
        IIntegrationHubService? integrationHub = null)
    {
        _performanceService = performanceService ?? throw new ArgumentNullException(nameof(performanceService));
        _profileEngine = profileEngine ?? throw new ArgumentNullException(nameof(profileEngine));
        _processMonitor = processMonitor ?? throw new ArgumentNullException(nameof(processMonitor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pollingService = pollingService;
        _integrationHub = integrationHub;
    }

    public bool HasActiveRecordingSession => _performanceService.ActiveSession is not null;

    public async Task<LifecycleShutdownSummary> ExecuteCleanShutdownAsync(CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        var sessionStopped = false;
        var profileRestored = false;
        var processStopped = false;
        var pollingStopped = false;
        var integrationsDisconnected = 0;

        // 1. Stop and flush active gaming/manual performance session cleanly.
        try
        {
            if (_performanceService.ActiveSession is not null)
            {
                var stopRes = await _performanceService.StopActiveSessionAsync("AppExit", cancellationToken).ConfigureAwait(false);
                sessionStopped = stopRes.IsSuccess;
                if (stopRes.IsFailure)
                {
                    warnings.Add($"Active session stop warning: {stopRes.Error?.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            LifecycleLog.ShutdownStepWarning(_logger, "StopActiveSession", ex.Message);
            warnings.Add($"Active session stop exception: {ex.Message}");
        }

        // 2. Restore any active reversible profile overrides cleanly.
        try
        {
            if (_profileEngine.ActiveProfile is not null)
            {
                var restoreRes = await _profileEngine.DeactivateActiveProfileAsync("AppExit", cancellationToken).ConfigureAwait(false);
                profileRestored = restoreRes.IsSuccess;
                if (restoreRes.IsFailure)
                {
                    warnings.Add($"Profile restoration warning: {restoreRes.Error?.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            LifecycleLog.ShutdownStepWarning(_logger, "DeactivateActiveProfile", ex.Message);
            warnings.Add($"Profile restoration exception: {ex.Message}");
        }

        // 3. Halt background game process monitor unconditionally (guards startup race before _loopTask assignment).
        try
        {
            await _processMonitor.StopAsync(cancellationToken).ConfigureAwait(false);
            processStopped = !_processMonitor.IsRunning;
        }
        catch (Exception ex)
        {
            LifecycleLog.ShutdownStepWarning(_logger, "StopProcessMonitor", ex.Message);
            warnings.Add($"Process monitor stop exception: {ex.Message}");
        }

        // 4. Halt hardware polling loop unconditionally.
        try
        {
            if (_pollingService is not null)
            {
                await _pollingService.StopAsync(cancellationToken).ConfigureAwait(false);
                pollingStopped = !_pollingService.IsRunning;
            }
            else
            {
                pollingStopped = true;
            }
        }
        catch (Exception ex)
        {
            LifecycleLog.ShutdownStepWarning(_logger, "StopSensorPolling", ex.Message);
            warnings.Add($"Sensor polling stop exception: {ex.Message}");
        }

        // 5. Disconnect all optional integrations cleanly.
        try
        {
            if (_integrationHub is not null)
            {
                integrationsDisconnected = await _integrationHub.DisconnectAllAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LifecycleLog.ShutdownStepWarning(_logger, "DisconnectIntegrations", ex.Message);
            warnings.Add($"Optional integrations disconnect exception: {ex.Message}");
        }

        LifecycleLog.ShutdownComplete(_logger, sessionStopped, profileRestored, pollingStopped, processStopped, integrationsDisconnected);

        return new LifecycleShutdownSummary(
            ActiveSessionStopped: sessionStopped,
            ActiveProfileRestored: profileRestored,
            PollingStopped: pollingStopped,
            ProcessMonitorStopped: processStopped,
            IntegrationsDisconnected: integrationsDisconnected,
            Warnings: warnings);
    }
}
