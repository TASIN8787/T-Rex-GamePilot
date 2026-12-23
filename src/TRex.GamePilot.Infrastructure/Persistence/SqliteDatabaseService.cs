using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Persistence;

public sealed record SqliteMigration(int Version, string Name, string Sql);

internal static partial class DbLog
{
    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "SQLite database initialized at {Path} (schema v{Version}).")]
    public static partial void DatabaseReady(ILogger logger, string path, int version);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning, Message = "SQLite corruption detected at {Path}; quarantined to {BackupPath} and reinitialized cleanly.")]
    public static partial void DatabaseRecovered(ILogger logger, string path, string backupPath);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "SQLite database locked or busy at {Path}: {Reason}")]
    public static partial void DatabaseLocked(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Error, Message = "SQLite operation failed at {Path}.")]
    public static partial void DatabaseFailed(ILogger logger, string path, Exception exception);

    [LoggerMessage(EventId = 2005, Level = LogLevel.Information, Message = "Applied SQLite migration v{Version} ({Name}).")]
    public static partial void MigrationApplied(ILogger logger, int version, string name);
}

public sealed class SqliteDatabaseService : ILocalDatabaseService, IDisposable
{
    public const int LatestSchemaVersion = 5;

    private static readonly IReadOnlyList<SqliteMigration> DefaultMigrations =
    [
        new(
            1,
            "InitialSchema",
            """
            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY NOT NULL,
                value_json TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS profiles (
                id TEXT PRIMARY KEY NOT NULL,
                name TEXT NOT NULL,
                summary TEXT NOT NULL,
                sampling_preset INTEGER NOT NULL,
                is_default INTEGER NOT NULL DEFAULT 0,
                auto_record_session INTEGER NOT NULL DEFAULT 0,
                target_power_plan_guid TEXT NULL,
                power_plan_approved INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS games (
                id TEXT PRIMARY KEY NOT NULL,
                title TEXT NOT NULL,
                launcher TEXT NOT NULL,
                executable_path TEXT NOT NULL,
                install_directory TEXT NOT NULL,
                detection_source TEXT NOT NULL,
                detection_confidence TEXT NOT NULL,
                assigned_profile_id TEXT NULL REFERENCES profiles(id) ON DELETE SET NULL,
                is_ignored INTEGER NOT NULL DEFAULT 0,
                last_played_utc TEXT NULL,
                total_playtime_minutes INTEGER NOT NULL DEFAULT 0,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS profile_action_journal (
                id TEXT PRIMARY KEY NOT NULL,
                profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                action_type TEXT NOT NULL,
                target_key TEXT NOT NULL,
                original_value TEXT NOT NULL,
                applied_value TEXT NOT NULL,
                recovery_method TEXT NOT NULL,
                state TEXT NOT NULL,
                applied_utc TEXT NOT NULL,
                restored_utc TEXT NULL,
                error_message TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS gaming_sessions (
                id TEXT PRIMARY KEY NOT NULL,
                game_id TEXT NULL REFERENCES games(id) ON DELETE SET NULL,
                game_title TEXT NOT NULL,
                profile_id TEXT NULL REFERENCES profiles(id) ON DELETE SET NULL,
                started_utc TEXT NOT NULL,
                ended_utc TEXT NULL,
                exit_reason TEXT NOT NULL,
                avg_cpu_percent REAL NULL,
                avg_gpu_percent REAL NULL,
                max_temp_celsius REAL NULL,
                avg_fps REAL NULL,
                one_percent_low_fps REAL NULL,
                metrics_provider TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS performance_snapshots (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL REFERENCES gaming_sessions(id) ON DELETE CASCADE,
                timestamp_utc TEXT NOT NULL,
                cpu_percent REAL NULL,
                gpu_percent REAL NULL,
                memory_used_gb REAL NULL,
                cpu_temp_celsius REAL NULL,
                gpu_temp_celsius REAL NULL,
                fps REAL NULL
            );

            CREATE TABLE IF NOT EXISTS diagnostic_reports (
                id TEXT PRIMARY KEY NOT NULL,
                scan_type TEXT NOT NULL,
                generated_utc TEXT NOT NULL,
                highest_severity INTEGER NOT NULL,
                findings_count INTEGER NOT NULL,
                summary TEXT NOT NULL,
                redacted_payload_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS integration_preferences (
                integration_id TEXT PRIMARY KEY NOT NULL,
                is_enabled INTEGER NOT NULL DEFAULT 0,
                endpoint_address TEXT NULL,
                auto_connect INTEGER NOT NULL DEFAULT 0,
                updated_utc TEXT NOT NULL
            );

            INSERT OR IGNORE INTO profiles (
                id, name, summary, sampling_preset, is_default, auto_record_session,
                target_power_plan_guid, power_plan_approved, created_utc, updated_utc
            ) VALUES (
                'global-default',
                'Global Default Profile',
                'Baseline local-first low-resource defaults (2.0s sampling preset, zero system overrides).',
                0, 1, 0, NULL, 0,
                '2026-01-01T00:00:00.0000000+00:00',
                '2026-01-01T00:00:00.0000000+00:00'
            );
            """),
        new(
            2,
            "AddQueryIndexes",
            """
            CREATE INDEX IF NOT EXISTS idx_perf_snapshots_session_ts
                ON performance_snapshots (session_id, timestamp_utc);

            CREATE INDEX IF NOT EXISTS idx_games_launcher_ignored
                ON games (launcher, is_ignored);

            CREATE INDEX IF NOT EXISTS idx_journal_state_applied
                ON profile_action_journal (state, applied_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_sessions_started
                ON gaming_sessions (started_utc DESC);

            CREATE INDEX IF NOT EXISTS idx_reports_generated
                ON diagnostic_reports (generated_utc DESC);
            """),
        new(
            3,
            "AddGameLibraryMappingsAndMetadata",
            """
            ALTER TABLE games ADD COLUMN external_app_id TEXT NULL;
            ALTER TABLE games ADD COLUMN launch_uri TEXT NULL;
            ALTER TABLE games ADD COLUMN executable_mappings_json TEXT NOT NULL DEFAULT '[]';
            ALTER TABLE games ADD COLUMN discovery_notes TEXT NULL;
            ALTER TABLE games ADD COLUMN is_user_customized INTEGER NOT NULL DEFAULT 0;

            CREATE INDEX IF NOT EXISTS idx_games_launcher_external_id
                ON games (launcher, external_app_id);
            """),
        new(
            4,
            "AddProfileActionRulesAndPreferences",
            """
            ALTER TABLE profiles ADD COLUMN is_enabled INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE profiles ADD COLUMN tracked_metrics_json TEXT NOT NULL DEFAULT '["CPU","GPU","Memory","Storage","Temperatures"]';
            ALTER TABLE profiles ADD COLUMN notifications_json TEXT NOT NULL DEFAULT '{"thermalAlerts":true,"memoryPressureAlerts":true,"suppressNonCriticalDuringGame":false}';
            ALTER TABLE profiles ADD COLUMN companion_apps_json TEXT NOT NULL DEFAULT '[]';
            ALTER TABLE profiles ADD COLUMN background_rules_json TEXT NOT NULL DEFAULT '[]';
            """),
        new(
            5,
            "AddNotificationsTable",
            """
            CREATE TABLE IF NOT EXISTS notifications (
                id TEXT PRIMARY KEY NOT NULL,
                category INTEGER NOT NULL,
                severity INTEGER NOT NULL,
                title TEXT NOT NULL,
                message TEXT NOT NULL,
                dedup_key TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                is_read INTEGER NOT NULL DEFAULT 0,
                is_dismissed INTEGER NOT NULL DEFAULT 0,
                action_route INTEGER NULL,
                action_label TEXT NULL,
                delivered_to_windows INTEGER NOT NULL DEFAULT 0
            );

            CREATE INDEX IF NOT EXISTS idx_notifications_created
                ON notifications (is_dismissed, created_utc DESC);
            """),
    ];

