using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Core.Profiles;
using TRex.GamePilot.Hardware;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Profiles;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class ProfileEngineTests : IDisposable
{
    private static readonly Guid BalancedPlanGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerfPlanGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid PowerSaverPlanGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotPhase08Tests",
        Guid.NewGuid().ToString("N"));

    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class FakePowerPlanProvider : IPowerPlanProvider
    {
        public Guid ActiveGuid { get; set; } = BalancedPlanGuid;
        public List<WindowsPowerPlanInfo> Plans { get; set; } =
        [
            new(BalancedPlanGuid, "Balanced", true),
            new(HighPerfPlanGuid, "High performance", false),
            new(PowerSaverPlanGuid, "Power saver", false),
        ];

        public bool FailOnSet { get; set; }
        public int SetCallCount { get; private set; }

        public PowerPlanCapabilityStatus InspectCapability()
        {
            var updated = Plans.Select(p => p with { IsActive = p.SchemeGuid == ActiveGuid }).ToList();
            return new PowerPlanCapabilityStatus(
                IsSupported: updated.Count > 0,
                CanSwitchPlans: updated.Count >= 2,
                ActivePlan: updated.FirstOrDefault(p => p.IsActive),
                AvailablePlans: updated,
                StatusMessage: "Fake test power provider");
        }

        public OperationResult<Guid> GetActivePlanGuid() => OperationResult.Success(ActiveGuid);

        public OperationResult<bool> SetActivePlan(Guid schemeGuid)
        {
            SetCallCount++;
            if (FailOnSet)
            {
                return OperationResult.Failure<bool>("FAKE_POWER_ERROR", "Simulated power policy failure.");
            }

            if (!Plans.Any(p => p.SchemeGuid == schemeGuid))
            {
                return OperationResult.Failure<bool>("POWER_PLAN_NOT_FOUND", "Plan not found.");
            }

            ActiveGuid = schemeGuid;
            return OperationResult.Success(true);
        }
    }

    private sealed class FakeProcessActionHandler : IProfileProcessActionHandler
    {
        private int _nextPid = 5000;
        public List<(int Pid, string Name, string? Path)> Running { get; } = [];
        public List<string> LaunchedPaths { get; } = [];
        public List<(int Pid, string Name)> GracefulClosed { get; } = [];

        public OperationResult<int> LaunchExecutable(string executablePath, string? arguments = null)
        {
            var pid = _nextPid++;
            var name = Path.GetFileName(executablePath);
            LaunchedPaths.Add(executablePath);
            Running.Add((pid, name, executablePath));
            return OperationResult.Success(pid);
        }

        public bool IsProcessRunning(int processId, string expectedProcessName) =>
            Running.Any(r => r.Pid == processId && r.Name.Equals(expectedProcessName, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<(int ProcessId, string ProcessName, string? ImagePath)> FindRunningByProcessName(string processName)
        {
            var target = Path.GetFileNameWithoutExtension(processName);
            return Running
                .Where(r => Path.GetFileNameWithoutExtension(r.Name).Equals(target, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public OperationResult<bool> RequestGracefulClose(int processId, string expectedProcessName)
        {
            GracefulClosed.Add((processId, expectedProcessName));
            Running.RemoveAll(r => r.Pid == processId);
            return OperationResult.Success(true);
        }
    }

    [Theory]
    [InlineData("MsMpEng.exe")]
    [InlineData("SecurityHealthService.exe")]
    [InlineData("svchost.exe")]
    [InlineData("dwm.exe")]
    [InlineData("explorer.exe")]
    [InlineData("EasyAntiCheat.exe")]
    [InlineData("BEService.exe")]
    [InlineData("vgc.exe")]
    [InlineData("TRex.GamePilot.App.exe")]
    public void ProtectedProcessDenylist_PermanentlyBlocksEssentialSecurityAndAntiCheatProcesses(string processName)
    {
        var result = ProtectedProcessDenylist.ValidateBackgroundRuleTarget(processName);
        Assert.True(result.IsFailure);
        Assert.Equal("PROCESS_DENYLIST_PROTECTED", result.Error?.Code);
    }

    [Fact]
    public async Task SaveProfile_RejectsDenylistedBackgroundRuleAndCompanionSystemPaths()
    {
        var (db, engine, _, _, _) = await CreateTestHarnessAsync();
        using var _ = db;
        using var __ = engine;

        var badRuleProfile = new PersistedProfileRecord(
            "bad-rule", "Unsafe Profile", "Should fail", MonitoringPreset.Balanced, false, false,
            null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            BackgroundRulesJson: engine.SerializeBackgroundRules([new BackgroundAppRule("MsMpEng.exe", null, BackgroundRuleMode.NotifyOnly, false)]));

        var saveBadRule = await engine.SaveProfileAsync(badRuleProfile);
        Assert.True(saveBadRule.IsFailure);
        Assert.Equal("PROCESS_DENYLIST_PROTECTED", saveBadRule.Error?.Code);

        var sysCmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cmd.exe");
        var badCompanionProfile = new PersistedProfileRecord(
            "bad-comp", "Unsafe Companion", "Should fail", MonitoringPreset.Balanced, false, false,
            null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            CompanionAppsJson: engine.SerializeCompanionApps([new CompanionAppRule(sysCmd, "Cmd", null, false, true)]));

        var saveBadComp = await engine.SaveProfileAsync(badCompanionProfile);
        Assert.True(saveBadComp.IsFailure);
        Assert.Equal("COMPANION_PROTECTED_PATH", saveBadComp.Error?.Code);
    }

    [Fact]
    public async Task ActivateAndDeactivate_RequiresApprovalJournalsBeforeMutateAndRestoresAllActions()
    {
        var (db, engine, power, procHandler, polling) = await CreateTestHarnessAsync();
        using var _ = db;
        using var __ = engine;
        await using var ___ = polling;

        Directory.CreateDirectory(_tempRoot);
        var companionExe = Path.Combine(_tempRoot, "OverlayHelper.exe");
        var bgAppExe = Path.Combine(_tempRoot, "MediaHelper.exe");
        File.WriteAllText(companionExe, "stub");
        File.WriteAllText(bgAppExe, "stub");
        procHandler.Running.Add((9001, "MediaHelper.exe", bgAppExe));

        // 1. Unapproved power plan must NOT execute even when GUID is configured.
        var unapproved = new PersistedProfileRecord(
            "prof-unapproved", "Unapproved Power", "Test", MonitoringPreset.Balanced, false, false,
            HighPerfPlanGuid.ToString("D"), PowerPlanApproved: false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await engine.SaveProfileAsync(unapproved);

        var preview = await engine.BuildActivationPreviewAsync(unapproved.Id);
        Assert.True(preview.IsSuccess);
        var powerPreview = Assert.Single(preview.Value!.Actions, a => a.ActionType == ProfileActionTypes.WindowsPowerPlan);
        Assert.True(powerPreview.RequiresApproval);
        Assert.False(powerPreview.WillExecute);

        var actUnapproved = await engine.ActivateProfileAsync(unapproved.Id);
        Assert.True(actUnapproved.IsSuccess);
        Assert.Equal(BalancedPlanGuid, power.ActiveGuid); // Power plan untouched!
        Assert.Equal(MonitoringPreset.Balanced, polling.ActivePreset);
        await engine.DeactivateActiveProfileAsync();
        Assert.Equal(MonitoringPreset.LowResource, polling.ActivePreset); // Preset restored!

        // 2. Approved profile: switches preset + power plan + launches companion + gracefully closes allowlisted app -> restores all on deactivate!
        var approved = new PersistedProfileRecord(
            "prof-full", "Competitive Profile", "Full safe actions", MonitoringPreset.Detailed, false, true,
            HighPerfPlanGuid.ToString("D"), PowerPlanApproved: true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            CompanionAppsJson: engine.SerializeCompanionApps([new CompanionAppRule(companionExe, "OverlayHelper", null, CloseGracefullyOnExit: true, IsApproved: true)]),
            BackgroundRulesJson: engine.SerializeBackgroundRules([new BackgroundAppRule("MediaHelper.exe", bgAppExe, BackgroundRuleMode.GracefulCloseAndRelaunch, IsApproved: true)]));
        await engine.SaveProfileAsync(approved);

        var actFull = await engine.ActivateProfileAsync(approved.Id);
        Assert.True(actFull.IsSuccess);
        Assert.Equal(MonitoringPreset.Detailed, polling.ActivePreset);
        Assert.Equal(HighPerfPlanGuid, power.ActiveGuid);
        Assert.Single(procHandler.LaunchedPaths, p => p.Equals(companionExe, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(procHandler.GracefulClosed, c => c.Name == "MediaHelper.exe");
        Assert.Equal(4, actFull.Value!.ActiveJournalEntryIds.Count);

        // Deactivate -> restores preset, restores Balanced power plan, gracefully closes companion, relaunches MediaHelper!
        var deact = await engine.DeactivateActiveProfileAsync("TestEnd");
        Assert.True(deact.IsSuccess);
        Assert.Equal(4, deact.Value!.RestoredCount);
        Assert.Equal(0, deact.Value.FailedCount);
        Assert.Equal(MonitoringPreset.LowResource, polling.ActivePreset);
        Assert.Equal(BalancedPlanGuid, power.ActiveGuid);
        Assert.Contains(procHandler.GracefulClosed, c => c.Name == "OverlayHelper.exe");
        Assert.Contains(procHandler.LaunchedPaths, p => p.Equals(bgAppExe, StringComparison.OrdinalIgnoreCase));
        Assert.Null(engine.ActiveProfile);
    }

    [Fact]
    public async Task ConcurrentGameStartsDuplicateEventsAmbiguousAndGameCrash_HandleTransitionsSafely()
    {
        var (db, engine, power, procHandler, polling) = await CreateTestHarnessAsync();
        using var _ = db;
        using var __ = engine;
        await using var ___ = polling;

        Directory.CreateDirectory(_tempRoot);
        var companionExe = Path.Combine(_tempRoot, "CompanionA.exe");
        File.WriteAllText(companionExe, "stub");

        var profA = new PersistedProfileRecord(
            "prof-a", "Profile A", "Game A", MonitoringPreset.Balanced, false, false,
            HighPerfPlanGuid.ToString("D"), true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            CompanionAppsJson: engine.SerializeCompanionApps([new CompanionAppRule(companionExe, "CompanionA", null, true, true)]));
        var profB = new PersistedProfileRecord(
            "prof-b", "Profile B", "Game B", MonitoringPreset.Detailed, false, false,
            PowerSaverPlanGuid.ToString("D"), true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await engine.SaveProfileAsync(profA);
        await engine.SaveProfileAsync(profB);

        var gameRepo = new SqliteGameRepository(db);
        await gameRepo.UpsertAsync(new PersistedGameRecord("game-a", "Game A", "Manual", "", _tempRoot, "Manual", "High", profA.Id, false, null, 0, DateTimeOffset.UtcNow));
        await gameRepo.UpsertAsync(new PersistedGameRecord("game-b", "Game B", "Manual", "", _tempRoot, "Manual", "High", profB.Id, false, null, 0, DateTimeOffset.UtcNow));

        // 1. Ambiguous process must NOT trigger profile actions.
        await engine.HandleActiveGameChangedAsync(new ActiveGameSessionState(
            null, null, 100, "Shared.exe", null, GameDetectionConfidence.Ambiguous, IsAmbiguous: true, ["game-a", "game-b"], DateTimeOffset.UtcNow));
        Assert.Null(engine.ActiveProfile);
        Assert.Equal(BalancedPlanGuid, power.ActiveGuid);

        // 2. Game A starts + duplicate process event fires concurrently -> companion launches ONCE!
        var sessionA = new ActiveGameSessionState("game-a", "Game A", 101, "GameA.exe", null, GameDetectionConfidence.High, false, ["game-a"], DateTimeOffset.UtcNow);
        await Task.WhenAll(
            engine.HandleActiveGameChangedAsync(sessionA),
            engine.HandleActiveGameChangedAsync(sessionA));

        Assert.NotNull(engine.ActiveProfile);
        Assert.Equal(profA.Id, engine.ActiveProfile!.ProfileId);
        Assert.Equal(HighPerfPlanGuid, power.ActiveGuid);
        Assert.Single(procHandler.LaunchedPaths); // Duplicate event did NOT double-launch!

        // 3. Game B starts while Game A is still active -> cleanly restores Game A first, then applies Game B!
        var sessionB = new ActiveGameSessionState("game-b", "Game B", 202, "GameB.exe", null, GameDetectionConfidence.High, false, ["game-b"], DateTimeOffset.UtcNow);
        await engine.HandleActiveGameChangedAsync(sessionB);

        Assert.Equal(profB.Id, engine.ActiveProfile!.ProfileId);
        Assert.Equal(PowerSaverPlanGuid, power.ActiveGuid);
        Assert.Equal(MonitoringPreset.Detailed, polling.ActivePreset);
        Assert.Contains(procHandler.GracefulClosed, c => c.Name == "CompanionA.exe");

        // 4. Game B crashes / exits -> session becomes null -> automatically restores Balanced power plan & LowResource preset!
        await engine.HandleActiveGameChangedAsync(null);
        Assert.Null(engine.ActiveProfile);
        Assert.Equal(BalancedPlanGuid, power.ActiveGuid);
        Assert.Equal(MonitoringPreset.LowResource, polling.ActivePreset);
    }

    [Fact]
    public async Task CancelledActivationAndRestorationFailure_HandleErrorsWithoutSilentSwallow()
    {
        var (db, engine, power, _, polling) = await CreateTestHarnessAsync();
        using var _ = db;
        using var __ = engine;
        await using var ___ = polling;

        var prof = new PersistedProfileRecord(
            "prof-err", "Error Profile", "Test", MonitoringPreset.Detailed, false, false,
            HighPerfPlanGuid.ToString("D"), true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        await engine.SaveProfileAsync(prof);

        // Pre-cancelled launch token throws OperationCanceledException without leaving active state.
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ActivateProfileAsync(prof.Id, cancellationToken: cts.Token));
        Assert.Null(engine.ActiveProfile);
        Assert.Equal(BalancedPlanGuid, power.ActiveGuid);

        // Activate cleanly, then simulate power plan provider failure during restoration.
        var act = await engine.ActivateProfileAsync(prof.Id);
        Assert.True(act.IsSuccess);
        Assert.Equal(HighPerfPlanGuid, power.ActiveGuid);

        power.FailOnSet = true;
        var deact = await engine.DeactivateActiveProfileAsync("TestRestoreFailure");
        Assert.True(deact.IsSuccess);
        Assert.Equal(1, deact.Value!.FailedCount); // Power plan restore failed explicitly!
        Assert.Equal(1, deact.Value.RestoredCount); // Monitoring preset still restored cleanly!

        var history = await engine.GetRestorationHistoryAsync();
        Assert.Contains(history, h => h.ActionType == ProfileActionTypes.WindowsPowerPlan && h.State == ProfileJournalStates.RestoreFailed && !string.IsNullOrEmpty(h.ErrorMessage));
    }

    [Fact]
    public async Task StartupCrashRecovery_DetectsUnfinishedJournalRestoresSafeEntriesAndRespectsUserConflicts()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        var paths = new WindowsAppPaths(Path.Combine(_tempRoot, "CrashAppData"));
        var power = new FakePowerPlanProvider { ActiveGuid = BalancedPlanGuid };
        var procHandler = new FakeProcessActionHandler();

        // Session 1: Activate profile, then "crash" (dispose without calling DeactivateActiveProfileAsync!)
        using (var db1 = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance))
        {
            await db1.InitializeAsync();
            var profRepo = new SqliteProfileRepository(db1);
            var journalRepo = new SqliteProfileActionJournalRepository(db1);
            var gameRepo = new SqliteGameRepository(db1);

            using var engine1 = new ProfileEngineService(profRepo, journalRepo, gameRepo, power, procHandler, clock, NullLogger<ProfileEngineService>.Instance);
            var prof = new PersistedProfileRecord(
                "prof-crash", "Crash Profile", "Crash test", MonitoringPreset.Balanced, false, false,
                HighPerfPlanGuid.ToString("D"), true, clock.UtcNow, clock.UtcNow);
            await engine1.SaveProfileAsync(prof);

            var act = await engine1.ActivateProfileAsync(prof.Id);
            Assert.True(act.IsSuccess);
            Assert.Equal(HighPerfPlanGuid, power.ActiveGuid);
            // Simulate abrupt app termination (no Deactivate call!).
        }

        // Session 2A: User manually changed Windows to PowerSaver after the crash -> must detect UserModifiedConflict!
        power.ActiveGuid = PowerSaverPlanGuid;
        using (var db2 = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance))
        {
            await db2.InitializeAsync();
            using var engine2 = new ProfileEngineService(
                new SqliteProfileRepository(db2),
                new SqliteProfileActionJournalRepository(db2),
                new SqliteGameRepository(db2),
                power,
                procHandler,
                clock,
                NullLogger<ProfileEngineService>.Instance);

            var inspected = await engine2.InspectUnfinishedJournalAsync();
            var powerEntry = Assert.Single(inspected, i => i.ActionType == ProfileActionTypes.WindowsPowerPlan);
            Assert.True(powerEntry.UserModifiedConflict);
            Assert.False(powerEntry.SafeToAutoRestore);

            // Safe recovery MUST skip conflicting entry and NOT overwrite user's PowerSaver choice!
            var safeRecovery = await engine2.RecoverUnfinishedJournalAsync(includeConflictingEntries: false);
            Assert.Equal(1, safeRecovery.Value!.SkippedConflictCount);
            Assert.Equal(PowerSaverPlanGuid, power.ActiveGuid);

            // Now simulate normal crash where Windows is STILL on HighPerf (no user conflict) -> restores cleanly!
            power.ActiveGuid = HighPerfPlanGuid;
            var inspectedAgain = await engine2.InspectUnfinishedJournalAsync();
            Assert.True(Assert.Single(inspectedAgain).SafeToAutoRestore);

            var restored = await engine2.RecoverUnfinishedJournalAsync(includeConflictingEntries: false);
            Assert.Equal(1, restored.Value!.RestoredCount);
            Assert.Equal(BalancedPlanGuid, power.ActiveGuid);
            Assert.Empty(engine2.PendingStartupRecovery);
        }
    }

    [Fact]
    public void WindowsPowerPlanProvider_InspectsRealHostPlansSafelyWithoutElevation()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var provider = new WindowsPowerPlanProvider();
        var cap = provider.InspectCapability();
        var active = provider.GetActivePlanGuid();

        Assert.True(active.IsSuccess);
        Assert.NotEqual(Guid.Empty, active.Value);
        Assert.True(cap.IsSupported);
        Assert.NotEmpty(cap.AvailablePlans);
        Assert.NotNull(cap.ActivePlan);
    }

    private async Task<(SqliteDatabaseService Db, ProfileEngineService Engine, FakePowerPlanProvider Power, FakeProcessActionHandler Proc, SensorPollingService Polling)> CreateTestHarnessAsync()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero));
        var paths = new WindowsAppPaths(Path.Combine(_tempRoot, Guid.NewGuid().ToString("N")));
        var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();

        var power = new FakePowerPlanProvider();
        var proc = new FakeProcessActionHandler();
        var hwProvider = new UnavailableHardwareProvider();
        var polling = new SensorPollingService(hwProvider, clock, NullLogger<SensorPollingService>.Instance);

        var engine = new ProfileEngineService(
            new SqliteProfileRepository(db),
            new SqliteProfileActionJournalRepository(db),
            new SqliteGameRepository(db),
            power,
            proc,
            clock,
            NullLogger<ProfileEngineService>.Instance,
            polling);

        return (db, engine, power, proc, polling);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient WAL lock cleanup.
        }
    }
}
