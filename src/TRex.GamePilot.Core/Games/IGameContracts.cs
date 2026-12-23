using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Core.Games;

/// <summary>
/// Isolated read-only local metadata discovery adapter for a single launcher ecosystem.
/// Never accesses credentials, cloud tokens, or DRM internals.
/// </summary>
public interface IGameDiscoveryAdapter
{
    string AdapterName { get; }

    GameLauncherType LauncherType { get; }

    Task<GameDiscoveryScanReport> DiscoverAsync(
        GameDiscoveryRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Read-only Windows process enumerator using supported metadata APIs only.
/// Never injects into processes, reads protected memory, or terminates processes.
/// </summary>
public interface IProcessEnumerator
{
    IReadOnlyList<RunningProcessSnapshot> EnumerateProcesses();
}

/// <summary>
/// Platform-safe launcher URI delegate (implemented via Windows.System.Launcher in WinUI 3).
/// </summary>
public interface IUriLaunchHandler
{
    Task<OperationResult<bool>> LaunchUriAsync(Uri uri, CancellationToken cancellationToken = default);
}

/// <summary>
/// Safe local game launch hand-off service using validated launcher URIs or verified executable paths.
/// </summary>
public interface IGameLauncherService
{
    Task<OperationResult<bool>> LaunchGameAsync(
        PersistedGameRecord game,
        bool preferLauncherUri = true,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates local game discovery, duplicate resolution, manual additions, executable mappings,
/// ignore toggles, and SQLite library persistence.
/// </summary>
public interface IGameLibraryService
{
    GameDiscoveryScanReport? LastScanReport { get; }

    event EventHandler? LibraryChanged;

    Task<IReadOnlyList<PersistedGameRecord>> GetAllGamesAsync(CancellationToken cancellationToken = default);

    Task<GameDiscoveryScanReport> RefreshLibraryAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> AddManualGameAsync(
        string title,
        string executablePath,
        string? installDirectory = null,
        GameLauncherType launcher = GameLauncherType.Manual,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> AddManualFolderAsync(
        string title,
        string installDirectory,
        GameLauncherType launcher = GameLauncherType.Manual,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> UpdateGameTitleAsync(
        string gameId,
        string newTitle,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> AddExecutableMappingAsync(
        string gameId,
        string executablePath,
        bool makePrimary,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> SetPrimaryExecutableAsync(
        string gameId,
        string executablePath,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> RemoveExecutableMappingAsync(
        string gameId,
        string executablePath,
        CancellationToken cancellationToken = default);

    Task<OperationResult<PersistedGameRecord>> SetIgnoredAsync(
        string gameId,
        bool isIgnored,
        CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> RemoveGameAsync(
        string gameId,
        CancellationToken cancellationToken = default);

    IReadOnlyList<GameExecutableMapping> ParseExecutableMappings(PersistedGameRecord game);
}

/// <summary>
/// Low-overhead Windows process association service tracking active library games,
/// launcher-to-game transitions, child processes, and ambiguous matches.
/// </summary>
public interface IGameProcessMonitorService : IAsyncDisposable
{
    bool IsRunning { get; }

    ActiveGameSessionState? ActiveGame { get; }

    event EventHandler<ActiveGameSessionState?>? ActiveGameChanged;

    event EventHandler<bool>? MonitoringStateChanged;

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    Task<ActiveGameSessionState?> PollOnceAsync(CancellationToken cancellationToken = default);

    Task<OperationResult<bool>> ConfirmAmbiguousAssociationAsync(
        string gameId,
        string? executablePath = null,
        CancellationToken cancellationToken = default);
}
