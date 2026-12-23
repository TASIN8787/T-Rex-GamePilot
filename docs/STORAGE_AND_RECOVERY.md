# Local Storage & Recovery Architecture (Phase 13 Verified — Schema v5)

## Storage Location (Standard-User Per-User App Data)
T-Rex GamePilot stores all local application state under `%LOCALAPPDATA%\TRexGamePilot\` without requiring administrator privileges:

- `data\gamepilot.db` — Primary SQLite database (WAL mode + `-wal` / `-shm` sidecars)
- `data\gamepilot-pre-v<N>-<timestamp>.backup.db` — Automatic online SQLite backup created before upgrading an existing schema
- `data\gamepilot-pre-restore-<timestamp>.backup.db` — Automatic safety backup created prior to restoring a user backup
- `data\gamepilot.db.corrupt-<timestamp>-<id>` — Quarantined original file if corruption is detected on startup (millisecond + unique ID prevents overwrite collisions)
- `logs\gamepilot-YYYY-MM-DD.log` — Bounded daily redacted structured logs (`7-day` retention, `5 MB` per-day byte cap, personal profile paths redacted via `PersonalPathRedactor`)
- `exports\` — Path-validated local configuration exports (`*.json`), redacted diagnostic reports (`*.json`), session CSV exports (`*.csv`), and user-initiated online SQLite backups (`*.db`)

## SQLite Configuration & Low-I/O Rules
Every opened connection applies:
- Native `SQLitePCL.raw.sqlite3_busy_timeout(handle, 5000)` (zero interpolated SQL)
- `PRAGMA journal_mode = WAL;` (applied once per DB lifecycle and explicitly re-applied after corruption recovery or backup restore)
- `PRAGMA synchronous = NORMAL;`
- `PRAGMA foreign_keys = ON;`
- `PRAGMA temp_store = MEMORY;`
- `PRAGMA cache_size = -512;` (512 KB bounded page cache)
- `PRAGMA auto_vacuum = INCREMENTAL;` (fresh databases)

All SQL queries are 100% parameterized, UTC timestamps use ISO-8601 (`O`) format, `SqliteSettingsStore` maintains a thread-safe in-memory `AppOptions` cache (zero per-tick SQLite reads during live monitoring), and performance telemetry persists only batched interval snapshots inside explicit transactions (`AppendSnapshotsBatchAsync`) with bounded retry re-queueing on transient lock errors—never one write per sensor per poll tick.

## Schema & Forward-Only Migrations
Tracked in `schema_migrations(version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_utc TEXT NOT NULL)`:
- **v1 (`InitialSchema`):** `app_settings`, `profiles` (seeds protected `global-default`), `games`, `profile_action_journal`, `gaming_sessions`, `performance_snapshots` (`ON DELETE CASCADE`), `diagnostic_reports`, `integration_preferences`.
- **v2 (`AddQueryIndexes`):** Targeted query indexes on `(session_id, timestamp_utc)`, `(launcher, is_ignored)`, `(state, applied_utc DESC)`, `(started_utc DESC)`, and `(generated_utc DESC)`.
- **v3 (`AddGameLibraryMappingsAndMetadata`):** Adds `external_app_id`, `launch_uri`, `executable_mappings_json`, `discovery_notes`, and `is_user_customized` columns + `(launcher, external_app_id)` index on `games`.
- **v4 (`AddProfileActionRulesAndPreferences`):** Adds `is_enabled`, `tracked_metrics_json`, `notifications_json`, `companion_apps_json`, and `background_rules_json` columns on `profiles`.
- **v5 (`AddNotificationsTable`):** Adds `notifications` table + `(is_dismissed, created_utc DESC)` index for local Notification Centre persistence, cooldown/deduplication history, and retention pruning.

## Failure & Recovery Paths
1. **Corrupted database (`SQLITE_CORRUPT` / `SQLITE_NOTADB` / failed `PRAGMA quick_check`):** Clears pools, moves `.db` + `-wal` / `-shm` to `gamepilot.db.corrupt-<timestamp>-<id>`, resets WAL initialization state so the recreated DB runs in WAL mode, initializes cleanly, and preserves `DatabaseState.RecoveredFromCorruption` across repeated `InitializeAsync()` calls.
2. **Backup & Restore (`CreateBackupAsync` / `RestoreFromBackupAsync`):** Online SQLite backup creates consistent snapshots under `exports\`. `RestoreFromBackupAsync` validates the local path, runs read-only `PRAGMA quick_check` and schema compatibility checks on the candidate backup, creates a pre-restore safety copy of the current DB, atomically swaps the file, re-enables WAL mode, and invalidates cached settings.
3. **Newer schema version (`DB_SCHEMA_TOO_NEW`):** Never drops or overwrites user data; surfaces an actionable fallback notice.
4. **Locked database (`SQLITE_BUSY` / `SQLITE_LOCKED`):** Returns `OperationResult.Failure("DB_LOCKED")` gracefully; `GetHealthAsync` re-probes live state once the lock clears.
5. **Configuration Export / Import:** Strict schema-v1 JSON envelope (`UnmappedMemberHandling.Disallow`, 256 KB limit, `AppOptions.Validate()`, path-traversal checks). Never imports arbitrary executable commands or enables telemetry uploads.
6. **Retention & Deletion:** `PruneExpiredDataAsync` deletes only completed (`ended_utc IS NOT NULL`) expired sessions/snapshots, reports, notifications, and restored journal rows while preserving active sessions and unfinished (`Applied`) recovery entries. `DeleteAllLocalDataAsync` applies `PRAGMA secure_delete = ON;`, runs `PRAGMA wal_checkpoint(TRUNCATE); VACUUM;`, removes historical pre-upgrade/quarantine DB files, and invalidates in-memory settings cache.
