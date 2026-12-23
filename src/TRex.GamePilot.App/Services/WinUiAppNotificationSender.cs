using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Notifications;

namespace TRex.GamePilot.App.Services;

/// <summary>
/// Optional Windows desktop toast delivery powered by Windows App SDK AppNotificationManager.
/// Explicitly verifies OS support and permission state, degrades gracefully in unpackaged or restricted
/// environments, and never crashes or blocks the in-app Notification Centre.
/// </summary>
public sealed class WinUiAppNotificationSender : IWindowsDesktopNotificationSender, IDisposable
{
    private readonly object _sync = new();
    private bool _attemptedRegistration;
    private bool _registered;
    private string? _registrationError;

    public WindowsNotificationCapability GetCapability()
    {
        EnsureRegistered();

        if (!_registered)
        {
            return new WindowsNotificationCapability(
                IsSupported: false,
                IsPermissionGranted: false,
                StatusMessage: _registrationError ?? "Windows desktop notifications are not available in this session; in-app Notification Centre remains active.");
        }

        try
        {
            var setting = AppNotificationManager.Default.Setting;
            return setting switch
            {
                AppNotificationSetting.Enabled => new WindowsNotificationCapability(
                    IsSupported: true,
                    IsPermissionGranted: true,
                    StatusMessage: "Windows desktop notifications supported and enabled by Windows."),
                AppNotificationSetting.DisabledForApplication => new WindowsNotificationCapability(
                    IsSupported: true,
                    IsPermissionGranted: false,
                    StatusMessage: "Windows desktop notifications are disabled for T-Rex GamePilot in Windows Settings > System > Notifications."),
                AppNotificationSetting.DisabledForUser => new WindowsNotificationCapability(
                    IsSupported: true,
                    IsPermissionGranted: false,
                    StatusMessage: "Windows desktop notifications are disabled for this Windows user account."),
                AppNotificationSetting.DisabledByGroupPolicy => new WindowsNotificationCapability(
                    IsSupported: true,
                    IsPermissionGranted: false,
                    StatusMessage: "Windows desktop notifications are disabled by organization Group Policy."),
                _ => new WindowsNotificationCapability(
                    IsSupported: true,
                    IsPermissionGranted: false,
                    StatusMessage: $"Windows desktop notifications unavailable ({setting}); in-app Notification Centre remains active."),
            };
        }
        catch (Exception ex)
        {
            return new WindowsNotificationCapability(
                IsSupported: false,
                IsPermissionGranted: false,
                StatusMessage: $"Unable to query Windows notification permission ({ex.Message}).");
        }
    }

    public OperationResult<bool> TrySend(NotificationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var cap = GetCapability();
        if (!cap.IsSupported || !cap.IsPermissionGranted)
        {
            return OperationResult.Failure<bool>("WINDOWS_TOAST_UNAVAILABLE", cap.StatusMessage);
        }

        try
        {
            var builder = new AppNotificationBuilder()
                .AddText(record.Title)
                .AddText(record.Message);

            var notification = builder.BuildNotification();
            AppNotificationManager.Default.Show(notification);
            return OperationResult.Success(true);
        }
        catch (Exception ex)
        {
            return OperationResult.Failure<bool>("WINDOWS_TOAST_SEND_FAILED", $"Windows desktop toast could not be displayed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_registered)
            {
                try
                {
                    AppNotificationManager.Default.Unregister();
                }
                catch
                {
                    // Ignore teardown errors on exit.
                }

                _registered = false;
            }
        }
    }

    private void EnsureRegistered()
    {
        lock (_sync)
        {
            if (_attemptedRegistration)
            {
                return;
            }

            _attemptedRegistration = true;
            try
            {
                if (!AppNotificationManager.IsSupported())
                {
                    _registrationError = "AppNotificationManager is not supported on this Windows configuration.";
                    return;
                }

                AppNotificationManager.Default.Register();
                _registered = true;
            }
            catch (Exception ex)
            {
                _registered = false;
                _registrationError = $"Windows desktop notifications unavailable in unpackaged mode ({ex.Message}). In-app Notification Centre remains fully active.";
            }
        }
    }
}
