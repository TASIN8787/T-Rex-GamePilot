using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Core.Profiles;

namespace TRex.GamePilot.Infrastructure.Profiles;

internal static partial class ProfileLog
{
    [LoggerMessage(EventId = 5001, Level = LogLevel.Information, Message = "Activated game profile '{ProfileName}' ({Trigger}) with {JournalCount} journaled action(s).")]
    public static partial void ProfileActivated(ILogger logger, string profileName, ProfileActivationTrigger trigger, int journalCount);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Information, Message = "Deactivated profile '{ProfileName}' ({Reason}): {Restored} restored, {Failed} failed.")]
    public static partial void ProfileDeactivated(ILogger logger, string profileName, string reason, int restored, int failed);

    [LoggerMessage(EventId = 5003, Level = LogLevel.Warning, Message = "Startup crash recovery detected {Count} unfinished profile journal entry(ies).")]
    public static partial void UnfinishedJournalDetected(ILogger logger, int count);

    [LoggerMessage(EventId = 5004, Level = LogLevel.Warning, Message = "Profile action '{ActionType}' on '{Target}' did not complete cleanly: {Reason}")]
    public static partial void ProfileActionNotice(ILogger logger, string actionType, string target, string reason);
}

/// <summary>
/// Declarative, capability-checked, reversible game profile engine with durable SQLite restoration journaling.
/// Serializes all activations/deactivations via a gate to prevent concurrent game-start races,
/// enforces ProtectedProcessDenylist on every rule, rolls back on mid-activation cancellation,
/// and inspects unfinished journal entries on startup without blindly clobbering user changes.
/// </summary>
public sealed class ProfileEngineService : IProfileEngineService
{
    public const string GlobalDefaultProfileId = "global-default";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly string[] DefaultTrackedMetrics = ["CPU", "GPU", "Memory", "Storage", "Temperatures"];

    private readonly IProfileRepository _profileRepository;
    private readonly IProfileActionJournalRepository _journalRepository;
    private readonly IGameRepository _gameRepository;
    private readonly IPowerPlanProvider _powerPlanProvider;
    private readonly IProfileProcessActionHandler _processHandler;
    private readonly ISensorPollingService? _pollingService;
    private readonly ISystemClock _clock;
    private readonly ILogger<ProfileEngineService> _logger;
    private readonly SemaphoreSlim _engineGate = new(1, 1);

    private ActiveProfileState? _activeProfile;
    private IReadOnlyList<UnfinishedJournalInspectionItem> _pendingStartupRecovery = [];
    private bool _disposed;

    public ProfileEngineService(
        IProfileRepository profileRepository,
        IProfileActionJournalRepository journalRepository,
        IGameRepository gameRepository,
        IPowerPlanProvider powerPlanProvider,
        IProfileProcessActionHandler processHandler,
        ISystemClock clock,
        ILogger<ProfileEngineService> logger,
        ISensorPollingService? pollingService = null)
    {
        _profileRepository = profileRepository ?? throw new ArgumentNullException(nameof(profileRepository));
        _journalRepository = journalRepository ?? throw new ArgumentNullException(nameof(journalRepository));
        _gameRepository = gameRepository ?? throw new ArgumentNullException(nameof(gameRepository));
        _powerPlanProvider = powerPlanProvider ?? throw new ArgumentNullException(nameof(powerPlanProvider));
        _processHandler = processHandler ?? throw new ArgumentNullException(nameof(processHandler));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _pollingService = pollingService;
    }

    public ActiveProfileState? ActiveProfile => Volatile.Read(ref _activeProfile);

    public IReadOnlyList<UnfinishedJournalInspectionItem> PendingStartupRecovery => Volatile.Read(ref _pendingStartupRecovery);

    public event EventHandler<ActiveProfileState?>? ActiveProfileChanged;

    public event EventHandler? ProfilesChanged;

    public Task<IReadOnlyList<PersistedProfileRecord>> GetAllProfilesAsync(CancellationToken cancellationToken = default) =>
        _profileRepository.GetAllAsync(cancellationToken);

    public async Task<OperationResult<PersistedProfileRecord>> SaveProfileAsync(
        PersistedProfileRecord profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            return OperationResult.Failure<PersistedProfileRecord>("PROFILE_NAME_REQUIRED", "Profile name is required.");
        }

        // Validate every companion app and background rule against the permanent safety denylist before persisting.
        foreach (var app in ParseCompanionApps(profile))
        {
            var check = ProtectedProcessDenylist.ValidateCompanionAppPath(app.ExecutablePath);
            if (check.IsFailure)
            {
                return OperationResult.Failure<PersistedProfileRecord>(check.Error!);
            }
        }

        foreach (var rule in ParseBackgroundRules(profile))
        {
            var check = ProtectedProcessDenylist.ValidateBackgroundRuleTarget(rule.ProcessName, rule.ExecutablePath);
            if (check.IsFailure)
            {
                return OperationResult.Failure<PersistedProfileRecord>(check.Error!);
            }
        }

        if (!string.IsNullOrWhiteSpace(profile.TargetPowerPlanGuid) &&
            !Guid.TryParse(profile.TargetPowerPlanGuid, out _))
        {
            return OperationResult.Failure<PersistedProfileRecord>("PROFILE_INVALID_POWER_PLAN", "Selected Windows power plan identifier is invalid.");
        }

