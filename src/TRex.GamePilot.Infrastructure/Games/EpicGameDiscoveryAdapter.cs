using System.Text.Json;
using System.Text.RegularExpressions;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Games;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Read-only local Epic Games Launcher discovery adapter parsing ProgramData .item JSON manifests.
/// Never reads Epic account credentials or OAuth tokens.
/// </summary>
public sealed partial class EpicGameDiscoveryAdapter : IGameDiscoveryAdapter
{
    private const long MaxManifestBytes = 524_288;
    private readonly ISystemClock _clock;

    public EpicGameDiscoveryAdapter(ISystemClock clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public string AdapterName => "Epic Games Local Manifests";

    public GameLauncherType LauncherType => GameLauncherType.EpicGames;

    public Task<GameDiscoveryScanReport> DiscoverAsync(
        GameDiscoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => DiscoverCore(request, cancellationToken), cancellationToken);
    }

    private GameDiscoveryScanReport DiscoverCore(GameDiscoveryRequest request, CancellationToken cancellationToken)
    {
        var candidates = new List<DiscoveredGameCandidate>();
        var issues = new List<DiscoveryIssue>();
        var manifestDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawFolder in request.CustomFolders)
        {
            var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(rawFolder);
            if (normalized is null)
            {
                issues.Add(new DiscoveryIssue(AdapterName, rawFolder, DiscoveryIssueSeverity.Warning, "INVALID_PATH", "Configured Epic manifests folder path is invalid."));
                continue;
            }

            if (!Directory.Exists(normalized))
            {
                issues.Add(new DiscoveryIssue(AdapterName, normalized, DiscoveryIssueSeverity.Warning, "FOLDER_MISSING", "Configured Epic manifests folder does not exist."));
                continue;
            }

            manifestDirs.Add(normalized);
        }

        if (request.IncludeDefaultLocations)
        {
            var defaultManifestsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic",
                "EpicGamesLauncher",
                "Data",
                "Manifests");
            if (Directory.Exists(defaultManifestsDir))
            {
                manifestDirs.Add(defaultManifestsDir);
            }
        }

        var seenAppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in manifestDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> itemFiles;
            try
            {
                itemFiles = Directory.EnumerateFiles(dir, "*.item", SearchOption.TopDirectoryOnly);
            }
            catch (UnauthorizedAccessException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, dir, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading Epic manifests folder: {ex.Message}"));
                continue;
            }
            catch (IOException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, dir, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Unable to enumerate Epic manifests folder: {ex.Message}"));
                continue;
            }

            foreach (var itemPath in itemFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TryParseEpicItemManifest(itemPath, seenAppNames, candidates, issues);
            }
        }

        return new GameDiscoveryScanReport(_clock.UtcNow, candidates, issues);
    }

    private void TryParseEpicItemManifest(
        string itemPath,
        HashSet<string> seenAppNames,
        List<DiscoveredGameCandidate> candidates,
        List<DiscoveryIssue> issues)
    {
        try
        {
            if (new FileInfo(itemPath).Length > MaxManifestBytes)
            {
                issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.Warning, "MANIFEST_TOO_LARGE", "Skipped oversized Epic .item manifest."));
                return;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(itemPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.Warning, "MALFORMED_ITEM", "Epic .item manifest root is not a JSON object."));
                return;
            }

            var appName = GetJsonString(root, "AppName")?.Trim();
            var mainGameAppName = GetJsonString(root, "MainGameAppName")?.Trim();
            var displayName = GetJsonString(root, "DisplayName")?.Trim();
            var installLocation = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(GetJsonString(root, "InstallLocation"));
            var launchExecutable = GetJsonString(root, "LaunchExecutable")?.Trim();
            var isIncomplete = GetJsonBool(root, "bIsIncompleteInstall");

            // Skip DLC / add-on packages that belong to another MainGameAppName.
            if (!string.IsNullOrWhiteSpace(mainGameAppName) &&
                !string.IsNullOrWhiteSpace(appName) &&
                !string.Equals(mainGameAppName, appName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var title = !string.IsNullOrWhiteSpace(displayName) ? displayName : appName;
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(installLocation))
            {
                issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.Warning, "INCOMPLETE_ITEM", $"Epic manifest '{Path.GetFileName(itemPath)}' is missing DisplayName/AppName or InstallLocation."));
                return;
            }

            var dedupeKey = !string.IsNullOrWhiteSpace(appName) ? appName : installLocation;
            if (!seenAppNames.Add(dedupeKey))
            {
                return;
            }

            string? resolvedPrimary = null;
            if (!string.IsNullOrWhiteSpace(launchExecutable))
            {
                resolvedPrimary = GamePathAndExecutableHelper.TryResolveContainedPath(installLocation, launchExecutable);
                if (resolvedPrimary is null)
                {
                    issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.Warning, "PATH_TRAVERSAL_BLOCKED", $"Rejected unsafe LaunchExecutable '{launchExecutable}' in '{Path.GetFileName(itemPath)}'."));
                }
            }

            var (mappings, confidence, note) = GamePathAndExecutableHelper.ScanInstallDirectoryExecutables(
                installLocation,
                title,
                manifestPrimaryExecutable: resolvedPrimary,
                issues: issues,
                sourceLabel: AdapterName);

            if (!Directory.Exists(installLocation))
            {
                confidence = GameDetectionConfidence.Low;
                note = "InstallLocation from Epic manifest does not exist on disk.";
            }

            var primaryExe = mappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath
                ?? resolvedPrimary
                ?? string.Empty;

            var launchUri = !string.IsNullOrWhiteSpace(appName) && SafeEpicAppNameRegex().IsMatch(appName)
                ? $"com.epicgames.launcher://apps/{appName}?action=launch&silent=true"
                : null;

            candidates.Add(new DiscoveredGameCandidate(
                CandidateKey: $"epic:{dedupeKey}",
                Title: title,
                Launcher: GameLauncherType.EpicGames,
                ExternalAppId: appName,
                InstallDirectory: installLocation,
                PrimaryExecutablePath: primaryExe,
                ExecutableMappings: mappings,
                DetectionSource: $"Epic Games ({Path.GetFileName(itemPath)})",
                Confidence: confidence,
                LaunchUri: launchUri,
                Notes: note,
                IsIncompleteInstall: isIncomplete));
        }
        catch (JsonException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.Warning, "MALFORMED_JSON", $"Malformed Epic manifest '{Path.GetFileName(itemPath)}': {ex.Message}"));
        }
        catch (UnauthorizedAccessException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading Epic manifest: {ex.Message}"));
        }
        catch (IOException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, itemPath, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Failed to read Epic manifest: {ex.Message}"));
        }
    }

    private static string? GetJsonString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetJsonBool(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.True;

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex SafeEpicAppNameRegex();
}
