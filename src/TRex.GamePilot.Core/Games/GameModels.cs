namespace TRex.GamePilot.Core.Games;

public enum GameLauncherType
{
    Manual = 0,
    Steam = 1,
    EpicGames = 2,
    Gog = 3,
}

public enum GameDetectionConfidence
{
    High = 0,
    Medium = 1,
    Low = 2,
    Ambiguous = 3,
    ManualConfirmed = 4,
}

public enum DiscoveryIssueSeverity
{
    Information = 0,
    Warning = 1,
    PermissionDenied = 2,
    Error = 3,
}

public enum GameLibrarySortMode
{
    TitleAscending = 0,
    RecentlyPlayed = 1,
    Launcher = 2,
    NeedsReviewFirst = 3,
}

public sealed record GameExecutableMapping(
    string ExecutablePath,
    bool IsPrimary,
    bool IsUserConfirmed,
    string? Label = null);

public sealed record DiscoveryIssue(
    string Source,
    string Path,
    DiscoveryIssueSeverity Severity,
    string Code,
    string Message);

public sealed record GameDiscoveryRequest(
    IReadOnlyList<string> CustomFolders,
    bool IncludeDefaultLocations = true);

public sealed record DiscoveredGameCandidate(
    string CandidateKey,
    string Title,
    GameLauncherType Launcher,
    string? ExternalAppId,
    string InstallDirectory,
    string PrimaryExecutablePath,
    IReadOnlyList<GameExecutableMapping> ExecutableMappings,
    string DetectionSource,
    GameDetectionConfidence Confidence,
    string? LaunchUri = null,
    string? Notes = null,
    bool IsIncompleteInstall = false);

public sealed record GameDiscoveryScanReport(
    DateTimeOffset CompletedUtc,
    IReadOnlyList<DiscoveredGameCandidate> Candidates,
    IReadOnlyList<DiscoveryIssue> Issues,
    int AddedCount = 0,
    int UpdatedCount = 0,
    int DuplicatesResolvedCount = 0);

public sealed record RunningProcessSnapshot(
    int ProcessId,
    int ParentProcessId,
    string ProcessName,
    string? ImagePath,
    bool IsAccessRestricted = false);

public sealed record ActiveGameSessionState(
    string? GameId,
    string? GameTitle,
    int ProcessId,
    string ProcessName,
    string? ExecutablePath,
    GameDetectionConfidence MatchConfidence,
    bool IsAmbiguous,
    IReadOnlyList<string> CandidateGameIds,
    DateTimeOffset StartedUtc,
    string? TransitionNote = null);

public static class GameLauncherDisplay
{
    public static string ToDisplayName(GameLauncherType type) => type switch
    {
        GameLauncherType.Steam => "Steam",
        GameLauncherType.EpicGames => "Epic Games",
        GameLauncherType.Gog => "GOG",
        _ => "Manual",
    };

    public static GameLauncherType FromDisplayName(string? name) => name?.Trim() switch
    {
        "Steam" => GameLauncherType.Steam,
        "Epic Games" or "Epic" => GameLauncherType.EpicGames,
        "GOG" or "GOG Galaxy" => GameLauncherType.Gog,
        _ => GameLauncherType.Manual,
    };

    public static string ToConfidenceLabel(GameDetectionConfidence confidence) => confidence switch
    {
        GameDetectionConfidence.High => "High",
        GameDetectionConfidence.Medium => "Medium",
        GameDetectionConfidence.Low => "Low",
        GameDetectionConfidence.Ambiguous => "Ambiguous",
        GameDetectionConfidence.ManualConfirmed => "Manual Confirmed",
        _ => "Medium",
    };

    public static GameDetectionConfidence ParseConfidence(string? raw) => raw?.Trim() switch
    {
        "High" => GameDetectionConfidence.High,
        "Low" => GameDetectionConfidence.Low,
        "Ambiguous" => GameDetectionConfidence.Ambiguous,
        "Manual Confirmed" or "ManualConfirmed" => GameDetectionConfidence.ManualConfirmed,
        _ => GameDetectionConfidence.Medium,
    };
}
