using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Profiles;

/// <summary>
/// Provider-neutral abstraction over Windows power schemes (powrprof.dll).
/// Never modifies or creates power plans; enumerates and switches existing schemes only.
/// </summary>
public interface IPowerPlanProvider
{
    PowerPlanCapabilityStatus InspectCapability();

    OperationResult<Guid> GetActivePlanGuid();

    OperationResult<bool> SetActivePlan(Guid schemeGuid);
}

/// <summary>
/// Safe abstraction for launching user-approved companion apps and requesting graceful window close
/// (never forcible Process.Kill / TerminateProcess).
/// </summary>
public interface IProfileProcessActionHandler
{
    OperationResult<int> LaunchExecutable(string executablePath, string? arguments = null);

    bool IsProcessRunning(int processId, string expectedProcessName);

    IReadOnlyList<(int ProcessId, string ProcessName, string? ImagePath)> FindRunningByProcessName(string processName);

    OperationResult<bool> RequestGracefulClose(int processId, string expectedProcessName);
}

/// <summary>
/// Manages profile CRUD, game-to-profile linking, capability-checked reversible action execution,
/// durable restoration journaling, and startup crash recovery.
/// </summary>
public interface IProfileEngineService : IDisposable
{
    ActiveProfileState? ActiveProfile { get; }

    IReadOnlyList<UnfinishedJournalInspectionItem> PendingStartupRecovery { get; }

    event EventHandler<ActiveProfileState?>? ActiveProfileChanged;

    event EventHandler? ProfilesChanged;

    Task<IReadOnlyList<PersistedProfileRecord>> GetAllProfilesAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedProfileRecord>> SaveProfileAsync(
        PersistedProfileRecord profile,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedProfileRecord>> DuplicateProfileAsync(
        string sourceProfileId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteProfileAsync(
        string profileId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> AssignProfileToGameAsync(
        string gameId,
        string? profileId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<ProfileActivationPreview>> BuildActivationPreviewAsync(
        string profileId,
        CancellationToken cancellationToken = default);

    Task<OperationResult<ActiveProfileState>> ActivateProfileAsync(
        string profileId,
        ProfileActivationTrigger trigger = ProfileActivationTrigger.Manual,
        string? gameId = null,
        string? gameTitle = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<JournalRecoveryReport>> DeactivateActiveProfileAsync(
        string reason = "ManualDeactivation",
        CancellationToken cancellationToken = default);

    Task HandleActiveGameChangedAsync(
        Games.ActiveGameSessionState? session,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UnfinishedJournalInspectionItem>> InspectUnfinishedJournalAsync(
        CancellationToken cancellationToken = default);

    Task<OperationResult<JournalRecoveryReport>> RecoverUnfinishedJournalAsync(
        bool includeConflictingEntries = false,
        CancellationToken cancellationToken = default);

    Task<OperationResult<int>> DismissUnfinishedJournalAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedProfileActionJournalRecord>> GetRestorationHistoryAsync(
        int limit = 100,
        CancellationToken cancellationToken = default);

    PowerPlanCapabilityStatus GetPowerPlanCapability();

    OperationResult<bool> ValidateBackgroundRuleTarget(string processName, string? executablePath = null);

    OperationResult<bool> ValidateCompanionAppPath(string executablePath);

    IReadOnlyList<string> ParseTrackedMetrics(PersistedProfileRecord profile);

    ProfileNotificationPreferences ParseNotifications(PersistedProfileRecord profile);

    IReadOnlyList<CompanionAppRule> ParseCompanionApps(PersistedProfileRecord profile);

    IReadOnlyList<BackgroundAppRule> ParseBackgroundRules(PersistedProfileRecord profile);

    string SerializeTrackedMetrics(IReadOnlyList<string> metrics);

    string SerializeNotifications(ProfileNotificationPreferences prefs);

    string SerializeCompanionApps(IReadOnlyList<CompanionAppRule> apps);

    string SerializeBackgroundRules(IReadOnlyList<BackgroundAppRule> rules);
}
