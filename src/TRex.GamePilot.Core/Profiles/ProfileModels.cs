using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Profiles;

public enum BackgroundRuleMode
{
    NotifyOnly = 0,
    GracefulCloseAndRelaunch = 1,
}

public enum ProfileActivationTrigger
{
    Manual = 0,
    GameProcessDetected = 1,
}

public sealed record ProfileNotificationPreferences(
    bool ThermalAlerts = true,
    bool MemoryPressureAlerts = true,
    bool SuppressNonCriticalDuringGame = false);

public sealed record CompanionAppRule(
    string ExecutablePath,
    string DisplayName,
    string? Arguments = null,
    bool CloseGracefullyOnExit = false,
    bool IsApproved = false);

public sealed record BackgroundAppRule(
    string ProcessName,
    string? ExecutablePath,
    BackgroundRuleMode Mode = BackgroundRuleMode.NotifyOnly,
    bool IsApproved = false);

public sealed record WindowsPowerPlanInfo(
    Guid SchemeGuid,
    string FriendlyName,
    bool IsActive);

public sealed record PowerPlanCapabilityStatus(
    bool IsSupported,
    bool CanSwitchPlans,
    WindowsPowerPlanInfo? ActivePlan,
    IReadOnlyList<WindowsPowerPlanInfo> AvailablePlans,
    string StatusMessage);

public sealed record ProfileActionPreviewItem(
    string ActionType,
    string TargetDisplay,
    string CurrentValue,
    string ProposedValue,
    bool RequiresApproval,
    bool IsApproved,
    bool IsSupported,
    bool WillExecute,
    string ReversibilityNote,
    string? BlockReason = null);

public sealed record ProfileActivationPreview(
    string ProfileId,
    string ProfileName,
    IReadOnlyList<ProfileActionPreviewItem> Actions,
    string CrashRecoveryNotice);

public sealed record ActiveProfileState(
    string ProfileId,
    string ProfileName,
    ProfileActivationTrigger Trigger,
    string? TriggerGameId,
    string? TriggerGameTitle,
    DateTimeOffset ActivatedUtc,
    IReadOnlyList<string> ActiveJournalEntryIds,
    IReadOnlyList<string> ExecutionNotices);

public sealed record UnfinishedJournalInspectionItem(
    string JournalEntryId,
    string ProfileId,
    string ActionType,
    string TargetKey,
    string OriginalValue,
    string AppliedValue,
    string CurrentSystemValue,
    bool SafeToAutoRestore,
    bool AlreadyMatchesOriginal,
    bool UserModifiedConflict,
    string Explanation);

public sealed record JournalRecoveryReport(
    int RestoredCount,
    int AlreadyRestoredCount,
    int SkippedConflictCount,
    int FailedCount,
    IReadOnlyList<string> Messages);

public static class ProfileActionTypes
{
    public const string MonitoringPreset = "MonitoringPreset";
    public const string WindowsPowerPlan = "WindowsPowerPlan";
    public const string CompanionAppLaunch = "CompanionAppLaunch";
    public const string BackgroundAppAllowlist = "BackgroundAppAllowlist";
}

public static class ProfileJournalStates
{
    public const string Applied = "Applied";
    public const string Restored = "Restored";
    public const string AlreadyRestored = "AlreadyRestored";
    public const string RestoreFailed = "RestoreFailed";
    public const string Dismissed = "Dismissed";
}
