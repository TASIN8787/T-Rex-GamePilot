using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Persistence;

public interface ILocalDatabaseService
{
    DatabaseHealthSnapshot CurrentHealth { get; }

    Task<OperationResult<DatabaseHealthSnapshot>> InitializeAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<DatabaseHealthSnapshot>> GetHealthAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<string>> CreateBackupAsync(string? destinationFilePath = null, CancellationToken cancellationToken = default);

    Task<OperationResult<DatabaseHealthSnapshot>> RestoreFromBackupAsync(string backupFilePath, CancellationToken cancellationToken = default);

    Task<OperationResult<RetentionPruneSummary>> PruneExpiredDataAsync(int retentionDays, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteAllLocalDataAsync(CancellationToken cancellationToken = default);
}

public interface IGameRepository
{
    Task<IReadOnlyList<PersistedGameRecord>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<PersistedGameRecord?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> UpsertAsync(PersistedGameRecord record, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface IProfileRepository
{
    Task<IReadOnlyList<PersistedProfileRecord>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<PersistedProfileRecord?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedProfileRecord>> UpsertAsync(PersistedProfileRecord record, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface IProfileActionJournalRepository
{
    Task<IReadOnlyList<PersistedProfileActionJournalRecord>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedProfileActionJournalRecord>> GetUnfinishedAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedProfileActionJournalRecord>> RecordAsync(PersistedProfileActionJournalRecord entry, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> MarkRestoredAsync(string id, DateTimeOffset restoredUtc, string state = "Restored", string? errorMessage = null, CancellationToken cancellationToken = default);
}

public interface IGamingSessionRepository
{
    Task<IReadOnlyList<PersistedGamingSessionRecord>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<PersistedGamingSessionRecord?> GetByIdAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedGamingSessionRecord>> GetOpenSessionsAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGamingSessionRecord>> UpsertSessionAsync(PersistedGamingSessionRecord session, CancellationToken cancellationToken = default);

    Task<OperationResult<int>> AppendSnapshotsBatchAsync(string sessionId, IReadOnlyList<PersistedPerformanceSnapshotRecord> snapshots, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PersistedPerformanceSnapshotRecord>> GetSnapshotsForSessionAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken = default);
}

public interface IDiagnosticReportRepository
{
    Task<IReadOnlyList<PersistedDiagnosticReportRecord>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedDiagnosticReportRecord>> SaveAsync(PersistedDiagnosticReportRecord report, CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> DeleteAsync(string id, CancellationToken cancellationToken = default);
}

public interface IIntegrationPreferenceRepository
{
    Task<IReadOnlyList<PersistedIntegrationPreferenceRecord>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedIntegrationPreferenceRecord>> UpsertAsync(PersistedIntegrationPreferenceRecord pref, CancellationToken cancellationToken = default);
}

public interface IConfigurationTransferService
{
    string SerializeOptions(AppOptions options);

    OperationResult<AppOptions> DeserializeAndValidateOptions(string json);

    Task<OperationResult<string>> ExportToFileAsync(string relativeOrManagedFileName, CancellationToken cancellationToken = default);

    Task<OperationResult<AppOptions>> ImportFromFileAsync(string filePath, CancellationToken cancellationToken = default);
}
