using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Navigation;

namespace TRex.GamePilot.Core.Notifications;

public enum NotificationCategory
{
    System = 0,
    Thermal = 1,
    Memory = 2,
    Profile = 3,
    Session = 4,
    Integration = 5,
    Diagnostics = 6,
}

public enum NotificationPublishStatus
{
    Published = 0,
    SuppressedByCategory = 1,
    SuppressedByCooldown = 2,
    SuppressedByQuietHours = 3,
    SuppressedByActiveGame = 4,
    SuppressedDuplicate = 5,
}

public enum CloseBehaviorDecision
{
    MinimizeToTray = 0,
    ExitApplication = 1,
    Cancel = 2,
}

public sealed record NotificationRecord(
    string Id,
    NotificationCategory Category,
    DiagnosticSeverity Severity,
    string Title,
    string Message,
    string DeduplicationKey,
    DateTimeOffset CreatedUtc,
    bool IsRead,
    bool IsDismissed,
    NavigationRoute? ActionRoute,
    string? ActionLabel,
    bool DeliveredToWindows);

public sealed record NotificationPublishRequest(
    NotificationCategory Category,
    DiagnosticSeverity Severity,
    string Title,
    string Message,
    string? DeduplicationKey = null,
    NavigationRoute? ActionRoute = null,
    string? ActionLabel = null,
    bool BypassCooldown = false,
    bool RequestWindowsDesktopToast = true);

public sealed record NotificationPublishResult(
    NotificationPublishStatus Status,
    NotificationRecord? Record,
    bool DeliveredToWindows,
    string Detail);

public sealed record WindowsNotificationCapability(
    bool IsSupported,
    bool IsPermissionGranted,
    string StatusMessage);

public sealed record StartupRegistrationStatus(
    bool IsSupported,
    bool IsEnabled,
    bool StartsMinimizedToTray,
    string? RegisteredCommandLine,
    string RegistryKeyPath,
    string StatusMessage);

public sealed record LifecycleShutdownSummary(
    bool ActiveSessionStopped,
    bool ActiveProfileRestored,
    bool PollingStopped,
    bool ProcessMonitorStopped,
    int IntegrationsDisconnected,
    IReadOnlyList<string> Warnings);
