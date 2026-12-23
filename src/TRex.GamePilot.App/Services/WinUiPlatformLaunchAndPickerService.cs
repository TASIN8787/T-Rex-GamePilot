using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace TRex.GamePilot.App.Services;

public interface IFilePickerService
{
    void AttachWindowHandle(IntPtr hwnd);

    Task<string?> PickExecutableAsync();

    Task<string?> PickFolderAsync();

    Task<string?> PickCsvSavePathAsync(string suggestedFileName);

    Task<string?> PickJsonSavePathAsync(string suggestedFileName);
}

/// <summary>
/// Safe WinRT FileOpenPicker / FolderPicker bridge for unpackaged WinUI 3 windows.
/// </summary>
public sealed class WinUiFilePickerService : IFilePickerService
{
    private IntPtr _hwnd;

    public void AttachWindowHandle(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    public async Task<string?> PickExecutableAsync()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return null;
        }

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".exe");
        InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickFolderAsync()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return null;
        }

        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, _hwnd);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public async Task<string?> PickCsvSavePathAsync(string suggestedFileName)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return null;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(
                string.IsNullOrWhiteSpace(suggestedFileName) ? "gamepilot-session" : suggestedFileName),
            DefaultFileExtension = ".csv",
        };
        picker.FileTypeChoices.Add("CSV Telemetry Export", [".csv"]);
        InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickJsonSavePathAsync(string suggestedFileName)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return null;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(
                string.IsNullOrWhiteSpace(suggestedFileName) ? "gamepilot-report" : suggestedFileName),
            DefaultFileExtension = ".json",
        };
        picker.FileTypeChoices.Add("JSON Local Report", [".json"]);
        InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }
}

/// <summary>
/// Launches strictly validated launcher protocol URIs (steam://, com.epicgames.launcher://)
/// via Windows.System.Launcher without ProcessStartInfo.UseShellExecute.
/// </summary>
public sealed class WinUiUriLaunchHandler : IUriLaunchHandler
{
    public async Task<OperationResult<bool>> LaunchUriAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var scheme = uri.Scheme;
            if (!string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(scheme, "steam", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(scheme, "com.epicgames.launcher", StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Failure<bool>(
                    "URI_SCHEME_BLOCKED",
                    $"Blocked disallowed URI scheme '{scheme}'. Only HTTPS, Steam, and Epic launcher URIs are permitted.");
            }

            var launched = await Launcher.LaunchUriAsync(uri);
            return launched
                ? OperationResult.Success(true)
                : OperationResult.Failure<bool>("URI_LAUNCH_DECLINED", $"Windows did not launch protocol handler '{uri.Scheme}://'.");
        }
        catch (Exception ex)
        {
            return OperationResult.Failure<bool>("URI_LAUNCH_ERROR", $"Failed to hand off launch URI: {ex.Message}");
        }
    }
}