    private readonly IAppPaths _paths;
    private readonly ISystemClock _clock;
    private readonly ILogger<SqliteDatabaseService> _logger;
    private readonly IReadOnlyList<SqliteMigration> _migrations;
    private readonly int _busyTimeoutMs;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private volatile bool _walModeConfigured;
    private volatile bool _initialized;

    public event EventHandler? DatabaseMutatedExternally;

    public SqliteDatabaseService(
        IAppPaths paths,
        ISystemClock clock,
        ILogger<SqliteDatabaseService> logger,
        IReadOnlyList<SqliteMigration>? customMigrations = null,
        int busyTimeoutMs = 5_000)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _migrations = customMigrations ?? DefaultMigrations;
        _busyTimeoutMs = Math.Clamp(busyTimeoutMs, 100, 30_000);

        CurrentHealth = new DatabaseHealthSnapshot(
            DatabaseState.Uninitialized,
            0,
            _paths.DatabaseFilePath,
            0,
            "Database has not been initialized yet.");
    }

    public DatabaseHealthSnapshot CurrentHealth { get; private set; }

    public int SupportedSchemaVersion => _migrations.Count == 0 ? 0 : _migrations[^1].Version;

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (!_initialized && _initGate.CurrentCount == 0)
        {
            // Wait for any in-flight initialization/migration/quarantine to finish before opening.
            await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            _initGate.Release();
        }

        return await OpenConnectionCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenConnectionCoreAsync(CancellationToken cancellationToken)
    {
        if (!_walModeConfigured)
        {
            _paths.EnsureDirectoriesExist();
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabaseFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            DefaultTimeout = Math.Max(1, _busyTimeoutMs / 1000),
            Pooling = true,
        };

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ApplyConnectionPragmasAsync(connection, configureJournalMode: !_walModeConfigured, cancellationToken).ConfigureAwait(false);
            _walModeConfigured = true;
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<OperationResult<DatabaseHealthSnapshot>> InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized && CurrentHealth.State is DatabaseState.Ready or DatabaseState.RecoveredFromCorruption)
        {
            return OperationResult.Success(CurrentHealth);
        }

        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized && CurrentHealth.State is DatabaseState.Ready or DatabaseState.RecoveredFromCorruption)
            {
                return OperationResult.Success(CurrentHealth);
            }

            _paths.EnsureDirectoriesExist();
            var result = await InitializeCoreAsync(allowCorruptionRecovery: true, quarantinedPath: null, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _initialized = true;
            }

            return result;
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<OperationResult<DatabaseHealthSnapshot>> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentHealth.State == DatabaseState.SchemaTooNew)
        {
            return OperationResult.Success(CurrentHealth);
        }

        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var health = await BuildHealthSnapshotAsync(
                connection,
                CurrentHealth.State == DatabaseState.RecoveredFromCorruption
                    ? DatabaseState.RecoveredFromCorruption
                    : DatabaseState.Ready,
                CurrentHealth.State is DatabaseState.Locked or DatabaseState.Error
                    ? $"SQLite WAL ready (schema v{SupportedSchemaVersion})."
                    : CurrentHealth.Message,
                CurrentHealth.QuarantinedBackupPath,
                cancellationToken).ConfigureAwait(false);

            CurrentHealth = health;
            return OperationResult.Success(health);
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            DbLog.DatabaseLocked(_logger, _paths.DatabaseFilePath, ex.Message);
            CurrentHealth = CurrentHealth with { State = DatabaseState.Locked, Message = "Database is temporarily locked by another operation." };
            return OperationResult.Failure<DatabaseHealthSnapshot>("DB_LOCKED", CurrentHealth.Message, ex.Message);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            DbLog.DatabaseFailed(_logger, _paths.DatabaseFilePath, ex);
            return OperationResult.Failure<DatabaseHealthSnapshot>("DB_HEALTH_ERROR", "Unable to inspect local database health.", ex.Message);
        }
    }

    public async Task<OperationResult<string>> CreateBackupAsync(string? destinationFilePath = null, CancellationToken cancellationToken = default)
    {
        try
        {
            _paths.EnsureDirectoriesExist();
            string targetPath;
            if (string.IsNullOrWhiteSpace(destinationFilePath))
            {
                var stamp = _clock.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var safe = _paths.ResolveSafeSubPath(_paths.ExportsDirectory, $"gamepilot-backup-{stamp}.db");
                if (safe.IsFailure)
                {
                    return safe;
                }

                targetPath = safe.Value!;
            }
            else
            {
                var safe = _paths.ResolveSafeSubPath(_paths.ExportsDirectory, destinationFilePath);
                if (safe.IsFailure)
                {
                    return safe;
                }

                targetPath = safe.Value!;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            await BackupDatabaseOnlineAsync(targetPath, cancellationToken).ConfigureAwait(false);
            return OperationResult.Success(targetPath);
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            DbLog.DatabaseLocked(_logger, _paths.DatabaseFilePath, ex.Message);
            return OperationResult.Failure<string>("DB_LOCKED", "Database is currently locked; backup could not complete.", ex.Message);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            DbLog.DatabaseFailed(_logger, _paths.DatabaseFilePath, ex);
            return OperationResult.Failure<string>("DB_BACKUP_FAILED", "Failed to create SQLite online backup.", ex.Message);
        }
    }

    public async Task<OperationResult<DatabaseHealthSnapshot>> RestoreFromBackupAsync(
        string backupFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath) ||
            !Storage.LocalFileSecurityHelper.IsSafeLocalFilePath(backupFilePath, requireFixedDrive: false) ||
            !File.Exists(backupFilePath))
        {
            return OperationResult.Failure<DatabaseHealthSnapshot>(
                "DB_BACKUP_INVALID",
                "Backup file path is missing, invalid, or points to an unsupported location.");
        }

        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fullBackupPath = Path.GetFullPath(backupFilePath.Trim());

            // 1. Verify the candidate backup file passes SQLite integrity check & supported schema version before touching live DB.
            var inspectBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = fullBackupPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };

            await using (var inspectConn = new SqliteConnection(inspectBuilder.ToString()))
            {
                await inspectConn.OpenAsync(cancellationToken).ConfigureAwait(false);
                var ok = await RunQuickIntegrityCheckAsync(inspectConn, cancellationToken).ConfigureAwait(false);
                if (!ok)
                {
                    return OperationResult.Failure<DatabaseHealthSnapshot>(
                        "DB_BACKUP_CORRUPT",
                        "Selected backup file failed SQLite integrity verification; live database was not altered.");
                }

                var version = await GetCurrentSchemaVersionAsync(inspectConn, cancellationToken).ConfigureAwait(false);
                if (version > SupportedSchemaVersion)
                {
                    return OperationResult.Failure<DatabaseHealthSnapshot>(
                        "DB_BACKUP_SCHEMA_TOO_NEW",
                        $"Backup schema v{version} is newer than supported v{SupportedSchemaVersion}; live database was not altered.");
                }
            }

            // 2. Preserve current DB before overwriting.
            if (File.Exists(_paths.DatabaseFilePath))
            {
                var preRestoreStamp = _clock.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                var safetyPath = Path.Combine(_paths.DataDirectory, $"gamepilot-pre-restore-{preRestoreStamp}.backup.db");
                try
                {
                    await using var currentConn = await OpenConnectionCoreAsync(cancellationToken).ConfigureAwait(false);
                    await BackupConnectionOnlineAsync(currentConn, safetyPath, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort safety copy; continue restore even if live DB was damaged.
                }
            }

            // 3. Clear pooled handles, atomically replace live DB and remove stale WAL/SHM sidecars.
            SqliteConnection.ClearAllPools();
            _walModeConfigured = false;
            _initialized = false;

            var stagingPath = $"{_paths.DatabaseFilePath}.restore-tmp";
            File.Copy(fullBackupPath, stagingPath, overwrite: true);
            File.Move(stagingPath, _paths.DatabaseFilePath, overwrite: true);

            DeleteFileIfExists($"{_paths.DatabaseFilePath}-wal");
            DeleteFileIfExists($"{_paths.DatabaseFilePath}-shm");

            var initRes = await InitializeCoreAsync(allowCorruptionRecovery: false, quarantinedPath: null, cancellationToken).ConfigureAwait(false);
            if (initRes.IsSuccess)
            {
                _initialized = true;
                DatabaseMutatedExternally?.Invoke(this, EventArgs.Empty);
            }

            return initRes;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            DbLog.DatabaseFailed(_logger, backupFilePath, ex);
            return OperationResult.Failure<DatabaseHealthSnapshot>(
                "DB_RESTORE_FAILED",
                $"Failed to restore database backup: {ex.Message}");
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<OperationResult<RetentionPruneSummary>> PruneExpiredDataAsync(int retentionDays, CancellationToken cancellationToken = default)
    {
        if (retentionDays is < Core.Configuration.AppOptions.MinRetentionDays or > Core.Configuration.AppOptions.MaxRetentionDays)
        {
            return OperationResult.Failure<RetentionPruneSummary>(
                "DB_INVALID_RETENTION",
                $"Retention days must be between {Core.Configuration.AppOptions.MinRetentionDays} and {Core.Configuration.AppOptions.MaxRetentionDays}.");
        }

        try
        {
            var cutoffIso = _clock.UtcNow.AddDays(-retentionDays).ToString("O", CultureInfo.InvariantCulture);
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var snapshotsCount = await ExecuteScalarIntAsync(
                connection,
                tx,
                "SELECT COUNT(*) FROM performance_snapshots WHERE session_id IN (SELECT id FROM gaming_sessions WHERE ended_utc IS NOT NULL AND started_utc < $cutoff);",
                ("$cutoff", cutoffIso),
                cancellationToken).ConfigureAwait(false);

            var prunedSessions = await ExecuteNonQueryAsync(
                connection,
                tx,
                "DELETE FROM gaming_sessions WHERE ended_utc IS NOT NULL AND started_utc < $cutoff;",
                ("$cutoff", cutoffIso),
                cancellationToken).ConfigureAwait(false);

            var prunedReports = await ExecuteNonQueryAsync(
                connection,
                tx,
                "DELETE FROM diagnostic_reports WHERE generated_utc < $cutoff;",
                ("$cutoff", cutoffIso),
                cancellationToken).ConfigureAwait(false);

            var prunedJournal = await ExecuteNonQueryAsync(
                connection,
                tx,
                "DELETE FROM profile_action_journal WHERE state != 'Applied' AND applied_utc < $cutoff;",
                ("$cutoff", cutoffIso),
                cancellationToken).ConfigureAwait(false);

            _ = await ExecuteNonQueryAsync(
                connection,
                tx,
                "DELETE FROM notifications WHERE created_utc < $cutoff;",
                ("$cutoff", cutoffIso),
                cancellationToken).ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            await using (var maintainCmd = connection.CreateCommand())
            {
                maintainCmd.CommandText = "PRAGMA incremental_vacuum(64); PRAGMA optimize;";
                await maintainCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return OperationResult.Success(new RetentionPruneSummary(
                prunedSessions,
                snapshotsCount,
                prunedReports,
                prunedJournal));
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            return OperationResult.Failure<RetentionPruneSummary>("DB_LOCKED", "Database is locked; retention cleanup deferred.", ex.Message);
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            DbLog.DatabaseFailed(_logger, _paths.DatabaseFilePath, ex);
            return OperationResult.Failure<RetentionPruneSummary>("DB_PRUNE_FAILED", "Failed to prune expired local data.", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> DeleteAllLocalDataAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            const string clearSql = """
                DELETE FROM performance_snapshots;
                DELETE FROM gaming_sessions;
                DELETE FROM diagnostic_reports;
                DELETE FROM profile_action_journal;
                DELETE FROM notifications;
                DELETE FROM games;
                DELETE FROM integration_preferences;
                DELETE FROM app_settings;
                DELETE FROM profiles WHERE id != 'global-default';
                """;

            await using (var secureCmd = connection.CreateCommand())
            {
                secureCmd.Transaction = tx;
                secureCmd.CommandText = "PRAGMA secure_delete = ON;";
                await secureCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = clearSql;
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            await using (var vacuumCmd = connection.CreateCommand())
            {
                vacuumCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); VACUUM; PRAGMA optimize;";
                await vacuumCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            CleanupAuxiliaryDataFiles();

            CurrentHealth = await BuildHealthSnapshotAsync(
                connection,
                DatabaseState.Ready,
                "All local user data cleared cleanly; default profile retained.",
                null,
                cancellationToken).ConfigureAwait(false);

            DatabaseMutatedExternally?.Invoke(this, EventArgs.Empty);
            return OperationResult.Success(true);
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            return OperationResult.Failure<bool>("DB_LOCKED", "Database is currently locked; local data deletion could not proceed.", ex.Message);
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            DbLog.DatabaseFailed(_logger, _paths.DatabaseFilePath, ex);
            return OperationResult.Failure<bool>("DB_DELETE_FAILED", "Failed to clear local database.", ex.Message);
        }
    }

    private async Task<OperationResult<DatabaseHealthSnapshot>> InitializeCoreAsync(
        bool allowCorruptionRecovery,
        string? quarantinedPath,
        CancellationToken cancellationToken)
    {
        try
        {
            var isFreshFile = !File.Exists(_paths.DatabaseFilePath) || new FileInfo(_paths.DatabaseFilePath).Length == 0;
            await using var connection = await OpenConnectionCoreAsync(cancellationToken).ConfigureAwait(false);

            if (isFreshFile)
            {
                await using var avCmd = connection.CreateCommand();
                avCmd.CommandText = "PRAGMA auto_vacuum = INCREMENTAL;";
                await avCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var integrityOk = await RunQuickIntegrityCheckAsync(connection, cancellationToken).ConfigureAwait(false);
                if (!integrityOk)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                    if (!allowCorruptionRecovery)
                    {
                        CurrentHealth = CurrentHealth with { State = DatabaseState.Error, Message = "Database failed integrity check after recovery attempt." };
                        return OperationResult.Failure<DatabaseHealthSnapshot>("DB_CORRUPT", CurrentHealth.Message);
                    }

                    var quarantined = QuarantineCorruptFiles();
                    _walModeConfigured = false;
                    return await InitializeCoreAsync(allowCorruptionRecovery: false, quarantinedPath: quarantined, cancellationToken).ConfigureAwait(false);
                }
            }

            await EnsureMigrationsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            var currentVersion = await GetCurrentSchemaVersionAsync(connection, cancellationToken).ConfigureAwait(false);

            if (currentVersion > SupportedSchemaVersion)
            {
                var msg = $"Local database schema v{currentVersion} is newer than this version of T-Rex GamePilot (supports up to v{SupportedSchemaVersion}). Update GamePilot or restore a compatible backup; existing data was not altered.";
                CurrentHealth = new DatabaseHealthSnapshot(
                    DatabaseState.SchemaTooNew,
                    currentVersion,
                    _paths.DatabaseFilePath,
                    GetDatabaseFileSizeBytes(),
                    msg);
                return OperationResult.Failure<DatabaseHealthSnapshot>("DB_SCHEMA_TOO_NEW", msg);
            }

            var pending = _migrations
                .Where(m => m.Version > currentVersion)
                .OrderBy(m => m.Version)
                .ToList();

            if (pending.Count > 0 && currentVersion > 0)
            {
                var stamp = _clock.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var preUpgradePath = Path.Combine(_paths.DataDirectory, $"gamepilot-pre-v{pending[^1].Version}-{stamp}.backup.db");
                await BackupConnectionOnlineAsync(connection, preUpgradePath, cancellationToken).ConfigureAwait(false);
            }

            foreach (var migration in pending)
            {
                await ApplyMigrationTransactionallyAsync(connection, migration, cancellationToken).ConfigureAwait(false);
                DbLog.MigrationApplied(_logger, migration.Version, migration.Name);
            }

            var finalState = quarantinedPath is null ? DatabaseState.Ready : DatabaseState.RecoveredFromCorruption;
            var statusMessage = quarantinedPath is null
                ? $"SQLite WAL ready (schema v{SupportedSchemaVersion})."
                : $"Recovered from corrupted database. Original file quarantined at: {quarantinedPath}";

            CurrentHealth = await BuildHealthSnapshotAsync(
                connection,
                finalState,
                statusMessage,
                quarantinedPath,
                cancellationToken).ConfigureAwait(false);

            if (quarantinedPath is not null)
            {
                DbLog.DatabaseRecovered(_logger, _paths.DatabaseFilePath, quarantinedPath);
            }
            else
            {
                DbLog.DatabaseReady(_logger, _paths.DatabaseFilePath, SupportedSchemaVersion);
            }

            return OperationResult.Success(CurrentHealth);
        }
        catch (SqliteException ex) when (allowCorruptionRecovery && IsCorruptionError(ex))
        {
            var quarantined = QuarantineCorruptFiles();
            _walModeConfigured = false;
            return await InitializeCoreAsync(allowCorruptionRecovery: false, quarantinedPath: quarantined, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            DbLog.DatabaseLocked(_logger, _paths.DatabaseFilePath, ex.Message);
            CurrentHealth = new DatabaseHealthSnapshot(
                DatabaseState.Locked,
                0,
                _paths.DatabaseFilePath,
                GetDatabaseFileSizeBytes(),
                "Local database is currently locked by another process. Running in safe fallback mode.");
            return OperationResult.Failure<DatabaseHealthSnapshot>("DB_LOCKED", CurrentHealth.Message, ex.Message);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            DbLog.DatabaseFailed(_logger, _paths.DatabaseFilePath, ex);
            CurrentHealth = new DatabaseHealthSnapshot(
                DatabaseState.Error,
                0,
                _paths.DatabaseFilePath,
                GetDatabaseFileSizeBytes(),
                $"Local database initialization failed: {ex.Message}");
            return OperationResult.Failure<DatabaseHealthSnapshot>("DB_INIT_FAILED", CurrentHealth.Message, ex.Message);
        }
    }

    private async Task ApplyConnectionPragmasAsync(
        SqliteConnection connection,
        bool configureJournalMode,
        CancellationToken cancellationToken)
    {
        // Set exact millisecond busy timeout via native SQLite API (avoids SQL string interpolation completely).
        if (connection.Handle is not null)
        {
            _ = SQLitePCL.raw.sqlite3_busy_timeout(connection.Handle, _busyTimeoutMs);
        }

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = configureJournalMode
            ? """
              PRAGMA foreign_keys = ON;
              PRAGMA journal_mode = WAL;
              PRAGMA synchronous = NORMAL;
              PRAGMA temp_store = MEMORY;
              PRAGMA cache_size = -512;
              """
            : """
              PRAGMA foreign_keys = ON;
              PRAGMA synchronous = NORMAL;
              PRAGMA temp_store = MEMORY;
              PRAGMA cache_size = -512;
              """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> RunQuickIntegrityCheckAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA quick_check;";
        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return string.Equals(result?.ToString(), "ok", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task EnsureMigrationsTableAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY NOT NULL,
                name TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> GetCurrentSchemaVersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private async Task ApplyMigrationTransactionallyAsync(
        SqliteConnection connection,
        SqliteMigration migration,
        CancellationToken cancellationToken)
    {
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var sqlCmd = connection.CreateCommand())
            {
                sqlCmd.Transaction = tx;
                sqlCmd.CommandText = migration.Sql;
                await sqlCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var recCmd = connection.CreateCommand())
            {
                recCmd.Transaction = tx;
                recCmd.CommandText = """
                    INSERT INTO schema_migrations (version, name, applied_utc)
                    VALUES ($version, $name, $appliedUtc);
                    """;
                recCmd.Parameters.AddWithValue("$version", migration.Version);
                recCmd.Parameters.AddWithValue("$name", migration.Name);
                recCmd.Parameters.AddWithValue("$appliedUtc", _clock.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                await recCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task BackupDatabaseOnlineAsync(string destinationPath, CancellationToken cancellationToken)
    {
        await using var source = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await BackupConnectionOnlineAsync(source, destinationPath, cancellationToken).ConfigureAwait(false);
    }

    private static async Task BackupConnectionOnlineAsync(
        SqliteConnection source,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var destBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };

        await using var destination = new SqliteConnection(destBuilder.ToString());
        await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
        source.BackupDatabase(destination);
    }

    private string QuarantineCorruptFiles()
    {
        SqliteConnection.ClearAllPools();
        _walModeConfigured = false;

        var stamp = _clock.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var quarantinedMain = $"{_paths.DatabaseFilePath}.corrupt-{stamp}-{suffix}";

        MoveIfExists(_paths.DatabaseFilePath, quarantinedMain);
        MoveIfExists($"{_paths.DatabaseFilePath}-wal", $"{quarantinedMain}-wal");
        MoveIfExists($"{_paths.DatabaseFilePath}-shm", $"{quarantinedMain}-shm");

        return quarantinedMain;
    }

    private void CleanupAuxiliaryDataFiles()
    {
        try
        {
            if (Directory.Exists(_paths.DataDirectory))
            {
                foreach (var pattern in new[] { "gamepilot-pre-*.backup.db", "gamepilot.db.corrupt-*" })
                {
                    foreach (var file in Directory.EnumerateFiles(_paths.DataDirectory, pattern))
                    {
                        DeleteFileIfExists(file);
                    }
                }
            }
        }
        catch
        {
            // Non-fatal cleanup of historical backup/quarantine files.
        }
    }

    private static void DeleteFileIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore transiently locked auxiliary file.
        }
    }

    private static void MoveIfExists(string source, string destination)
    {
        if (File.Exists(source))
        {
            File.Move(source, destination, overwrite: true);
        }
    }

    private async Task<DatabaseHealthSnapshot> BuildHealthSnapshotAsync(
        SqliteConnection connection,
        DatabaseState state,
        string message,
        string? quarantinedPath,
        CancellationToken cancellationToken)
    {
        var version = await GetCurrentSchemaVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        var games = await CountTableIfExistsAsync(connection, "games", cancellationToken).ConfigureAwait(false);
        var profiles = await CountTableIfExistsAsync(connection, "profiles", cancellationToken).ConfigureAwait(false);
        var sessions = await CountTableIfExistsAsync(connection, "gaming_sessions", cancellationToken).ConfigureAwait(false);
        var snapshots = await CountTableIfExistsAsync(connection, "performance_snapshots", cancellationToken).ConfigureAwait(false);
        var reports = await CountTableIfExistsAsync(connection, "diagnostic_reports", cancellationToken).ConfigureAwait(false);
        var journal = await CountTableIfExistsAsync(connection, "profile_action_journal", cancellationToken).ConfigureAwait(false);

        return new DatabaseHealthSnapshot(
            state,
            version,
            _paths.DatabaseFilePath,
            GetDatabaseFileSizeBytes(),
            message,
            quarantinedPath,
            games,
            profiles,
            sessions,
            snapshots,
            reports,
            journal);
    }

    private static async Task<int> CountTableIfExistsAsync(
        SqliteConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        var exists = await ExecuteScalarIntAsync(
            connection,
            null,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;",
            ("$name", tableName),
            cancellationToken).ConfigureAwait(false);
        if (exists == 0)
        {
            return 0;
        }

        // Safe allowlisted table names only (never external input).
        var sql = tableName switch
        {
            "games" => "SELECT COUNT(*) FROM games;",
            "profiles" => "SELECT COUNT(*) FROM profiles;",
            "gaming_sessions" => "SELECT COUNT(*) FROM gaming_sessions;",
            "performance_snapshots" => "SELECT COUNT(*) FROM performance_snapshots;",
            "diagnostic_reports" => "SELECT COUNT(*) FROM diagnostic_reports;",
            "profile_action_journal" => "SELECT COUNT(*) FROM profile_action_journal;",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName)),
        };

        return await ExecuteScalarIntAsync(connection, null, sql, null, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _initGate.Dispose();
    }

    private long GetDatabaseFileSizeBytes()
    {
        long total = 0;
        foreach (var path in new[] { _paths.DatabaseFilePath, $"{_paths.DatabaseFilePath}-wal", $"{_paths.DatabaseFilePath}-shm" })
        {
            if (File.Exists(path))
            {
                total += new FileInfo(path).Length;
            }
        }

        return total;
    }

    private static async Task<int> ExecuteScalarIntAsync(
        SqliteConnection connection,
        SqliteTransaction? tx,
        string sql,
        (string Name, object Value)? parameter,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        if (parameter is not null)
        {
            cmd.Parameters.AddWithValue(parameter.Value.Name, parameter.Value.Value);
        }

        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static async Task<int> ExecuteNonQueryAsync(
        SqliteConnection connection,
        SqliteTransaction? tx,
        string sql,
        (string Name, object Value)? parameter,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        if (parameter is not null)
        {
            cmd.Parameters.AddWithValue(parameter.Value.Name, parameter.Value.Value);
        }

        return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static bool IsBusyOrLocked(SqliteException ex) => ex.SqliteErrorCode is 5 or 6;

    internal static bool IsCorruptionError(SqliteException ex) => ex.SqliteErrorCode is 11 or 26;
}
