using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Infrastructure.Games;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Storage;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class GameDiscoveryAndProcessTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotPhase07Tests",
        Guid.NewGuid().ToString("N"));

    private sealed class FakeClock(DateTimeOffset now) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private sealed class FakeRegistryLookup : IReadOnlyRegistryLookup
    {
        public Dictionary<(RegistryHiveRoot, string, string), string> Values { get; } = [];
        public Dictionary<(RegistryHiveRoot, string), IReadOnlyList<string>> SubKeys { get; } = [];

        public string? ReadStringValue(RegistryHiveRoot hive, string subKeyPath, string valueName) =>
            Values.TryGetValue((hive, subKeyPath, valueName), out var v) ? v : null;

        public IReadOnlyList<string> EnumerateSubKeyNames(RegistryHiveRoot hive, string subKeyPath) =>
            SubKeys.TryGetValue((hive, subKeyPath), out var list) ? list : [];
    }

    private sealed class FakeProcessEnumerator : IProcessEnumerator
    {
        public List<RunningProcessSnapshot> Processes { get; set; } = [];

        public IReadOnlyList<RunningProcessSnapshot> EnumerateProcesses() => Processes.ToList();
    }

    private sealed class FakeUriLauncher : IUriLaunchHandler
    {
        public List<Uri> LaunchedUris { get; } = [];

        public Task<OperationResult<bool>> LaunchUriAsync(Uri uri, CancellationToken cancellationToken = default)
        {
            LaunchedUris.Add(uri);
            return Task.FromResult(OperationResult.Success(true));
        }
    }

    [Fact]
    public async Task SteamAdapter_DiscoversLinkedLibrariesFiltersUtilitiesDetectsAmbiguousAndHandlesMalformed()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
        var primarySteam = Path.Combine(_tempRoot, "SteamRoot");
        var secondarySteam = Path.Combine(_tempRoot, "SteamLib2");
        Directory.CreateDirectory(Path.Combine(primarySteam, "steamapps", "common", "AlphaQuest"));
        Directory.CreateDirectory(Path.Combine(secondarySteam, "steamapps", "common", "DualBinGame"));

        // Write libraryfolders.vdf pointing to secondary library + one missing library
        var missingLib = Path.Combine(_tempRoot, "MissingDriveLib");
        var vdf = $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path" "{{primarySteam.Replace("\\", "\\\\")}}"
                }
                "1"
                {
                    "path" "{{secondarySteam.Replace("\\", "\\\\")}}"
                }
                "2"
                {
                    "path" "{{missingLib.Replace("\\", "\\\\")}}"
                }
            }
            """;
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "libraryfolders.vdf"), vdf);

        // AlphaQuest: single clear game exe + utility exes that must be excluded
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "common", "AlphaQuest", "AlphaQuest.exe"), "stub");
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "common", "AlphaQuest", "unins000.exe"), "stub");
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "common", "AlphaQuest", "UnityCrashHandler64.exe"), "stub");
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "common", "AlphaQuest", "vcredist_x64.exe"), "stub");

        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "appmanifest_1001.acf"), """
            "AppState"
            {
                "appid" "1001"
                "name" "Alpha Quest"
                "StateFlags" "4"
                "installdir" "AlphaQuest"
            }
            """);

        // Steamworks Common Redistributables (228980) must be skipped
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "appmanifest_228980.acf"), """
            "AppState"
            {
                "appid" "228980"
                "name" "Steamworks Common Redistributables"
                "StateFlags" "4"
                "installdir" "Steamworks Shared"
            }
            """);

        // Malformed ACF + path traversal ACF
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "appmanifest_9991.acf"), "\"AppState\" { \"appid\" \"unclosed");
        File.WriteAllText(Path.Combine(primarySteam, "steamapps", "appmanifest_9992.acf"), """
            "AppState"
            {
                "appid" "9992"
                "name" "Traversal Attempt"
                "StateFlags" "4"
                "installdir" "..\\..\\Windows"
            }
            """);

        // Secondary library: two equally plausible executables -> Ambiguous!
        File.WriteAllText(Path.Combine(secondarySteam, "steamapps", "common", "DualBinGame", "EngineDX11.exe"), "stub");
        File.WriteAllText(Path.Combine(secondarySteam, "steamapps", "common", "DualBinGame", "EngineDX12.exe"), "stub");
        File.WriteAllText(Path.Combine(secondarySteam, "steamapps", "appmanifest_2002.acf"), """
            "AppState"
            {
                "appid" "2002"
                "name" "Dual Binary Adventure"
                "StateFlags" "4"
                "installdir" "DualBinGame"
            }
            """);

        var missingCustomFolder = Path.Combine(_tempRoot, "NonExistentCustomSteam");
        var adapter = new SteamGameDiscoveryAdapter(new FakeRegistryLookup(), clock);
        var report = await adapter.DiscoverAsync(new GameDiscoveryRequest([primarySteam, missingCustomFolder], IncludeDefaultLocations: false));

        Assert.Equal(2, report.Candidates.Count);

        var alpha = Assert.Single(report.Candidates, c => c.ExternalAppId == "1001");
        Assert.Equal("Alpha Quest", alpha.Title);
        Assert.EndsWith("AlphaQuest.exe", alpha.PrimaryExecutablePath, StringComparison.OrdinalIgnoreCase);
        Assert.Single(alpha.ExecutableMappings); // Utility exes filtered out!
        Assert.Equal(GameDetectionConfidence.Medium, alpha.Confidence);
        Assert.Equal("steam://rungameid/1001", alpha.LaunchUri);

        var dual = Assert.Single(report.Candidates, c => c.ExternalAppId == "2002");
        Assert.Equal(GameDetectionConfidence.Ambiguous, dual.Confidence);
        Assert.Equal(2, dual.ExecutableMappings.Count);

        Assert.Contains(report.Issues, i => i.Code == "FOLDER_MISSING");
        Assert.Contains(report.Issues, i => i.Code == "MALFORMED_ACF");
        Assert.Contains(report.Issues, i => i.Code == "PATH_TRAVERSAL_BLOCKED");
        Assert.Contains(report.Issues, i => i.Code == "LIBRARY_FOLDER_MISSING");
    }

    [Fact]
    public async Task EpicAdapter_ParsesItemManifestsSkipsDlcAndHandlesMalformedAndTraversal()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 12, 5, 0, TimeSpan.Zero));
        var manifestsDir = Path.Combine(_tempRoot, "EpicManifests");
        var gameDir = Path.Combine(_tempRoot, "EpicGames", "NebulaRunner");
        Directory.CreateDirectory(manifestsDir);
        Directory.CreateDirectory(Path.Combine(gameDir, "Binaries", "Win64"));

        File.WriteAllText(Path.Combine(gameDir, "NebulaLauncher.exe"), "stub");
        File.WriteAllText(Path.Combine(gameDir, "Binaries", "Win64", "NebulaRunner-Win64-Shipping.exe"), "stub");

        // Main game manifest
        File.WriteAllText(Path.Combine(manifestsDir, "main.item"), $$"""
            {
                "AppName": "NebulaApp01",
                "MainGameAppName": "NebulaApp01",
                "DisplayName": "Nebula Runner",
                "InstallLocation": "{{gameDir.Replace("\\", "\\\\")}}",
                "LaunchExecutable": "NebulaLauncher.exe",
                "bIsIncompleteInstall": false
            }
            """);

        // DLC manifest (must be skipped!)
        File.WriteAllText(Path.Combine(manifestsDir, "dlc.item"), $$"""
            {
                "AppName": "NebulaDlcPack",
                "MainGameAppName": "NebulaApp01",
                "DisplayName": "Nebula Runner Soundtrack DLC",
                "InstallLocation": "{{gameDir.Replace("\\", "\\\\")}}"
            }
            """);

        // Malformed JSON manifest
        File.WriteAllText(Path.Combine(manifestsDir, "corrupt.item"), "{ broken json !!!");

        // Path traversal LaunchExecutable
        File.WriteAllText(Path.Combine(manifestsDir, "traversal.item"), $$"""
            {
                "AppName": "EvilApp",
                "DisplayName": "Traversal Game",
                "InstallLocation": "{{gameDir.Replace("\\", "\\\\")}}",
                "LaunchExecutable": "..\\..\\Windows\\System32\\cmd.exe"
            }
            """);

        var adapter = new EpicGameDiscoveryAdapter(clock);
        var report = await adapter.DiscoverAsync(new GameDiscoveryRequest([manifestsDir], IncludeDefaultLocations: false));

        var nebula = Assert.Single(report.Candidates, c => c.ExternalAppId == "NebulaApp01");
        Assert.Equal("Nebula Runner", nebula.Title);
        Assert.Equal(GameDetectionConfidence.High, nebula.Confidence);
        Assert.EndsWith("NebulaLauncher.exe", nebula.PrimaryExecutablePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, nebula.ExecutableMappings.Count); // Launcher + Win64-Shipping exe both mapped!
        Assert.Equal("com.epicgames.launcher://apps/NebulaApp01?action=launch&silent=true", nebula.LaunchUri);

        Assert.DoesNotContain(report.Candidates, c => c.ExternalAppId == "NebulaDlcPack");
        Assert.Contains(report.Issues, i => i.Code == "MALFORMED_JSON");
        Assert.Contains(report.Issues, i => i.Code == "PATH_TRAVERSAL_BLOCKED");
    }

    [Fact]
    public async Task GogAdapter_ParsesPlayTasksSkipsDlcDetectsAmbiguousAndHandlesMalformed()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 12, 10, 0, TimeSpan.Zero));
        var gogRoot = Path.Combine(_tempRoot, "GogGames");
        var witcherDir = Path.Combine(gogRoot, "ChronicleRPG");
        var ambigDir = Path.Combine(gogRoot, "NoPrimaryTasks");
        Directory.CreateDirectory(Path.Combine(witcherDir, "bin"));
        Directory.CreateDirectory(ambigDir);

        File.WriteAllText(Path.Combine(witcherDir, "bin", "ChronicleDX12.exe"), "stub");
        File.WriteAllText(Path.Combine(witcherDir, "bin", "ChronicleDX11.exe"), "stub");

        File.WriteAllText(Path.Combine(witcherDir, "goggame-1207658695.info"), """
            {
                "gameId": "1207658695",
                "rootGameId": "1207658695",
                "name": "Chronicle RPG",
                "playTasks": [
                    { "isPrimary": true, "type": "FileTask", "path": "bin\\ChronicleDX12.exe" },
                    { "isPrimary": false, "type": "FileTask", "path": "bin\\ChronicleDX11.exe" }
                ]
            }
            """);

        // Pure DLC descriptor (must be skipped)
        File.WriteAllText(Path.Combine(witcherDir, "goggame-1207658999.info"), """
            {
                "gameId": "1207658999",
                "rootGameId": "1207658695",
                "name": "Chronicle RPG Expansion"
            }
            """);

        // Ambiguous playTasks (2 FileTasks, neither marked isPrimary)
        File.WriteAllText(Path.Combine(ambigDir, "ModeA.exe"), "stub");
        File.WriteAllText(Path.Combine(ambigDir, "ModeB.exe"), "stub");
        File.WriteAllText(Path.Combine(ambigDir, "goggame-55555.info"), """
            {
                "gameId": "55555",
                "rootGameId": "55555",
                "name": "Dual Mode Tactics",
                "playTasks": [
                    { "type": "FileTask", "path": "ModeA.exe" },
                    { "type": "FileTask", "path": "ModeB.exe" }
                ]
            }
            """);

        // Malformed info file
        File.WriteAllText(Path.Combine(ambigDir, "goggame-broken.info"), "{ not valid json");

        var adapter = new GogGameDiscoveryAdapter(new FakeRegistryLookup(), clock);
        var report = await adapter.DiscoverAsync(new GameDiscoveryRequest([gogRoot], IncludeDefaultLocations: false));

        Assert.Equal(2, report.Candidates.Count);
        var rpg = Assert.Single(report.Candidates, c => c.ExternalAppId == "1207658695");
        Assert.Equal(GameDetectionConfidence.High, rpg.Confidence);
        Assert.EndsWith("ChronicleDX12.exe", rpg.PrimaryExecutablePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, rpg.ExecutableMappings.Count);

        var tactics = Assert.Single(report.Candidates, c => c.ExternalAppId == "55555");
        Assert.Equal(GameDetectionConfidence.Ambiguous, tactics.Confidence);
        Assert.Contains(report.Issues, i => i.Code == "MALFORMED_JSON");
    }

    [Fact]
    public async Task LibraryService_DeduplicatesPreservesUserOverridesValidatesManualAddAndSurvivesRestart()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero));
        var dataRoot = Path.Combine(_tempRoot, "AppData");
        var paths = new WindowsAppPaths(dataRoot);

        // Prepare a Steam game on disk
        var steamRoot = Path.Combine(_tempRoot, "SteamMerge");
        var gameDir = Path.Combine(steamRoot, "steamapps", "common", "StarForge");
        Directory.CreateDirectory(gameDir);
        var mainExe = Path.Combine(gameDir, "StarForge.exe");
        var dx12Exe = Path.Combine(gameDir, "StarForgeDX12.exe");
        var scriptPath = Path.Combine(gameDir, "launch.bat");
        File.WriteAllText(mainExe, "stub");
        File.WriteAllText(dx12Exe, "stub");
        File.WriteAllText(scriptPath, "@echo off");
        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "appmanifest_777.acf"), """
            "AppState"
            {
                "appid" "777"
                "name" "Star Forge"
                "StateFlags" "4"
                "installdir" "StarForge"
            }
            """);

        using (var db1 = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance))
        {
            var init = await db1.InitializeAsync();
            Assert.True(init.IsSuccess);
            Assert.Equal(SqliteDatabaseService.LatestSchemaVersion, init.Value!.SchemaVersion);

            var settingsStore = new SqliteSettingsStore(db1, clock, NullLogger<SqliteSettingsStore>.Instance);
            await settingsStore.SaveAsync(new AppOptions
            {
                CustomSteamFolders = [steamRoot],
                EnableSteamDiscovery = true,
                EnableEpicDiscovery = false,
                EnableGogDiscovery = false,
            });

            var repo = new SqliteGameRepository(db1);
            var steamAdapter = new SteamGameDiscoveryAdapter(new FakeRegistryLookup(), clock);
            using var service = new GameLibraryService(repo, settingsStore, [steamAdapter], clock, NullLogger<GameLibraryService>.Instance);

            // Manual add rejects scripts, missing files, and System32 binaries
            var badScript = await service.AddManualGameAsync("Bad", scriptPath);
            Assert.True(badScript.IsFailure);
            Assert.Equal("NOT_AN_EXECUTABLE", badScript.Error?.Code);

            var missingExe = await service.AddManualGameAsync("Missing", Path.Combine(gameDir, "nope.exe"));
            Assert.True(missingExe.IsFailure);
            Assert.Equal("EXE_NOT_FOUND", missingExe.Error?.Code);

            var sysExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cmd.exe");
            if (File.Exists(sysExe))
            {
                var blockedSys = await service.AddManualGameAsync("Cmd", sysExe);
                Assert.True(blockedSys.IsFailure);
                Assert.Equal("PROTECTED_SYSTEM_PATH", blockedSys.Error?.Code);
            }

            // Manually add StarForge.exe first with a custom title
            var manualAdd = await service.AddManualGameAsync("My Custom Star Forge", mainExe, gameDir);
            Assert.True(manualAdd.IsSuccess);

            // Now run Steam discovery — must deduplicate against the manual entry AND preserve custom title & confirmation!
            var scan = await service.RefreshLibraryAsync();
            Assert.Equal(0, scan.AddedCount);
            Assert.Equal(1, scan.UpdatedCount);
            Assert.Equal(1, scan.DuplicatesResolvedCount);

            var games = await service.GetAllGamesAsync();
            var singleGame = Assert.Single(games);
            Assert.Equal("My Custom Star Forge", singleGame.Title);
            Assert.Equal("777", singleGame.ExternalAppId);
            Assert.Equal("steam://rungameid/777", singleGame.LaunchUri);
            Assert.Equal(2, service.ParseExecutableMappings(singleGame).Count); // Both mainExe & dx12Exe merged!

            // Confirm switching primary executable & marking ignored
            var primarySwitch = await service.SetPrimaryExecutableAsync(singleGame.Id, dx12Exe);
            Assert.True(primarySwitch.IsSuccess);
            Assert.EndsWith("StarForgeDX12.exe", primarySwitch.Value!.ExecutablePath, StringComparison.OrdinalIgnoreCase);

            var ignored = await service.SetIgnoredAsync(singleGame.Id, true);
            Assert.True(ignored.IsSuccess);
            Assert.True(ignored.Value!.IsIgnored);
        }

        // Simulate app restart with a fresh SQLite connection & service
        using (var db2 = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance))
        {
            await db2.InitializeAsync();
            var repo2 = new SqliteGameRepository(db2);
            var settings2 = new SqliteSettingsStore(db2, clock, NullLogger<SqliteSettingsStore>.Instance);
            using var service2 = new GameLibraryService(repo2, settings2, [], clock, NullLogger<GameLibraryService>.Instance);

            var reloaded = await service2.GetAllGamesAsync();
            var surviving = Assert.Single(reloaded);
            Assert.Equal("My Custom Star Forge", surviving.Title);
            Assert.True(surviving.IsIgnored);
            Assert.EndsWith("StarForgeDX12.exe", surviving.ExecutablePath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, service2.ParseExecutableMappings(surviving).Count);
        }
    }

    [Fact]
    public async Task ProcessMonitor_HandlesLauncherToGameTransitionExitAmbiguityAndIgnoredGames()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero));
        var dataRoot = Path.Combine(_tempRoot, "ProcAppData");
        var paths = new WindowsAppPaths(dataRoot);
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();

        var repo = new SqliteGameRepository(db);
        var settingsStore = new SqliteSettingsStore(db, clock, NullLogger<SqliteSettingsStore>.Instance);
        using var library = new GameLibraryService(repo, settingsStore, [], clock, NullLogger<GameLibraryService>.Instance);

        // Create 3 local dummy games on disk
        var g1Dir = Path.Combine(_tempRoot, "Games", "ApexSim");
        var g2Dir = Path.Combine(_tempRoot, "Games", "SharedNameA");
        var g3Dir = Path.Combine(_tempRoot, "Games", "SharedNameB");
        var ignoredDir = Path.Combine(_tempRoot, "Games", "IgnoredTitle");
        Directory.CreateDirectory(g1Dir);
        Directory.CreateDirectory(g2Dir);
        Directory.CreateDirectory(g3Dir);
        Directory.CreateDirectory(ignoredDir);

        var g1Launcher = Path.Combine(g1Dir, "ApexLauncher.exe");
        var g1Child = Path.Combine(g1Dir, "ApexSim-Win64-Shipping.exe");
        var g2Exe = Path.Combine(g2Dir, "GameClient.exe");
        var g3Exe = Path.Combine(g3Dir, "GameClient.exe");
        var ignoredExe = Path.Combine(ignoredDir, "IgnoredGame.exe");
        File.WriteAllText(g1Launcher, "stub");
        File.WriteAllText(g1Child, "stub");
        File.WriteAllText(g2Exe, "stub");
        File.WriteAllText(g3Exe, "stub");
        File.WriteAllText(ignoredExe, "stub");

        var g1 = (await library.AddManualGameAsync("Apex Sim", g1Launcher, g1Dir)).Value!;
        var g2 = (await library.AddManualGameAsync("Shared A", g2Exe, g2Dir)).Value!;
        var g3 = (await library.AddManualGameAsync("Shared B", g3Exe, g3Dir)).Value!;
        var gIgnored = (await library.AddManualGameAsync("Ignored Title", ignoredExe, ignoredDir)).Value!;
        await library.SetIgnoredAsync(gIgnored.Id, true);

        var fakeEnum = new FakeProcessEnumerator();
        await using var monitor = new GameProcessMonitorService(
            fakeEnum,
            library,
            clock,
            NullLogger<GameProcessMonitorService>.Instance,
            handoffGraceCycles: 1);

        // 1. Generic launcher / ignored game must NEVER match
        fakeEnum.Processes =
        [
            new RunningProcessSnapshot(100, 1, "steam.exe", @"C:\Program Files (x86)\Steam\steam.exe"),
            new RunningProcessSnapshot(101, 1, "launcher.exe", null, IsAccessRestricted: true),
            new RunningProcessSnapshot(102, 1, "IgnoredGame.exe", ignoredExe),
        ];
        Assert.Null(await monitor.PollOnceAsync());

        // 2. Launcher starts -> matches Apex Sim
        fakeEnum.Processes =
        [
            new RunningProcessSnapshot(200, 100, "ApexLauncher.exe", g1Launcher),
        ];
        var s1 = await monitor.PollOnceAsync();
        Assert.NotNull(s1);
        Assert.Equal(g1.Id, s1!.GameId);
        Assert.Equal(200, s1.ProcessId);

        // 3. Launcher spawns child game binary inside install directory -> transitions cleanly to child PID 300!
        fakeEnum.Processes =
        [
            new RunningProcessSnapshot(200, 100, "ApexLauncher.exe", g1Launcher),
            new RunningProcessSnapshot(300, 200, "ApexSim-Win64-Shipping.exe", g1Child),
        ];
        var s2 = await monitor.PollOnceAsync();
        Assert.NotNull(s2);
        Assert.Equal(g1.Id, s2!.GameId);
        Assert.Equal(300, s2.ProcessId);
        Assert.Contains("Transitioned", s2.TransitionNote!, StringComparison.OrdinalIgnoreCase);

        // 4. Launcher exits while child game stays running -> session stays alive on PID 300!
        fakeEnum.Processes =
        [
            new RunningProcessSnapshot(300, 200, "ApexSim-Win64-Shipping.exe", g1Child),
        ];
        var s3 = await monitor.PollOnceAsync();
        Assert.NotNull(s3);
        Assert.Equal(300, s3!.ProcessId);

        // 5. Game exits -> 1st missed poll uses grace cycle; 2nd missed poll cleanly ends session!
        fakeEnum.Processes = [];
        Assert.NotNull(await monitor.PollOnceAsync()); // Grace cycle 1
        Assert.Null(await monitor.PollOnceAsync());    // Ended cleanly!

        // 6. Elevated/access-restricted process with shared filename 'GameClient.exe' -> flags Ambiguous!
        fakeEnum.Processes =
        [
            new RunningProcessSnapshot(400, 1, "GameClient.exe", null, IsAccessRestricted: true),
        ];
        var ambiguous = await monitor.PollOnceAsync();
        Assert.NotNull(ambiguous);
        Assert.True(ambiguous!.IsAmbiguous);
        Assert.Equal(2, ambiguous.CandidateGameIds.Count);
        Assert.Contains(g2.Id, ambiguous.CandidateGameIds);
        Assert.Contains(g3.Id, ambiguous.CandidateGameIds);

        // 7. User confirms ambiguous match belongs to Shared B -> resolves cleanly!
        var confirm = await monitor.ConfirmAmbiguousAssociationAsync(g3.Id);
        Assert.True(confirm.IsSuccess);
        Assert.NotNull(monitor.ActiveGame);
        Assert.False(monitor.ActiveGame!.IsAmbiguous);
        Assert.Equal(g3.Id, monitor.ActiveGame.GameId);
    }

    [Fact]
    public async Task SafeLauncherService_ValidatesLauncherUrisAndRejectsUnsafeSchemes()
    {
        Assert.True(SafeGameLauncherService.IsAllowedLauncherUri("steam://rungameid/1091500"));
        Assert.True(SafeGameLauncherService.IsAllowedLauncherUri("com.epicgames.launcher://apps/Nebula_App-1?action=launch&silent=true"));

        Assert.False(SafeGameLauncherService.IsAllowedLauncherUri("steam://rungameid/1091500 & calc.exe"));
        Assert.False(SafeGameLauncherService.IsAllowedLauncherUri("javascript:alert(1)"));
        Assert.False(SafeGameLauncherService.IsAllowedLauncherUri("file:///C:/Windows/System32/cmd.exe"));
        Assert.False(SafeGameLauncherService.IsAllowedLauncherUri("http://example.com"));

        var clock = new FakeClock(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero));
        var paths = new WindowsAppPaths(Path.Combine(_tempRoot, "LaunchAppData"));
        using var db = new SqliteDatabaseService(paths, clock, NullLogger<SqliteDatabaseService>.Instance);
        await db.InitializeAsync();
        var repo = new SqliteGameRepository(db);
        var uriLauncher = new FakeUriLauncher();
        var launcherService = new SafeGameLauncherService(repo, clock, uriLauncher);

        var steamGame = new Core.Persistence.PersistedGameRecord(
            "steam-1091500", "Test Steam Game", "Steam", "", @"C:\Games\Test", "Steam", "High",
            null, false, null, 0, clock.UtcNow, "1091500", "steam://rungameid/1091500");
        await repo.UpsertAsync(steamGame);

        var res = await launcherService.LaunchGameAsync(steamGame);
        Assert.True(res.IsSuccess);
        Assert.Single(uriLauncher.LaunchedUris);
        Assert.Equal("steam://rungameid/1091500", uriLauncher.LaunchedUris[0].OriginalString);

        var reloaded = await repo.GetByIdAsync("steam-1091500");
        Assert.Equal(clock.UtcNow, reloaded!.LastPlayedUtc);
    }

    [Fact]
    public void WindowsProcessEnumerator_ReadsCurrentProcessSafelyWithoutElevation()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var enumerator = new WindowsProcessEnumerator();
        var processes = enumerator.EnumerateProcesses();
        var currentPid = Environment.ProcessId;

        Assert.NotEmpty(processes);
        var self = Assert.Single(processes, p => p.ProcessId == currentPid);
        Assert.False(self.IsAccessRestricted);
        Assert.False(string.IsNullOrWhiteSpace(self.ImagePath));
        Assert.True(File.Exists(self.ImagePath));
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
            // Ignore transient cleanup lock on SQLite WAL handles.
        }
    }
}
