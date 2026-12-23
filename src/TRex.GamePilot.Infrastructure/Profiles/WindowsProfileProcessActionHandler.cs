using System.Diagnostics;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Profiles;
using TRex.GamePilot.Infrastructure.Games;

namespace TRex.GamePilot.Infrastructure.Profiles;

/// <summary>
/// Safe process action handler for profile companion apps and allowlisted background apps.
/// Launches verified local executables with ArgumentList (UseShellExecute = false)
/// and uses only graceful CloseMainWindow (never Process.Kill / TerminateProcess).
/// </summary>
public sealed class WindowsProfileProcessActionHandler : IProfileProcessActionHandler
{
    private readonly IProcessEnumerator _processEnumerator;

    public WindowsProfileProcessActionHandler(IProcessEnumerator processEnumerator)
    {
        _processEnumerator = processEnumerator ?? throw new ArgumentNullException(nameof(processEnumerator));
    }

    public OperationResult<int> LaunchExecutable(string executablePath, string? arguments = null)
    {
        var validation = ProtectedProcessDenylist.ValidateCompanionAppPath(executablePath);
        if (validation.IsFailure)
        {
            return OperationResult.Failure<int>(validation.Error!);
        }

        var fullPath = GamePathAndExecutableHelper.TryNormalizeDirectoryPath(executablePath)!;
        var workingDir = Path.GetDirectoryName(fullPath) ?? string.Empty;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fullPath,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
            };

            if (!string.IsNullOrWhiteSpace(arguments))
            {
                foreach (var token in SplitArgumentsSafely(arguments))
                {
                    psi.ArgumentList.Add(token);
                }
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                return OperationResult.Failure<int>("COMPANION_START_FAILED", $"Windows did not start '{Path.GetFileName(fullPath)}'.");
            }

            return OperationResult.Success(process.Id);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return OperationResult.Failure<int>("COMPANION_START_ERROR", $"Failed to start '{Path.GetFileName(fullPath)}': {ex.Message}");
        }
    }

    public bool IsProcessRunning(int processId, string expectedProcessName)
    {
        if (processId <= 4 || string.IsNullOrWhiteSpace(expectedProcessName))
        {
            return false;
        }

        var expectedNoExt = Path.GetFileNameWithoutExtension(expectedProcessName.Trim());
        var snapshot = _processEnumerator.EnumerateProcesses();
        return snapshot.Any(p =>
            p.ProcessId == processId &&
            Path.GetFileNameWithoutExtension(p.ProcessName).Equals(expectedNoExt, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<(int ProcessId, string ProcessName, string? ImagePath)> FindRunningByProcessName(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName) || ProtectedProcessDenylist.IsProtectedProcessName(processName))
        {
            return [];
        }

        var targetNoExt = Path.GetFileNameWithoutExtension(processName.Trim());
        var matches = new List<(int, string, string?)>();

        foreach (var proc in _processEnumerator.EnumerateProcesses())
        {
            if (ProtectedProcessDenylist.IsProtectedProcessName(proc.ProcessName) ||
                ProtectedProcessDenylist.IsProtectedExecutablePath(proc.ImagePath))
            {
                continue;
            }

            if (Path.GetFileNameWithoutExtension(proc.ProcessName).Equals(targetNoExt, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add((proc.ProcessId, proc.ProcessName, proc.ImagePath));
            }
        }

        return matches;
    }

    public OperationResult<bool> RequestGracefulClose(int processId, string expectedProcessName)
    {
        if (processId <= 4 || ProtectedProcessDenylist.IsProtectedProcessName(expectedProcessName))
        {
            return OperationResult.Failure<bool>(
                "PROCESS_DENYLIST_PROTECTED",
                "Refused to send close request to a protected or invalid process.");
        }

        try
        {
            using var proc = Process.GetProcessById(processId);
            var expectedNoExt = Path.GetFileNameWithoutExtension(expectedProcessName.Trim());
            if (!proc.ProcessName.Equals(expectedNoExt, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Failure<bool>("PROCESS_IDENTITY_CHANGED", "Process PID no longer matches the expected application identity.");
            }

            if (proc.HasExited)
            {
                return OperationResult.Success(true);
            }

            // Strictly polite window close (WM_CLOSE) — NEVER Process.Kill() in MVP!
            var sent = proc.CloseMainWindow();
            return sent
                ? OperationResult.Success(true)
                : OperationResult.Failure<bool>("NO_MAIN_WINDOW", "Application has no top-level window for graceful close; left running safely.");
        }
        catch (ArgumentException)
        {
            // Process already exited cleanly.
            return OperationResult.Success(true);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return OperationResult.Failure<bool>("GRACEFUL_CLOSE_FAILED", $"Graceful close request could not be delivered: {ex.Message}");
        }
    }

    private static List<string> SplitArgumentsSafely(string raw)
    {
        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        foreach (var ch in raw)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return args;
    }
}