        var now = _clock.UtcNow;
        var isGlobalDefault = string.Equals(profile.Id, GlobalDefaultProfileId, StringComparison.Ordinal);
        var normalized = profile with
        {
            Id = string.IsNullOrWhiteSpace(profile.Id) ? $"profile-{Guid.NewGuid():N}" : profile.Id.Trim(),
            Name = profile.Name.Trim(),
            Summary = string.IsNullOrWhiteSpace(profile.Summary)
                ? $"Custom profile ({profile.SamplingPreset} sampling)"
                : profile.Summary.Trim(),
            IsDefault = isGlobalDefault,
            CreatedUtc = profile.CreatedUtc == default ? now : profile.CreatedUtc,
            UpdatedUtc = now,
        };

        var saved = await _profileRepository.UpsertAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (saved.IsSuccess)
        {
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        return saved;
    }

    public async Task<OperationResult<PersistedProfileRecord>> DuplicateProfileAsync(
        string sourceProfileId,
        CancellationToken cancellationToken = default)
    {
        var source = await _profileRepository.GetByIdAsync(sourceProfileId, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return OperationResult.Failure<PersistedProfileRecord>("PROFILE_NOT_FOUND", "Source profile was not found.");
        }

        var now = _clock.UtcNow;
        // Duplicated profiles deliberately reset explicit system approvals so the user must review and approve power/app actions on the new profile.
        var copy = source with
        {
            Id = $"profile-{Guid.NewGuid():N}",
            Name = $"{source.Name} (Copy)",
            IsDefault = false,
            PowerPlanApproved = false,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

        var saved = await _profileRepository.UpsertAsync(copy, cancellationToken).ConfigureAwait(false);
        if (saved.IsSuccess)
        {
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        return saved;
    }

    public async Task<OperationResult<bool>> DeleteProfileAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(profileId, GlobalDefaultProfileId, StringComparison.Ordinal))
        {
            return OperationResult.Failure<bool>("PROFILE_PROTECTED", "The Global Default Profile cannot be deleted.");
        }

        if (string.Equals(ActiveProfile?.ProfileId, profileId, StringComparison.Ordinal))
        {
            await DeactivateActiveProfileAsync("ProfileDeleted", cancellationToken).ConfigureAwait(false);
        }

        var result = await _profileRepository.DeleteAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && result.Value)
        {
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<bool>> AssignProfileToGameAsync(
        string gameId,
        string? profileId,
        CancellationToken cancellationToken = default)
    {
        var game = await _gameRepository.GetByIdAsync(gameId, cancellationToken).ConfigureAwait(false);
        if (game is null)
        {
            return OperationResult.Failure<bool>("GAME_NOT_FOUND", "Target game was not found in the local library.");
        }

        string? resolvedProfileId = string.IsNullOrWhiteSpace(profileId) || string.Equals(profileId, GlobalDefaultProfileId, StringComparison.Ordinal)
            ? null
            : profileId;

        if (resolvedProfileId is not null)
        {
            var profile = await _profileRepository.GetByIdAsync(resolvedProfileId, cancellationToken).ConfigureAwait(false);
            if (profile is null)
            {
                return OperationResult.Failure<bool>("PROFILE_NOT_FOUND", "Selected profile does not exist.");
            }
        }

        var updated = game with
        {
            AssignedProfileId = resolvedProfileId,
            UpdatedUtc = _clock.UtcNow,
        };

        var saved = await _gameRepository.UpsertAsync(updated, cancellationToken).ConfigureAwait(false);
        if (saved.IsSuccess)
        {
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            return OperationResult.Success(true);
        }

        return OperationResult.Failure<bool>(saved.Error!);
    }

    public async Task<OperationResult<ProfileActivationPreview>> BuildActivationPreviewAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (profile is null)
        {
            return OperationResult.Failure<ProfileActivationPreview>("PROFILE_NOT_FOUND", "Profile was not found.");
        }

        var actions = new List<ProfileActionPreviewItem>();

        // 1. Monitoring Preset action
        var currentPreset = _pollingService?.ActivePreset ?? MonitoringPreset.LowResource;
        var presetWillChange = _pollingService is not null && currentPreset != profile.SamplingPreset;
        actions.Add(new ProfileActionPreviewItem(
            ProfileActionTypes.MonitoringPreset,
            "Hardware Telemetry Sampling",
            $"{currentPreset} ({AppOptions.GetRecommendedIntervalMs(currentPreset)} ms)",
            $"{profile.SamplingPreset} ({AppOptions.GetRecommendedIntervalMs(profile.SamplingPreset)} ms)",
            RequiresApproval: false,
            IsApproved: true,
            IsSupported: _pollingService is not null,
            WillExecute: presetWillChange,
            ReversibilityNote: "App-internal setting; original preset recorded in journal and restored on exit.",
            BlockReason: _pollingService is null ? "Hardware polling service unavailable." : presetWillChange ? null : "Already using this preset."));

        // 2. Windows Power Plan action (capability checked + explicit approval required)
        if (!string.IsNullOrWhiteSpace(profile.TargetPowerPlanGuid) &&
            Guid.TryParse(profile.TargetPowerPlanGuid, out var targetGuid))
        {
            var cap = _powerPlanProvider.InspectCapability();
            var targetPlan = cap.AvailablePlans.FirstOrDefault(p => p.SchemeGuid == targetGuid);
            var currentPlanName = cap.ActivePlan?.FriendlyName ?? "Unknown";
            var isSupported = cap.IsSupported && cap.CanSwitchPlans && targetPlan is not null;
            var alreadyActive = cap.ActivePlan?.SchemeGuid == targetGuid;
            string? blockReason = null;

            if (!cap.IsSupported || !cap.CanSwitchPlans)
            {
                blockReason = cap.StatusMessage;
            }
            else if (targetPlan is null)
            {
                blockReason = "Selected Windows power plan no longer exists on this PC.";
            }
            else if (!profile.PowerPlanApproved)
            {
                blockReason = "Explicit user approval required before switching Windows power plan.";
            }
            else if (alreadyActive)
            {
                blockReason = "Target power plan is already active.";
            }

            actions.Add(new ProfileActionPreviewItem(
                ProfileActionTypes.WindowsPowerPlan,
                "Windows Power Plan",
                currentPlanName,
                targetPlan?.FriendlyName ?? targetGuid.ToString("D"),
                RequiresApproval: true,
                IsApproved: profile.PowerPlanApproved,
                IsSupported: isSupported,
                WillExecute: isSupported && profile.PowerPlanApproved && !alreadyActive,
                ReversibilityNote: "Captures original power scheme GUID in SQLite journal before switching; restores on deactivation or startup recovery.",
                BlockReason: blockReason));
        }

        // 3. Companion App Launch actions
        foreach (var app in ParseCompanionApps(profile))
        {
            var pathCheck = ProtectedProcessDenylist.ValidateCompanionAppPath(app.ExecutablePath);
            var blockReason = pathCheck.IsFailure
                ? pathCheck.Error!.Message
                : !app.IsApproved
                    ? "Explicit user approval required before launching companion app."
                    : null;

            actions.Add(new ProfileActionPreviewItem(
                ProfileActionTypes.CompanionAppLaunch,
                $"Companion: {app.DisplayName}",
                "Not launched by GamePilot",
                $"Start {Path.GetFileName(app.ExecutablePath)}",
                RequiresApproval: true,
                IsApproved: app.IsApproved,
                IsSupported: pathCheck.IsSuccess,
                WillExecute: pathCheck.IsSuccess && app.IsApproved,
                ReversibilityNote: app.CloseGracefullyOnExit
                    ? "Tracks launched PID; sends polite CloseMainWindow (never forced Kill) on exit."
                    : "Launches user-selected executable; stays open on exit.",
                BlockReason: blockReason));
        }

        // 4. Background App Allowlist Rules
        foreach (var rule in ParseBackgroundRules(profile))
        {
            var safety = ProtectedProcessDenylist.ValidateBackgroundRuleTarget(rule.ProcessName, rule.ExecutablePath);
            var running = safety.IsSuccess ? _processHandler.FindRunningByProcessName(rule.ProcessName) : [];
            var hasVerifiedRelaunchPath = !string.IsNullOrWhiteSpace(rule.ExecutablePath) && File.Exists(rule.ExecutablePath);

            string? blockReason = null;
            if (safety.IsFailure)
            {
                blockReason = safety.Error!.Message;
            }
            else if (rule.Mode == BackgroundRuleMode.GracefulCloseAndRelaunch && !rule.IsApproved)
            {
                blockReason = "Explicit user approval required for graceful close + relaunch.";
            }
            else if (rule.Mode == BackgroundRuleMode.GracefulCloseAndRelaunch && !hasVerifiedRelaunchPath)
            {
                blockReason = "Restoration cannot be guaranteed without a verified local .exe path; automated close skipped.";
            }

            var proposed = rule.Mode == BackgroundRuleMode.NotifyOnly
                ? "Notify if running (zero process mutation)"
                : "Request polite CloseMainWindow & relaunch on exit (never Kill)";

            actions.Add(new ProfileActionPreviewItem(
                ProfileActionTypes.BackgroundAppAllowlist,
                $"Allowlist: {rule.ProcessName}",
                running.Count > 0 ? $"Running ({running.Count} instance(s))" : "Not running",
                proposed,
                RequiresApproval: rule.Mode == BackgroundRuleMode.GracefulCloseAndRelaunch,
                IsApproved: rule.Mode == BackgroundRuleMode.NotifyOnly || rule.IsApproved,
                IsSupported: safety.IsSuccess && (rule.Mode == BackgroundRuleMode.NotifyOnly || hasVerifiedRelaunchPath),
                WillExecute: blockReason is null,
                ReversibilityNote: rule.Mode == BackgroundRuleMode.NotifyOnly
                    ? "Advisory only; no system state changed."
                    : "Records verified executable path in journal and relaunches on deactivation.",
                BlockReason: blockReason));
        }

        const string crashNotice = "Original system values are recorded in SQLite WAL before applying changes and restored on clean exit or startup recovery. Automatic rollback cannot be guaranteed after sudden power loss until the next app launch.";

        return OperationResult.Success(new ProfileActivationPreview(profile.Id, profile.Name, actions, crashNotice));
    }

