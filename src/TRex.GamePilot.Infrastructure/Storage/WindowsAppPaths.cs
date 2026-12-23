using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;

namespace TRex.GamePilot.Infrastructure.Storage;

public sealed class WindowsAppPaths : IAppPaths
{
    public WindowsAppPaths(string? customRootDirectory = null)
    {
        var baseFolder = string.IsNullOrWhiteSpace(customRootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TRexGamePilot")
            : customRootDirectory;

        RootDirectory = Path.GetFullPath(baseFolder);
        DataDirectory = Path.Combine(RootDirectory, "data");
        LogsDirectory = Path.Combine(RootDirectory, "logs");
        ExportsDirectory = Path.Combine(RootDirectory, "exports");
        DatabaseFilePath = Path.Combine(DataDirectory, "gamepilot.db");
    }

    public string RootDirectory { get; }

    public string DataDirectory { get; }

    public string LogsDirectory { get; }

    public string ExportsDirectory { get; }

    public string DatabaseFilePath { get; }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(ExportsDirectory);
    }

    public OperationResult<string> ResolveSafeSubPath(string allowedRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(allowedRoot))
        {
            return OperationResult.Failure<string>("PATH_INVALID_ROOT", "Allowed root directory cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return OperationResult.Failure<string>("PATH_INVALID_RELATIVE", "Relative path cannot be empty.");
        }

        if (Path.IsPathRooted(relativePath))
        {
            return OperationResult.Failure<string>("PATH_ROOTED_NOT_ALLOWED", "Absolute paths are not permitted for sub-path resolution.");
        }

        try
        {
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));
            var candidate = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));
            var rootWithSeparator = normalizedRoot + Path.DirectorySeparatorChar;

            if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(candidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Failure<string>(
                    "PATH_TRAVERSAL_BLOCKED",
                    "Resolved path escapes the allowed local storage directory.");
            }

            return OperationResult.Success(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return OperationResult.Failure<string>("PATH_INVALID_SYNTAX", "Path contains invalid characters or syntax.", ex.Message);
        }
    }
}
