using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Notifications;

public interface INotificationRepository
{
    Task<IReadOnlyList<NotificationRecord>> GetActiveAsync(int limit = 200, CancellationToken cancellationToken = default);

    Task<OperationResult<NotificationRecord>> InsertAsync(NotificationRecord record, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> MarkReadAsync(string id, CancellationToken cancellationToken = default);

    Task<OperationResult<int>> MarkAllReadAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DismissAsync(string id, CancellationToken cancellationToken = default);

    Task<OperationResult<int>> ClearAllAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<int>> PruneOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default);
}

/// <summary>
/// Platform abstraction for optional Windows desktop toast notifications.
/// Must gracefully degrade when OS permissions or package identity do not support desktop toasts.
/// </summary>
public interface IWindowsDesktopNotificationSender
{
    WindowsNotificationCapability GetCapability();

    OperationResult<bool> TrySend(NotificationRecord record);
}

/// <summary>
/// Coordinated Notification Centre managing persisted alerts, severity/category filtering,
/// cooldowns, deduplication, quiet hours, active-game suppression, and optional Windows desktop delivery.
/// </summary>
public interface INotificationCenterService : IDisposable
{
    int UnreadCount { get; }

    WindowsNotificationCapability WindowsCapability { get; }

    event EventHandler? NotificationsChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NotificationRecord>> GetNotificationsAsync(int limit = 200, CancellationToken cancellationToken = default);

    Task<NotificationPublishResult> PublishAsync(
        NotificationPublishRequest request,
        CancellationToken cancellationToken = default);

    Task EvaluateTelemetryTickAsync(
        HardwarePollSnapshot snapshot,
        ActiveGameSessionState? activeGame,
        string? activeProfileId = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> MarkReadAsync(string id, CancellationToken cancellationToken = default);

    Task<OperationResult<int>> MarkAllReadAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DismissAsync(string id, CancellationToken cancellationToken = default);

    Task<OperationResult<int>> ClearAllAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<int>> PruneExpiredAsync(CancellationToken cancellationToken = default);

    bool IsWithinQuietHours(TimeSpan localTimeOfDay, int startHour, int endHour);
}

/// <summary>
/// Standard-user opt-in Windows sign-in startup registration (HKCU Run key only; never installs a service or elevates).
/// </summary>
public interface IStartupRegistrationService
{
    StartupRegistrationStatus InspectStatus();

    OperationResult<StartupRegistrationStatus> SetStartupEnabled(bool enabled, bool startMinimizedToTray);
}

/// <summary>
/// Coordinates full application shutdown: stops recording cleanly, restores supported profile overrides,
/// halts background polling/process workers, and disconnects optional integrations.
/// </summary>
public interface IAppLifecycleCoordinator
{
    bool HasActiveRecordingSession { get; }

    Task<LifecycleShutdownSummary> ExecuteCleanShutdownAsync(CancellationToken cancellationToken = default);
}