    public async Task<OperationResult<ActiveProfileState>> ActivateProfileAsync(
        string profileId,
        ProfileActivationTrigger trigger = ProfileActivationTrigger.Manual,
        string? gameId = null,
        string? gameTitle = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _engineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
            if (profile is null)
            {
                return OperationResult.Failure<ActiveProfileState>("PROFILE_NOT_FOUND", $"Profile '{profileId}' was not found.");
            }

            if (!profile.IsEnabled)
            {
                return OperationResult.Failure<ActiveProfileState>("PROFILE_DISABLED", $"Profile '{profile.Name}' is disabled.");
            }

            // Deduplicate duplicate process events for the exact same active profile + game.
            var existing = ActiveProfile;
            if (existing is not null &&
                string.Equals(existing.ProfileId, profile.Id, StringComparison.Ordinal) &&
                string.Equals(existing.TriggerGameId, gameId, StringComparison.Ordinal))
            {
                return OperationResult.Success(existing);
            }

            // Concurrent game switch or manual override: deterministically restore prior profile FIRST!
            if (existing is not null)
            {
                await DeactivateActiveProfileCoreAsync("ReplacedByNextProfile", CancellationToken.None).ConfigureAwait(false);
            }

            var appliedEntries = new List<PersistedProfileActionJournalRecord>();
            var notices = new List<string>();
            var now = _clock.UtcNow;

            try
            {
                // Action 1: Monitoring Preset (reversible app setting)
                cancellationToken.ThrowIfCancellationRequested();
                if (_pollingService is not null && _pollingService.ActivePreset != profile.SamplingPreset)
                {
                    var originalPreset = _pollingService.ActivePreset;
                    var entry = new PersistedProfileActionJournalRecord(
                        Id: $"jrn-{Guid.NewGuid():N}",
                        ProfileId: profile.Id,
                        ActionType: ProfileActionTypes.MonitoringPreset,
                        TargetKey: "HardwarePollingPreset",
                        OriginalValue: originalPreset.ToString(),
                        AppliedValue: profile.SamplingPreset.ToString(),
                        RecoveryMethod: "SensorPollingService.SetPreset",
                        State: ProfileJournalStates.Applied,
                        AppliedUtc: now,
                        RestoredUtc: null,
                        ErrorMessage: null);

                    var rec = await _journalRepository.RecordAsync(entry, cancellationToken).ConfigureAwait(false);
                    if (rec.IsSuccess)
                    {
                        _pollingService.SetPreset(profile.SamplingPreset);
                        appliedEntries.Add(entry);
                    }
                }

                // Action 2: Windows Power Plan (capability check + explicit approval + journal BEFORE mutate!)
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(profile.TargetPowerPlanGuid) &&
                    Guid.TryParse(profile.TargetPowerPlanGuid, out var targetPlanGuid))
                {
                    if (!profile.PowerPlanApproved)
                    {
                        notices.Add("Skipped Windows Power Plan switch: explicit user approval not granted.");
                    }
                    else
                    {
                        var cap = _powerPlanProvider.InspectCapability();
                        var targetPlan = cap.AvailablePlans.FirstOrDefault(p => p.SchemeGuid == targetPlanGuid);
                        if (!cap.IsSupported || !cap.CanSwitchPlans || targetPlan is null)
                        {
                            notices.Add($"Skipped Windows Power Plan switch: {cap.StatusMessage}");
                        }
                        else if (cap.ActivePlan is not null && cap.ActivePlan.SchemeGuid != targetPlanGuid)
                        {
                            var originalGuidStr = cap.ActivePlan.SchemeGuid.ToString("D");
                            var targetGuidStr = targetPlanGuid.ToString("D");

                            var entry = new PersistedProfileActionJournalRecord(
                                Id: $"jrn-{Guid.NewGuid():N}",
                                ProfileId: profile.Id,
                                ActionType: ProfileActionTypes.WindowsPowerPlan,
                                TargetKey: "ActivePowerSchemeGuid",
                                OriginalValue: originalGuidStr,
                                AppliedValue: targetGuidStr,
                                RecoveryMethod: "PowerSetActiveScheme",
                                State: ProfileJournalStates.Applied,
                                AppliedUtc: _clock.UtcNow,
                                RestoredUtc: null,
                                ErrorMessage: null);

                            // Write durable journal entry BEFORE modifying Windows state!
                            var rec = await _journalRepository.RecordAsync(entry, cancellationToken).ConfigureAwait(false);
                            if (rec.IsFailure)
                            {
                                notices.Add($"Skipped Windows Power Plan switch: journal write failed ({rec.Error?.Message}).");
                            }
                            else
                            {
                                var switchResult = _powerPlanProvider.SetActivePlan(targetPlanGuid);
                                if (switchResult.IsSuccess)
                                {
                                    appliedEntries.Add(entry);
                                }
                                else
                                {
                                    // Mark journal entry cleanly because system mutation failed.
                                    await _journalRepository.MarkRestoredAsync(
                                        entry.Id,
                                        _clock.UtcNow,
                                        ProfileJournalStates.Dismissed,
                                        switchResult.Error?.Message,
                                        CancellationToken.None).ConfigureAwait(false);
                                    ProfileLog.ProfileActionNotice(_logger, ProfileActionTypes.WindowsPowerPlan, targetGuidStr, switchResult.Error?.Message ?? "Failed");
                                    notices.Add($"Power Plan switch failed safely: {switchResult.Error?.Message}");
                                }
                            }
                        }
                    }
                }

                // Action 3: Companion Applications (explicit approval + validated .exe path)
                foreach (var app in ParseCompanionApps(profile))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!app.IsApproved)
                    {
                        notices.Add($"Skipped companion app '{app.DisplayName}': approval required.");
                        continue;
                    }

