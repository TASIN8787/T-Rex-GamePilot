using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Core.Abstractions;

public interface IAppPaths
{
    string RootDirectory { get; }

    string DataDirectory { get; }

    string LogsDirectory { get; }

    string ExportsDirectory { get; }

    string DatabaseFilePath { get; }

    void EnsureDirectoriesExist();

    OperationResult<string> ResolveSafeSubPath(string allowedRoot, string relativePath);
}

public interface ISystemClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IAppInfoProvider
{
    string ProductName { get; }

    string VersionDisplay { get; }

    string BuildChannel { get; }
}

public interface ISettingsStore
{
    Task<AppOptions> LoadAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<AppOptions>> SaveAsync(AppOptions options, CancellationToken cancellationToken = default);
}

public interface IUiDispatcher
{
    bool HasThreadAccess { get; }

    bool TryEnqueue(Action action);
}
