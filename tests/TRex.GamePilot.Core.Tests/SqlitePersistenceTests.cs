using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Persistence;
using TRex.GamePilot.Infrastructure.Persistence;
using TRex.GamePilot.Infrastructure.Storage;
using TRex.GamePilot.Infrastructure.Time;
using Xunit;

namespace TRex.GamePilot.Core.Tests;

public sealed class SqlitePersistenceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "TRexGamePilotSqliteTests",
        Guid.NewGuid().ToString("N"));

    private readonly WindowsAppPaths _paths;
    private readonly SystemClock _clock = new();

    public SqlitePersistenceTests()
    {
        _paths = new WindowsAppPaths(_tempRoot);
    }

    [Fact]
    public async Task FreshDatabase_EnablesWalForeignKeysAndSeedsDefaultProfile()
    {
        using var db = CreateDb();
        var init = await db.InitializeAsync();

        Assert.True(init.IsSuccess);
        Assert.Equal(DatabaseState.Ready, init.Value!.State);
        Assert.Equal(SqliteDatabaseService.LatestSchemaVersion, init.Value.SchemaVersion);
        Assert.Equal(1, init.Value.ProfilesCount);

        await using var conn = await db.OpenConnectionAsync();
        await using (var walCmd = conn.CreateCommand())
        {
            walCmd.CommandText = "PRAGMA journal_mode;";
            var mode = (await walCmd.ExecuteScalarAsync())?.ToString();
            Assert.Equal("wal", mode, ignoreCase: true);
        }

        await using (var fkCmd = conn.CreateCommand())
        {
            fkCmd.CommandText = "PRAGMA foreign_keys;";
            var fk = Convert.ToInt32(await fkCmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(1, fk);
        }
    }

    [Fact]
    public async Task Migrations_SupportUpgradeIdempotencyRollbackAndNewerSchemaGuard()
    {
        // Step 1: Initialize only v1 migration
        var v1Migrations = new[]
        {
            new SqliteMigration(1, "V1Only", "CREATE TABLE test_items (id TEXT PRIMARY KEY NOT NULL);"),
        };
        using var dbV1 = new SqliteDatabaseService(_paths, _clock, NullLogger<SqliteDatabaseService>.Instance, v1Migrations);
        var r1 = await dbV1.InitializeAsync();
        Assert.True(r1.IsSuccess);
        Assert.Equal(1, r1.Value!.SchemaVersion);

        // Step 2: Upgrade to v2 and confirm pre-upgrade backup file created + idempotent re-run
        var v2Migrations = new[]
        {
            v1Migrations[0],
            new SqliteMigration(2, "V2AddCol", "ALTER TABLE test_items ADD COLUMN note TEXT NULL;"),
        };
        using var dbV2 = new SqliteDatabaseService(_paths, _clock, NullLogger<SqliteDatabaseService>.Instance, v2Migrations);
        var r2 = await dbV2.InitializeAsync();
        Assert.True(r2.IsSuccess);
        Assert.Equal(2, r2.Value!.SchemaVersion);
        Assert.True(Directory.EnumerateFiles(_paths.DataDirectory, "gamepilot-pre-v2-*.backup.db").Any());

        var r2Again = await dbV2.InitializeAsync();
        Assert.True(r2Again.IsSuccess);

        // Step 3: Failing v3 migration rolls back atomically without advancing schema
        var failingV3 = new[]
        {
            v2Migrations[0],
            v2Migrations[1],
            new SqliteMigration(3, "BrokenV3", "CREATE TABLE should_rollback (id INT); INVALID SQL HERE;"),
        };
        using var dbV3Fail = new SqliteDatabaseService(_paths, _clock, NullLogger<SqliteDatabaseService>.Instance, failingV3);
        var r3 = await dbV3Fail.InitializeAsync();
        Assert.True(r3.IsFailure);

        await using (var conn = await dbV2.OpenConnectionAsync())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='should_rollback';";
            var exists = Convert.ToInt32(await cmd.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(0, exists);
        }

        // Step 4: Older app opening newer schema fails safely without deleting data
        using var dbOlder = new SqliteDatabaseService(_paths, _clock, NullLogger<SqliteDatabaseService>.Instance, v1Migrations);
        var rTooNew = await dbOlder.InitializeAsync();
        Assert.True(rTooNew.IsFailure);
        Assert.Equal("DB_SCHEMA_TOO_NEW", rTooNew.Error?.Code);
        Assert.Equal(DatabaseState.SchemaTooNew, dbOlder.CurrentHealth.State);
    }

    [Fact]
    public async Task SettingsStore_PersistsAcrossRestartAndValidatesInput()
    {
        using var db1 = CreateDb();
        await db1.InitializeAsync();
        var store1 = new SqliteSettingsStore(db1, _clock, NullLogger<SqliteSettingsStore>.Instance);

        var updated = new AppOptions
        {
            MonitoringPreset = MonitoringPreset.Balanced,
            PollingIntervalMs = 1_000,
            StartupRoute = NavigationRoute.Hardware,
            DataRetentionDays = 90,
            DatabaseCapMb = 1_000,
            CompactDashboardCards = false,
        };

        var saved = await store1.SaveAsync(updated);
        Assert.True(saved.IsSuccess);

        // Simulate clean process restart
        SqliteConnection.ClearAllPools();
        using var db2 = CreateDb();
        await db2.InitializeAsync();
        var store2 = new SqliteSettingsStore(db2, _clock, NullLogger<SqliteSettingsStore>.Instance);

        var reloaded = await store2.LoadAsync();
        Assert.Equal(MonitoringPreset.Balanced, reloaded.MonitoringPreset);
        Assert.Equal(1_000, reloaded.PollingIntervalMs);
        Assert.Equal(NavigationRoute.Hardware, reloaded.StartupRoute);
        Assert.Equal(90, reloaded.DataRetentionDays);
        Assert.Equal(1_000, reloaded.DatabaseCapMb);
        Assert.False(reloaded.CompactDashboardCards);
    }

    [Fact]
    public async Task CorruptedDatabase_QuarantinesFileAndRecoversCleanly()
    {
        _paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(_paths.DatabaseFilePath, "CORRUPTED_NON_SQLITE_GARBAGE_BYTES_0123456789");

        using var db = CreateDb();
        var init = await db.InitializeAsync();

        Assert.True(init.IsSuccess);
        Assert.Equal(DatabaseState.RecoveredFromCorruption, init.Value!.State);
        Assert.False(string.IsNullOrWhiteSpace(init.Value.QuarantinedBackupPath));
        Assert.True(File.Exists(init.Value.QuarantinedBackupPath));

        // Recovered database must immediately support normal writes
        var store = new SqliteSettingsStore(db, _clock, NullLogger<SqliteSettingsStore>.Instance);
        var saved = await store.SaveAsync(new AppOptions { DataRetentionDays = 14 });
        Assert.True(saved.IsSuccess);
        Assert.Equal(14, (await store.LoadAsync()).DataRetentionDays);
    }

    [Fact]
    public async Task LockedDatabase_ReturnsGracefulFailureInsteadOfCrashing()
    {
        using var dbSetup = CreateDb();
        await dbSetup.InitializeAsync();

        using var shortTimeoutDb = CreateDb(busyTimeoutMs: 150);
        var store = new SqliteSettingsStore(shortTimeoutDb, _clock, NullLogger<SqliteSettingsStore>.Instance);

        // Hold an exclusive write lock on a separate raw connection
        await using var lockConn = new SqliteConnection($"Data Source={_paths.DatabaseFilePath};Pooling=False");
        await lockConn.OpenAsync();
        await using var lockCmd = lockConn.CreateCommand();
        lockCmd.CommandText = "BEGIN EXCLUSIVE;";
        await lockCmd.ExecuteNonQueryAsync();

        try
        {
            var result = await store.SaveAsync(new AppOptions { DataRetentionDays = 7 });
            Assert.True(result.IsFailure);
            Assert.Equal("DB_LOCKED", result.Error?.Code);
        }
        finally
        {
            await using var unlockCmd = lockConn.CreateCommand();
            unlockCmd.CommandText = "ROLLBACK;";
            await unlockCmd.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Repositories_PersistRetrieveBatchCascadeAndProtectGlobalDefault()
    {
        using var db = CreateDb();
        await db.InitializeAsync();

        var profiles = new SqliteProfileRepository(db);
        var games = new SqliteGameRepository(db);
        var journal = new SqliteProfileActionJournalRepository(db);
        var sessions = new SqliteGamingSessionRepository(db);
        var reports = new SqliteDiagnosticReportRepository(db);
        var integrations = new SqliteIntegrationPreferenceRepository(db);

        // Protect global-default profile
        var delDefault = await profiles.DeleteAsync("global-default");
        Assert.True(delDefault.IsFailure);
        Assert.Equal("PROFILE_PROTECTED", delDefault.Error?.Code);

        // Custom profile
        var now = _clock.UtcNow;
        var prof = new PersistedProfileRecord("prof-1", "Balanced Test", "Summary", MonitoringPreset.Balanced, false, true, null, false, now, now);
        Assert.True((await profiles.UpsertAsync(prof)).IsSuccess);

        // Parameterized game record with SQL-sensitive quote characters
        var game = new PersistedGameRecord("game-1", "Baldur's Gate 3'; DROP TABLE games;--", "Steam", @"D:\Games\bg3.exe", @"D:\Games", "SteamManifest", "High", "prof-1", false, now, 120, now);
        Assert.True((await games.UpsertAsync(game)).IsSuccess);
        var loadedGame = await games.GetByIdAsync("game-1");
        Assert.NotNull(loadedGame);
        Assert.Equal(game.Title, loadedGame.Title);

        // Action journal unfinished -> restored
        var entry = new PersistedProfileActionJournalRecord("j-1", "prof-1", "PowerPlan", "ActiveScheme", "Balanced", "HighPerf", "SetPowerScheme", "Applied", now, null, null);
        Assert.True((await journal.RecordAsync(entry)).IsSuccess);
        Assert.Single(await journal.GetUnfinishedAsync());
        Assert.True((await journal.MarkRestoredAsync("j-1", now.AddMinutes(5))).IsSuccess);
        Assert.Empty(await journal.GetUnfinishedAsync());

        // Session + batched snapshots + cascade delete
        var session = new PersistedGamingSessionRecord("sess-1", "game-1", game.Title, "prof-1", now.AddHours(-1), now, "CleanExit", 25.5, 45.2, 61.0, null, null, null);
        Assert.True((await sessions.UpsertSessionAsync(session)).IsSuccess);
        var batch = new[]
        {
            new PersistedPerformanceSnapshotRecord(0, "sess-1", now.AddMinutes(-30), 24.0, 44.0, 12.1, 48.0, 56.0, null),
            new PersistedPerformanceSnapshotRecord(0, "sess-1", now.AddMinutes(-20), 27.0, 46.5, 12.3, 50.0, 58.0, null),
        };
        var batchRes = await sessions.AppendSnapshotsBatchAsync("sess-1", batch);
        Assert.True(batchRes.IsSuccess);
        Assert.Equal(2, batchRes.Value);
        Assert.Equal(2, (await sessions.GetSnapshotsForSessionAsync("sess-1")).Count);

        // Diagnostic report & integration preference
        Assert.True((await reports.SaveAsync(new PersistedDiagnosticReportRecord("rep-1", "Quick", now, DiagnosticSeverity.Healthy, 0, "Clean", "{}"))).IsSuccess);
        Assert.True((await integrations.UpsertAsync(new PersistedIntegrationPreferenceRecord("openrgb", false, "localhost:6742", false, now))).IsSuccess);

        Assert.Single(await reports.GetRecentAsync());
        Assert.Single(await integrations.GetAllAsync());

        // Cascade delete on session removes its snapshots
        Assert.True((await sessions.DeleteSessionAsync("sess-1")).IsSuccess);
        Assert.Empty(await sessions.GetSnapshotsForSessionAsync("sess-1"));
    }

    [Fact]
    public async Task ConfigurationTransfer_ValidatesSchemaRejectsUnknownFieldsAndProtectsPaths()
    {
        using var db = CreateDb();
        await db.InitializeAsync();
        var store = new SqliteSettingsStore(db, _clock, NullLogger<SqliteSettingsStore>.Instance);
        var transfer = new ConfigurationTransferService(store, _paths, _clock);

        var custom = new AppOptions { MonitoringPreset = MonitoringPreset.Detailed, PollingIntervalMs = 500, DataRetentionDays = 60 };
        await store.SaveAsync(custom);

        var export = await transfer.ExportToFileAsync("settings-v1.json");
        Assert.True(export.IsSuccess);

        // Reset to defaults then import exported file
        await store.SaveAsync(new AppOptions());
        var import = await transfer.ImportFromFileAsync(export.Value!);
        Assert.True(import.IsSuccess);
        Assert.Equal(MonitoringPreset.Detailed, import.Value!.MonitoringPreset);
        Assert.Equal(60, import.Value.DataRetentionDays);

        // Reject path traversal on export
        var badPath = await transfer.ExportToFileAsync(@"..\..\escape.json");
        Assert.True(badPath.IsFailure);
        Assert.Equal("PATH_TRAVERSAL_BLOCKED", badPath.Error?.Code);

        // Reject unrecognized/executable fields in JSON
        const string maliciousJson = """
            {
              "schemaVersion": 1,
              "product": "T-Rex GamePilot",
              "exportedUtc": "2026-12-19T00:00:00Z",
              "options": { "pollingIntervalMs": 1000 },
              "executeCommand": "powershell.exe -enc ..."
            }
            """;
        var rejectedUnknown = transfer.DeserializeAndValidateOptions(maliciousJson);
        Assert.True(rejectedUnknown.IsFailure);
        Assert.Equal("CONFIG_INVALID_JSON", rejectedUnknown.Error?.Code);

        // Reject unsupported schema version
        const string futureSchemaJson = """
            {
              "schemaVersion": 99,
              "product": "T-Rex GamePilot",
              "exportedUtc": "2026-12-19T00:00:00Z",
              "options": { "pollingIntervalMs": 1000 }
            }
            """;
        var rejectedSchema = transfer.DeserializeAndValidateOptions(futureSchemaJson);
        Assert.True(rejectedSchema.IsFailure);
        Assert.Equal("CONFIG_UNSUPPORTED_SCHEMA", rejectedSchema.Error?.Code);

        // Reject telemetry upload enabled
        const string telemetryJson = """
            {
              "schemaVersion": 1,
              "product": "T-Rex GamePilot",
              "exportedUtc": "2026-12-19T00:00:00Z",
              "options": { "enableTelemetryUpload": true }
            }
            """;
        var rejectedPrivacy = transfer.DeserializeAndValidateOptions(telemetryJson);
        Assert.True(rejectedPrivacy.IsFailure);
        Assert.Equal("CONFIG_PRIVACY_POLICY_VIOLATION", rejectedPrivacy.Error?.Code);
    }

    [Fact]
    public async Task RetentionPruningBackupAndFullDeletion_WorkCleanly()
    {
        using var db = CreateDb();
        await db.InitializeAsync();

        var sessions = new SqliteGamingSessionRepository(db);
        var reports = new SqliteDiagnosticReportRepository(db);
        var journal = new SqliteProfileActionJournalRepository(db);

        var now = _clock.UtcNow;
        var oldTime = now.AddDays(-60);
        var recentTime = now.AddDays(-1);

        await sessions.UpsertSessionAsync(new PersistedGamingSessionRecord("s-old", null, "Old Game", "global-default", oldTime, oldTime.AddHours(1), "Clean", 20, 40, 55, null, null, null));
        await sessions.AppendSnapshotsBatchAsync("s-old", [new PersistedPerformanceSnapshotRecord(0, "s-old", oldTime.AddMinutes(5), 20, 40, 10, 50, 55, null)]);
        await sessions.UpsertSessionAsync(new PersistedGamingSessionRecord("s-new", null, "Recent Game", "global-default", recentTime, recentTime.AddHours(1), "Clean", 22, 42, 58, null, null, null));

        await reports.SaveAsync(new PersistedDiagnosticReportRecord("r-old", "Full", oldTime, DiagnosticSeverity.Healthy, 0, "Old", "{}"));
        await reports.SaveAsync(new PersistedDiagnosticReportRecord("r-new", "Full", recentTime, DiagnosticSeverity.Healthy, 0, "Recent", "{}"));

        // Completed old journal gets pruned; unfinished old journal MUST stay for crash recovery!
        await journal.RecordAsync(new PersistedProfileActionJournalRecord("j-old-done", "global-default", "PowerPlan", "Scheme", "Bal", "High", "Win32", "Restored", oldTime, oldTime.AddHours(1), null));
        await journal.RecordAsync(new PersistedProfileActionJournalRecord("j-old-open", "global-default", "PowerPlan", "Scheme", "Bal", "High", "Win32", "Applied", oldTime, null, null));

        var backup = await db.CreateBackupAsync();
        Assert.True(backup.IsSuccess);
        Assert.True(File.Exists(backup.Value));

        var prune = await db.PruneExpiredDataAsync(30);
        Assert.True(prune.IsSuccess);
        Assert.Equal(1, prune.Value!.PrunedSessions);
        Assert.Equal(1, prune.Value.PrunedSnapshots);
        Assert.Equal(1, prune.Value.PrunedReports);
        Assert.Equal(1, prune.Value.PrunedJournalEntries);

        Assert.Single(await sessions.GetRecentAsync());
        Assert.Single(await reports.GetRecentAsync());
        Assert.Single(await journal.GetUnfinishedAsync());

        // Full local deletion clears all user tables while preserving global-default
        var deleted = await db.DeleteAllLocalDataAsync();
        Assert.True(deleted.IsSuccess);
        Assert.Empty(await sessions.GetRecentAsync());
        Assert.Empty(await reports.GetRecentAsync());
        Assert.Empty(await journal.GetRecentAsync());

        var health = await db.GetHealthAsync();
        Assert.True(health.IsSuccess);
        Assert.Equal(1, health.Value!.ProfilesCount);
    }

    private SqliteDatabaseService CreateDb(int busyTimeoutMs = 5_000) =>
        new(_paths, _clock, NullLogger<SqliteDatabaseService>.Instance, busyTimeoutMs: busyTimeoutMs);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup of temp directory.
            }
        }
    }
}