                    var pathCheck = ProtectedProcessDenylist.ValidateCompanionAppPath(app.ExecutablePath);
                    if (pathCheck.IsFailure)
                    {
                        notices.Add($"Blocked companion app '{app.DisplayName}': {pathCheck.Error!.Message}");
                        continue;
                    }

                    var exeFileName = Path.GetFileName(app.ExecutablePath);
                    if (_processHandler.FindRunningByProcessName(exeFileName).Count > 0)
                    {
                        notices.Add($"Companion app '{app.DisplayName}' is already running.");
                        continue;
                    }

                    var launched = _processHandler.LaunchExecutable(app.ExecutablePath, app.Arguments);
                    if (launched.IsSuccess)
                    {
                        var entry = new PersistedProfileActionJournalRecord(
                            Id: $"jrn-{Guid.NewGuid():N}",
                            ProfileId: profile.Id,
                            ActionType: ProfileActionTypes.CompanionAppLaunch,
                            TargetKey: app.ExecutablePath,
                            OriginalValue: "NotRunning",
                            AppliedValue: $"{launched.Value.ToString(CultureInfo.InvariantCulture)}|{exeFileName}|{(app.CloseGracefullyOnExit ? "CloseOnExit" : "KeepOpen")}",
                            RecoveryMethod: app.CloseGracefullyOnExit ? "GracefulCloseMainWindow" : "LeaveOpen",
                            State: app.CloseGracefullyOnExit ? ProfileJournalStates.Applied : ProfileJournalStates.Restored,
                            AppliedUtc: _clock.UtcNow,
                            RestoredUtc: app.CloseGracefullyOnExit ? null : _clock.UtcNow,
                            ErrorMessage: null);

                        await _journalRepository.RecordAsync(entry, CancellationToken.None).ConfigureAwait(false);
                        if (app.CloseGracefullyOnExit)
                        {
                            appliedEntries.Add(entry);
                        }
                    }
                    else
                    {
                        notices.Add($"Companion app '{app.DisplayName}' did not start: {launched.Error?.Message}");
                    }
                }

                // Action 4: Background App Allowlist Rules (Denylist re-enforced; NotifyOnly or Verified GracefulCloseAndRelaunch)
                foreach (var rule in ParseBackgroundRules(profile))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var safety = ProtectedProcessDenylist.ValidateBackgroundRuleTarget(rule.ProcessName, rule.ExecutablePath);
                    if (safety.IsFailure)
                    {
                        notices.Add($"Blocked rule '{rule.ProcessName}': {safety.Error!.Message}");
                        continue;
                    }

                    var runningInstances = _processHandler.FindRunningByProcessName(rule.ProcessName);
                    if (runningInstances.Count == 0)
                    {
                        continue;
                    }

                    if (rule.Mode == BackgroundRuleMode.NotifyOnly)
                    {
                        notices.Add($"Allowlisted background app '{rule.ProcessName}' is running ({runningInstances.Count} instance(s)) — advisory only.");
                        continue;
                    }

                    if (!rule.IsApproved || string.IsNullOrWhiteSpace(rule.ExecutablePath) || !File.Exists(rule.ExecutablePath))
                    {
                        notices.Add($"Skipped background rule '{rule.ProcessName}': explicit approval and verified .exe restoration path required.");
                        continue;
                    }

                    var entry = new PersistedProfileActionJournalRecord(
                        Id: $"jrn-{Guid.NewGuid():N}",
                        ProfileId: profile.Id,
                        ActionType: ProfileActionTypes.BackgroundAppAllowlist,
                        TargetKey: rule.ProcessName,
                        OriginalValue: rule.ExecutablePath,
                        AppliedValue: "GracefulCloseRequested",
                        RecoveryMethod: "RelaunchVerifiedExecutable",
                        State: ProfileJournalStates.Applied,
                        AppliedUtc: _clock.UtcNow,
                        RestoredUtc: null,
                        ErrorMessage: null);

                    await _journalRepository.RecordAsync(entry, cancellationToken).ConfigureAwait(false);

                    var anyClosed = false;
                    foreach (var inst in runningInstances)
                    {
                        var closeRes = _processHandler.RequestGracefulClose(inst.ProcessId, inst.ProcessName);
                        if (closeRes.IsSuccess)
                        {
                            anyClosed = true;
                        }
                    }

                    if (anyClosed)
                    {
                        appliedEntries.Add(entry);
                    }
                    else
                    {
                        await _journalRepository.MarkRestoredAsync(
                            entry.Id,
                            _clock.UtcNow,
                            ProfileJournalStates.Dismissed,
                            "Graceful close not accepted; application left running safely.",
                            CancellationToken.None).ConfigureAwait(false);
                        notices.Add($"Left '{rule.ProcessName}' running safely (no graceful close window).");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled launch mid-activation: roll back every action already applied atomically!
                await RollbackJournalEntriesCoreAsync(appliedEntries, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            var activeState = new ActiveProfileState(
                ProfileId: profile.Id,
                ProfileName: profile.Name,
                Trigger: trigger,
                TriggerGameId: gameId,
                TriggerGameTitle: gameTitle,
                ActivatedUtc: now,
                ActiveJournalEntryIds: appliedEntries.Select(e => e.Id).ToList(),
                ExecutionNotices: notices);

            SetActiveProfile(activeState);
            ProfileLog.ProfileActivated(_logger, profile.Name, trigger, appliedEntries.Count);
            return OperationResult.Success(activeState);
        }
        finally
        {
            _engineGate.Release();
        }
    }

    public async Task<OperationResult<JournalRecoveryReport>> DeactivateActiveProfileAsync(
        string reason = "ManualDeactivation",
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _engineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var report = await DeactivateActiveProfileCoreAsync(reason, cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(report);
        }
        finally
        {
            _engineGate.Release();
        }
    }

    public async Task HandleActiveGameChangedAsync(
        ActiveGameSessionState? session,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        if (session is null)
        {
            // Game exited or crashed — automatically restore if active profile was triggered by a game session.
            if (ActiveProfile is { Trigger: ProfileActivationTrigger.GameProcessDetected })
            {
                await DeactivateActiveProfileAsync("GameProcessExited", cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        // Never auto-activate system actions for an ambiguous running process.
        if (session.IsAmbiguous || string.IsNullOrWhiteSpace(session.GameId))
        {
            return;
        }

        var game = await _gameRepository.GetByIdAsync(session.GameId, cancellationToken).ConfigureAwait(false);
        if (game is null || game.IsIgnored)
        {
            return;
        }

        var targetProfileId = string.IsNullOrWhiteSpace(game.AssignedProfileId)
            ? GlobalDefaultProfileId
            : game.AssignedProfileId;

        await ActivateProfileAsync(
            targetProfileId,
            ProfileActivationTrigger.GameProcessDetected,
            game.Id,
            game.Title,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UnfinishedJournalInspectionItem>> InspectUnfinishedJournalAsync(
        CancellationToken cancellationToken = default)
    {
        var unfinished = await _journalRepository.GetUnfinishedAsync(cancellationToken).ConfigureAwait(false);
        var activeIds = ActiveProfile?.ActiveJournalEntryIds.ToHashSet(StringComparer.Ordinal) ?? [];
        var items = new List<UnfinishedJournalInspectionItem>();

        foreach (var entry in unfinished)
        {
            // Skip entries currently owned by this running session's active profile.
            if (activeIds.Contains(entry.Id))
            {
                continue;
            }

            items.Add(InspectSingleEntry(entry));
        }

        Volatile.Write(ref _pendingStartupRecovery, items);
        if (items.Count > 0)
        {
            ProfileLog.UnfinishedJournalDetected(_logger, items.Count);
        }

        return items;
    }

    public async Task<OperationResult<JournalRecoveryReport>> RecoverUnfinishedJournalAsync(
        bool includeConflictingEntries = false,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _engineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var unfinished = await _journalRepository.GetUnfinishedAsync(cancellationToken).ConfigureAwait(false);
            var activeIds = ActiveProfile?.ActiveJournalEntryIds.ToHashSet(StringComparer.Ordinal) ?? [];
            var orphaned = unfinished.Where(e => !activeIds.Contains(e.Id)).ToList();

            var restored = 0;
            var alreadyRestored = 0;
            var skippedConflicts = 0;
            var failed = 0;
            var messages = new List<string>();

            foreach (var entry in orphaned)
            {
                var inspection = InspectSingleEntry(entry);
                if (inspection.AlreadyMatchesOriginal)
                {
                    await _journalRepository.MarkRestoredAsync(entry.Id, _clock.UtcNow, ProfileJournalStates.AlreadyRestored, null, cancellationToken).ConfigureAwait(false);
                    alreadyRestored++;
                    messages.Add($"{entry.ActionType}: already at original value ({entry.OriginalValue}).");
                    continue;
                }

                if (inspection.UserModifiedConflict && !includeConflictingEntries)
                {
                    skippedConflicts++;
                    messages.Add($"{entry.ActionType}: skipped conflict — {inspection.Explanation}");
                    continue;
                }

                var restoreResult = RestoreSingleEntry(entry);
                if (restoreResult.IsSuccess)
                {
                    await _journalRepository.MarkRestoredAsync(entry.Id, _clock.UtcNow, ProfileJournalStates.Restored, null, cancellationToken).ConfigureAwait(false);
                    restored++;
                    messages.Add($"{entry.ActionType}: restored '{entry.OriginalValue}'.");
                }
                else
                {
                    await _journalRepository.MarkRestoredAsync(entry.Id, _clock.UtcNow, ProfileJournalStates.RestoreFailed, restoreResult.Error?.Message, cancellationToken).ConfigureAwait(false);
                    failed++;
                    messages.Add($"{entry.ActionType}: restore failed ({restoreResult.Error?.Message}).");
                }
            }

            await InspectUnfinishedJournalAsync(cancellationToken).ConfigureAwait(false);
            ProfilesChanged?.Invoke(this, EventArgs.Empty);

            return OperationResult.Success(new JournalRecoveryReport(restored, alreadyRestored, skippedConflicts, failed, messages));
        }
        finally
        {
            _engineGate.Release();
        }
    }

    public async Task<OperationResult<int>> DismissUnfinishedJournalAsync(CancellationToken cancellationToken = default)
    {
        var unfinished = await _journalRepository.GetUnfinishedAsync(cancellationToken).ConfigureAwait(false);
        var activeIds = ActiveProfile?.ActiveJournalEntryIds.ToHashSet(StringComparer.Ordinal) ?? [];
        var count = 0;

        foreach (var entry in unfinished)
        {
            if (activeIds.Contains(entry.Id))
            {
                continue;
            }

            await _journalRepository.MarkRestoredAsync(
                entry.Id,
                _clock.UtcNow,
                ProfileJournalStates.Dismissed,
                "Dismissed by user during startup recovery (kept current system settings).",
                cancellationToken).ConfigureAwait(false);
            count++;
        }

        Volatile.Write(ref _pendingStartupRecovery, []);
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
        return OperationResult.Success(count);
    }

    public Task<IReadOnlyList<PersistedProfileActionJournalRecord>> GetRestorationHistoryAsync(
        int limit = 100,
        CancellationToken cancellationToken = default) =>
        _journalRepository.GetRecentAsync(limit, cancellationToken);

    public PowerPlanCapabilityStatus GetPowerPlanCapability() => _powerPlanProvider.InspectCapability();

    public OperationResult<bool> ValidateBackgroundRuleTarget(string processName, string? executablePath = null) =>
        ProtectedProcessDenylist.ValidateBackgroundRuleTarget(processName, executablePath);

    public OperationResult<bool> ValidateCompanionAppPath(string executablePath) =>
        ProtectedProcessDenylist.ValidateCompanionAppPath(executablePath);

    public IReadOnlyList<string> ParseTrackedMetrics(PersistedProfileRecord profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            var parsed = JsonSerializer.Deserialize<List<string>>(profile.TrackedMetricsJson, JsonOptions);
            return parsed is { Count: > 0 } ? parsed : DefaultTrackedMetrics;
        }
        catch (JsonException)
        {
            return DefaultTrackedMetrics;
        }
    }

    public ProfileNotificationPreferences ParseNotifications(PersistedProfileRecord profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            return JsonSerializer.Deserialize<ProfileNotificationPreferences>(profile.NotificationsJson, JsonOptions)
                ?? new ProfileNotificationPreferences();
        }
        catch (JsonException)
        {
            return new ProfileNotificationPreferences();
        }
    }

    public IReadOnlyList<CompanionAppRule> ParseCompanionApps(PersistedProfileRecord profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            return JsonSerializer.Deserialize<List<CompanionAppRule>>(profile.CompanionAppsJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public IReadOnlyList<BackgroundAppRule> ParseBackgroundRules(PersistedProfileRecord profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            return JsonSerializer.Deserialize<List<BackgroundAppRule>>(profile.BackgroundRulesJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public string SerializeTrackedMetrics(IReadOnlyList<string> metrics) =>
        JsonSerializer.Serialize(metrics, JsonOptions);

    public string SerializeNotifications(ProfileNotificationPreferences prefs) =>
        JsonSerializer.Serialize(prefs, JsonOptions);

    public string SerializeCompanionApps(IReadOnlyList<CompanionAppRule> apps) =>
        JsonSerializer.Serialize(apps, JsonOptions);

    public string SerializeBackgroundRules(IReadOnlyList<BackgroundAppRule> rules) =>
        JsonSerializer.Serialize(rules, JsonOptions);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engineGate.Dispose();
    }

    private async Task<JournalRecoveryReport> DeactivateActiveProfileCoreAsync(string reason, CancellationToken cancellationToken)
    {
        var active = ActiveProfile;
        if (active is null)
        {
            return new JournalRecoveryReport(0, 0, 0, 0, []);
        }

        var unfinished = await _journalRepository.GetUnfinishedAsync(cancellationToken).ConfigureAwait(false);
        var activeIdSet = active.ActiveJournalEntryIds.ToHashSet(StringComparer.Ordinal);
        var entriesToRestore = unfinished
            .Where(e => activeIdSet.Contains(e.Id))
            .OrderByDescending(e => e.AppliedUtc)
            .ToList();

        var report = await RollbackJournalEntriesCoreAsync(entriesToRestore, cancellationToken).ConfigureAwait(false);
        SetActiveProfile(null);
        ProfileLog.ProfileDeactivated(_logger, active.ProfileName, reason, report.RestoredCount, report.FailedCount);
        return report;
    }

    private async Task<JournalRecoveryReport> RollbackJournalEntriesCoreAsync(
        List<PersistedProfileActionJournalRecord> entries,
        CancellationToken cancellationToken)
    {
        var restored = 0;
        var alreadyRestored = 0;
        var failed = 0;
        var messages = new List<string>();

        // Restore in reverse LIFO order.
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            var inspection = InspectSingleEntry(entry);
            if (inspection.AlreadyMatchesOriginal)
            {
                await _journalRepository.MarkRestoredAsync(entry.Id, _clock.UtcNow, ProfileJournalStates.AlreadyRestored, null, cancellationToken).ConfigureAwait(false);
                alreadyRestored++;
                continue;
            }

            var res = RestoreSingleEntry(entry);
            if (res.IsSuccess)
            {
                await _journalRepository.MarkRestoredAsync(entry.Id, _clock.UtcNow, ProfileJournalStates.Restored, null, cancellationToken).ConfigureAwait(false);
                restored++;
                messages.Add($"Restored {entry.ActionType} -> {entry.OriginalValue}.");
            }
            else
            {
                await _journalRepository.MarkRestoredAsync(entry.Id, _clock.UtcNow, ProfileJournalStates.RestoreFailed, res.Error?.Message, cancellationToken).ConfigureAwait(false);
                failed++;
                messages.Add($"Failed to restore {entry.ActionType}: {res.Error?.Message}");
                ProfileLog.ProfileActionNotice(_logger, entry.ActionType, entry.TargetKey, res.Error?.Message ?? "Restore failed");
            }
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
        return new JournalRecoveryReport(restored, alreadyRestored, 0, failed, messages);
    }

    private UnfinishedJournalInspectionItem InspectSingleEntry(PersistedProfileActionJournalRecord entry)
    {
        switch (entry.ActionType)
        {
            case ProfileActionTypes.WindowsPowerPlan:
                {
                    var currentRes = _powerPlanProvider.GetActivePlanGuid();
                    var currentStr = currentRes.IsSuccess ? currentRes.Value.ToString("D") : "Unknown";
                    var alreadyOrig = currentRes.IsSuccess && string.Equals(currentStr, entry.OriginalValue, StringComparison.OrdinalIgnoreCase);
                    var matchesApplied = currentRes.IsSuccess && string.Equals(currentStr, entry.AppliedValue, StringComparison.OrdinalIgnoreCase);
                    var conflict = currentRes.IsSuccess && !alreadyOrig && !matchesApplied;

                    var explanation = alreadyOrig
                        ? "Windows power plan is already back on its original scheme."
                        : matchesApplied
                            ? "Windows power plan is still on the profile scheme and safe to restore."
                            : conflict
                                ? $"Current Windows power plan ({currentStr}) differs from both original ({entry.OriginalValue}) and applied ({entry.AppliedValue}); you may have changed it manually."
                                : "Unable to query current active Windows power plan.";

                    return new UnfinishedJournalInspectionItem(
                        entry.Id, entry.ProfileId, entry.ActionType, entry.TargetKey,
                        entry.OriginalValue, entry.AppliedValue, currentStr,
                        SafeToAutoRestore: matchesApplied,
                        AlreadyMatchesOriginal: alreadyOrig,
                        UserModifiedConflict: conflict,
                        Explanation: explanation);
                }

            case ProfileActionTypes.MonitoringPreset:
                {
                    var current = (_pollingService?.ActivePreset ?? MonitoringPreset.LowResource).ToString();
                    var alreadyOrig = string.Equals(current, entry.OriginalValue, StringComparison.OrdinalIgnoreCase);
                    return new UnfinishedJournalInspectionItem(
                        entry.Id, entry.ProfileId, entry.ActionType, entry.TargetKey,
                        entry.OriginalValue, entry.AppliedValue, current,
                        SafeToAutoRestore: !alreadyOrig,
                        AlreadyMatchesOriginal: alreadyOrig,
                        UserModifiedConflict: false,
                        Explanation: alreadyOrig ? "Monitoring preset is already at original cadence." : "Safe to restore original monitoring preset.");
                }

            case ProfileActionTypes.CompanionAppLaunch:
                {
                    var parts = entry.AppliedValue.Split('|');
                    var pid = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPid) ? parsedPid : 0;
                    var procName = parts.Length > 1 ? parts[1] : Path.GetFileName(entry.TargetKey);
                    var running = pid > 0 && _processHandler.IsProcessRunning(pid, procName);
                    return new UnfinishedJournalInspectionItem(
                        entry.Id, entry.ProfileId, entry.ActionType, entry.TargetKey,
                        entry.OriginalValue, entry.AppliedValue, running ? $"Running (PID {pid})" : "NotRunning",
                        SafeToAutoRestore: running,
                        AlreadyMatchesOriginal: !running,
                        UserModifiedConflict: false,
                        Explanation: running ? "Companion app launched by GamePilot is still running; polite CloseMainWindow available." : "Companion app has already exited.");
                }

            case ProfileActionTypes.BackgroundAppAllowlist:
                {
                    var running = _processHandler.FindRunningByProcessName(entry.TargetKey).Count > 0;
                    return new UnfinishedJournalInspectionItem(
                        entry.Id, entry.ProfileId, entry.ActionType, entry.TargetKey,
                        entry.OriginalValue, entry.AppliedValue, running ? "Running" : "NotRunning",
                        SafeToAutoRestore: !running && File.Exists(entry.OriginalValue),
                        AlreadyMatchesOriginal: running,
                        UserModifiedConflict: false,
                        Explanation: running ? "Background application is already running." : "Can relaunch verified user application.");
                }

            default:
                return new UnfinishedJournalInspectionItem(
                    entry.Id, entry.ProfileId, entry.ActionType, entry.TargetKey,
                    entry.OriginalValue, entry.AppliedValue, "Unknown",
                    SafeToAutoRestore: false,
                    AlreadyMatchesOriginal: false,
                    UserModifiedConflict: true,
                    Explanation: "Unrecognized action type; manual review recommended.");
        }
    }

    private OperationResult<bool> RestoreSingleEntry(PersistedProfileActionJournalRecord entry)
    {
        switch (entry.ActionType)
        {
            case ProfileActionTypes.MonitoringPreset:
                if (_pollingService is not null && Enum.TryParse<MonitoringPreset>(entry.OriginalValue, ignoreCase: true, out var preset))
                {
                    _pollingService.SetPreset(preset);
                }

                return OperationResult.Success(true);

            case ProfileActionTypes.WindowsPowerPlan:
                if (!Guid.TryParse(entry.OriginalValue, out var origGuid))
                {
                    return OperationResult.Failure<bool>("JOURNAL_INVALID_GUID", "Recorded original power plan GUID is invalid.");
                }

                return _powerPlanProvider.SetActivePlan(origGuid);

            case ProfileActionTypes.CompanionAppLaunch:
                var parts = entry.AppliedValue.Split('|');
                var pid = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPid) ? parsedPid : 0;
                var procName = parts.Length > 1 ? parts[1] : Path.GetFileName(entry.TargetKey);
                var closeOnExit = parts.Length > 2 && string.Equals(parts[2], "CloseOnExit", StringComparison.OrdinalIgnoreCase);

                if (!closeOnExit || pid <= 0 || !_processHandler.IsProcessRunning(pid, procName))
                {
                    return OperationResult.Success(true);
                }

                return _processHandler.RequestGracefulClose(pid, procName);

            case ProfileActionTypes.BackgroundAppAllowlist:
                if (string.IsNullOrWhiteSpace(entry.OriginalValue) || !File.Exists(entry.OriginalValue))
                {
                    return OperationResult.Failure<bool>("RESTORE_EXE_MISSING", $"Cannot relaunch '{entry.TargetKey}': executable not found at '{entry.OriginalValue}'.");
                }

                var launch = _processHandler.LaunchExecutable(entry.OriginalValue);
                return launch.IsSuccess
                    ? OperationResult.Success(true)
                    : OperationResult.Failure<bool>(launch.Error!);

            default:
                return OperationResult.Failure<bool>("UNSUPPORTED_RESTORE_ACTION", $"Unsupported restoration action type '{entry.ActionType}'.");
        }
    }

    private void SetActiveProfile(ActiveProfileState? next)
    {
        Volatile.Write(ref _activeProfile, next);
        ActiveProfileChanged?.Invoke(this, next);
    }
}
