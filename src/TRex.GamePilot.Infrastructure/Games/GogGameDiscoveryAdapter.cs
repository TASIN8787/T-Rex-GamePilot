using System.Text.Json;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Games;

namespace TRex.GamePilot.Infrastructure.Games;

/// <summary>
/// Read-only local GOG game discovery adapter reading goggame-*.info JSON files
/// and HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\* registry entries.
/// Never accesses GOG credentials or Galaxy account databases.
/// </summary>
public sealed class GogGameDiscoveryAdapter : IGameDiscoveryAdapter
{
    private const long MaxInfoBytes = 524_288;
    private const string GogRegistryRoot = @"SOFTWARE\WOW6432Node\GOG.com\Games";

    private readonly IReadOnlyRegistryLookup _registry;
    private readonly ISystemClock _clock;

    public GogGameDiscoveryAdapter(IReadOnlyRegistryLookup registry, ISystemClock clock)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public string AdapterName => "GOG Local Metadata";

    public GameLauncherType LauncherType => GameLauncherType.Gog;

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
        var seenGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var foldersToScan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawFolder in request.CustomFolders)
        {
            var normalized = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(rawFolder);
            if (normalized is null)
            {
                issues.Add(new DiscoveryIssue(AdapterName, rawFolder, DiscoveryIssueSeverity.Warning, "INVALID_PATH", "Configured GOG folder path is invalid."));
                continue;
            }

            if (!Directory.Exists(normalized))
            {
                issues.Add(new DiscoveryIssue(AdapterName, normalized, DiscoveryIssueSeverity.Warning, "FOLDER_MISSING", "Configured GOG library folder does not exist."));
                continue;
            }

            foldersToScan.Add(normalized);
        }

        if (request.IncludeDefaultLocations)
        {
            ScanGogRegistryEntries(seenGameIds, candidates, issues, cancellationToken);

            var defaultGogDir = @"C:\GOG Games";
            if (Directory.Exists(defaultGogDir))
            {
                foldersToScan.Add(defaultGogDir);
            }
        }

        foreach (var folder in foldersToScan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScanGogFolderForInfoFiles(folder, seenGameIds, candidates, issues, cancellationToken);
        }

        return new GameDiscoveryScanReport(_clock.UtcNow, candidates, issues);
    }

    private void ScanGogRegistryEntries(
        HashSet<string> seenGameIds,
        List<DiscoveredGameCandidate> candidates,
        List<DiscoveryIssue> issues,
        CancellationToken cancellationToken)
    {
        var subKeys = _registry.EnumerateSubKeyNames(RegistryHiveRoot.LocalMachine, GogRegistryRoot);
        foreach (var keyName in subKeys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullSubKey = $@"{GogRegistryRoot}\{keyName}";
            var gameId = _registry.ReadStringValue(RegistryHiveRoot.LocalMachine, fullSubKey, "gameID") ?? keyName;
            var title = _registry.ReadStringValue(RegistryHiveRoot.LocalMachine, fullSubKey, "gameName");
            var installPath = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(
                _registry.ReadStringValue(RegistryHiveRoot.LocalMachine, fullSubKey, "path"));
            var exePath = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(
                _registry.ReadStringValue(RegistryHiveRoot.LocalMachine, fullSubKey, "exe"));

            if (string.IsNullOrWhiteSpace(installPath))
            {
                continue;
            }

            // Prefer goggame-<id>.info inside the install folder when present for complete playTasks.
            var infoFile = Path.Combine(installPath, $"goggame-{gameId}.info");
            if (File.Exists(infoFile))
            {
                TryParseGogInfoFile(infoFile, installPath, seenGameIds, candidates, issues);
                continue;
            }

            if (string.IsNullOrWhiteSpace(title) || !seenGameIds.Add(gameId))
            {
                continue;
            }

            var safePrimary = exePath is not null && GamePathAndExecutableHelper.IsPathInsideDirectory(exePath, installPath)
                ? exePath
                : null;

            var (mappings, confidence, note) = GamePathAndExecutableHelper.ScanInstallDirectoryExecutables(
                installPath,
                title,
                manifestPrimaryExecutable: safePrimary,
                issues: issues,
                sourceLabel: AdapterName);

            var primary = mappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath ?? safePrimary ?? string.Empty;
            candidates.Add(new DiscoveredGameCandidate(
                CandidateKey: $"gog:{gameId}",
                Title: title,
                Launcher: GameLauncherType.Gog,
                ExternalAppId: gameId,
                InstallDirectory: installPath,
                PrimaryExecutablePath: primary,
                ExecutableMappings: mappings,
                DetectionSource: "GOG (Windows Registry)",
                Confidence: confidence,
                LaunchUri: null,
                Notes: note));
        }
    }

    private void ScanGogFolderForInfoFiles(
        string rootFolder,
        HashSet<string> seenGameIds,
        List<DiscoveredGameCandidate> candidates,
        List<DiscoveryIssue> issues,
        CancellationToken cancellationToken)
    {
        var dirsToInspect = new List<string> { rootFolder };
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(rootFolder))
            {
                var attrs = File.GetAttributes(sub);
                if ((attrs & FileAttributes.ReparsePoint) == 0)
                {
                    dirsToInspect.Add(sub);
                }
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, rootFolder, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading GOG folder: {ex.Message}"));
            return;
        }
        catch (IOException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, rootFolder, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Unable to scan GOG folder: {ex.Message}"));
            return;
        }

        foreach (var dir in dirsToInspect)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> infoFiles;
            try
            {
                infoFiles = Directory.EnumerateFiles(dir, "goggame-*.info", SearchOption.TopDirectoryOnly);
            }
            catch (UnauthorizedAccessException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, dir, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading GOG game folder: {ex.Message}"));
                continue;
            }
            catch (IOException ex)
            {
                issues.Add(new DiscoveryIssue(AdapterName, dir, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Unable to inspect GOG game folder: {ex.Message}"));
                continue;
            }

            foreach (var infoPath in infoFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TryParseGogInfoFile(infoPath, dir, seenGameIds, candidates, issues);
            }
        }
    }

    private void TryParseGogInfoFile(
        string infoPath,
        string installDir,
        HashSet<string> seenGameIds,
        List<DiscoveredGameCandidate> candidates,
        List<DiscoveryIssue> issues)
    {
        try
        {
            if (new FileInfo(infoPath).Length > MaxInfoBytes)
            {
                issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.Warning, "MANIFEST_TOO_LARGE", "Skipped oversized GOG .info manifest."));
                return;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(infoPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.Warning, "MALFORMED_INFO", "GOG .info root is not a JSON object."));
                return;
            }

            var gameId = GetJsonStringOrNumber(root, "gameId");
            var rootGameId = GetJsonStringOrNumber(root, "rootGameId");
            var title = GetJsonStringOrNumber(root, "name");

            string? primaryTaskExe = null;
            var secondaryTaskExes = new List<string>();

            if (root.TryGetProperty("playTasks", out var playTasks) && playTasks.ValueKind == JsonValueKind.Array)
            {
                foreach (var task in playTasks.EnumerateArray())
                {
                    if (task.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var taskType = GetJsonStringOrNumber(task, "type");
                    if (!string.Equals(taskType, "FileTask", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relPath = GetJsonStringOrNumber(task, "path");
                    if (string.IsNullOrWhiteSpace(relPath))
                    {
                        continue;
                    }

                    var resolved = GamePathAndExecutableHelper.TryResolveContainedPath(installDir, relPath);
                    if (resolved is null)
                    {
                        issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.Warning, "PATH_TRAVERSAL_BLOCKED", $"Rejected unsafe GOG playTask path '{relPath}' in '{Path.GetFileName(infoPath)}'."));
                        continue;
                    }

                    var isPrimary = task.TryGetProperty("isPrimary", out var primaryEl) && primaryEl.ValueKind == JsonValueKind.True;
                    if (isPrimary && primaryTaskExe is null)
                    {
                        primaryTaskExe = resolved;
                    }
                    else
                    {
                        secondaryTaskExes.Add(resolved);
                    }
                }
            }

            // Skip DLC metadata descriptors that have no FileTask entries and belong to another rootGameId.
            if (!string.IsNullOrWhiteSpace(rootGameId) &&
                !string.IsNullOrWhiteSpace(gameId) &&
                !string.Equals(gameId, rootGameId, StringComparison.OrdinalIgnoreCase) &&
                primaryTaskExe is null &&
                secondaryTaskExes.Count == 0)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(title))
            {
                issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.Warning, "INCOMPLETE_INFO", $"GOG manifest '{Path.GetFileName(infoPath)}' is missing gameId or name."));
                return;
            }

            if (!seenGameIds.Add(gameId))
            {
                return;
            }

            var (mappings, confidence, note) = GamePathAndExecutableHelper.ScanInstallDirectoryExecutables(
                installDir,
                title,
                manifestPrimaryExecutable: primaryTaskExe,
                manifestSecondaryExecutables: secondaryTaskExes,
                issues: issues,
                sourceLabel: AdapterName);

            var primary = mappings.FirstOrDefault(m => m.IsPrimary)?.ExecutablePath
                ?? primaryTaskExe
                ?? string.Empty;

            candidates.Add(new DiscoveredGameCandidate(
                CandidateKey: $"gog:{gameId}",
                Title: title,
                Launcher: GameLauncherType.Gog,
                ExternalAppId: gameId,
                InstallDirectory: installDir,
                PrimaryExecutablePath: primary,
                ExecutableMappings: mappings,
                DetectionSource: $"GOG ({Path.GetFileName(infoPath)})",
                Confidence: confidence,
                LaunchUri: null,
                Notes: note));
        }
        catch (JsonException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.Warning, "MALFORMED_JSON", $"Malformed GOG manifest '{Path.GetFileName(infoPath)}': {ex.Message}"));
        }
        catch (UnauthorizedAccessException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.PermissionDenied, "ACCESS_DENIED", $"Permission denied reading GOG manifest: {ex.Message}"));
        }
        catch (IOException ex)
        {
            issues.Add(new DiscoveryIssue(AdapterName, infoPath, DiscoveryIssueSeverity.Warning, "IO_ERROR", $"Failed to read GOG manifest: {ex.Message}"));
        }
    }

    private static string? GetJsonStringOrNumber(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString()?.Trim(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null,
        };
    }
}
