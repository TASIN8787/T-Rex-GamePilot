using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Models;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.App.Views;

public sealed partial class NotificationsPage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly INotificationCenterService _notificationCenter;
    private readonly ISettingsStore _settingsStore;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private readonly List<NotificationEntrySnapshot> _previewItems = [];
    private IReadOnlyList<NotificationRecord> _liveItems = [];
    private string _activeFilter = "all";
    private bool _isActive;

    public NotificationsPage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        INotificationCenterService notificationCenter,
        ISettingsStore settingsStore,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _notificationCenter = notificationCenter ?? throw new ArgumentNullException(nameof(notificationCenter));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        InitializeComponent();
        FilterBar.SetTabs(
        [
            new("all", "All"),
            new("warnings", "Warnings"),
            new("errors", "Errors"),
            new("info", "Information"),
        ], "all");
        FilterBar.SelectionChanged += (_, key) =>
        {
            _activeFilter = key;
            RenderItems();
        };

        if (_dataProvider.IsDesignPreviewMode)
        {
            var snap = _dataProvider.GetNotifications();
            _previewItems.AddRange(snap.Items);
            NotifBanner.Title = snap.Header.ProviderName;
            NotifBanner.Message = snap.Header.Message;
            NotifBanner.Tone = StatusChipTone.Info;
            RenderItems();
        }
        else
        {
            UpdateCapabilityBanner();
        }
    }

    public void OnNavigatedTo()
    {
        if (_dataProvider.IsDesignPreviewMode || _isActive)
        {
            return;
        }

        _isActive = true;
        _notificationCenter.NotificationsChanged += OnNotificationsChanged;
        _ = LoadLiveNotificationsAsync();
    }

    public void OnNavigatedFrom()
    {
        if (!_isActive)
        {
            return;
        }

        _isActive = false;
        _notificationCenter.NotificationsChanged -= OnNotificationsChanged;
    }

    private void OnNotificationsChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isActive)
            {
                _ = LoadLiveNotificationsAsync();
            }
        });
    }

    private async Task LoadLiveNotificationsAsync()
    {
        try
        {
            if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
            {
                await _databaseService.InitializeAsync();
            }

            var options = await _settingsStore.LoadAsync();
            _liveItems = await _notificationCenter.GetNotificationsAsync(200);
            UpdateCapabilityBanner(options);

            var quietText = options.QuietHoursEnabled
                ? $"Quiet hours {options.QuietHoursStartHour:D2}:00–{options.QuietHoursEndHour:D2}:00"
                : "Quiet hours off";
            var dayWord = options.NotificationRetentionDays == 1 ? "day" : "days";
            RetentionCaptionText.Text =
                $"Auto-clears after {options.NotificationRetentionDays} {dayWord}  •  " +
                $"Cooldown: {options.AlertCooldownMinutes} min  •  {quietText}";

            RenderItems();
        }
        catch (Exception ex)
        {
            _toastService.Show("Notification Load Warning", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private void UpdateCapabilityBanner(Core.Configuration.AppOptions? options = null)
    {
        var cap = _notificationCenter.WindowsCapability;
        var desktopOptIn = options?.EnableWindowsDesktopNotifications ?? false;

        if (desktopOptIn && (!cap.IsSupported || !cap.IsPermissionGranted))
        {
            NotifBanner.Visibility = Visibility.Visible;
            NotifBanner.Title = "Windows desktop notifications unavailable";
            NotifBanner.Message = cap.StatusMessage;
            NotifBanner.Tone = StatusChipTone.Warning;
        }
        else
        {
            NotifBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderItems()
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            RenderPreviewItems();
            return;
        }

        var unreadCount = _liveItems.Count(i => !i.IsRead);
        UnreadChip.Text = unreadCount > 0 ? $"{unreadCount} unread" : string.Empty;
        UnreadChip.Tone = StatusChipTone.Info;

        MarkReadButton.IsEnabled = unreadCount > 0;
        ClearAllButton.IsEnabled = _liveItems.Count > 0;

        var filtered = _activeFilter switch
        {
            "warnings" => _liveItems.Where(i => i.Severity == DiagnosticSeverity.Warning).ToList(),
            "errors" => _liveItems.Where(i => i.Severity == DiagnosticSeverity.Critical).ToList(),
            "info" => _liveItems.Where(i => i.Severity is DiagnosticSeverity.Information or DiagnosticSeverity.Healthy).ToList(),
            _ => _liveItems.ToList(),
        };

        NotificationsListHost.Children.Clear();
        if (filtered.Count == 0)
        {
            NotificationsListHost.Children.Add(new EmptyStateView
            {
                IconGlyph = "\uEA8F",
                Title = _liveItems.Count == 0 ? "You're all caught up" : "No notifications in this filter",
                Description = _liveItems.Count == 0
                    ? "Thermal warnings, memory alerts, and profile notices will appear here."
                    : "Switch to All to see notifications from other categories.",
            });
            return;
        }

        foreach (var item in filtered)
        {
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = item.Message,
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var capturedId = item.Id;

            if (item.ActionRoute.HasValue)
            {
                var actionRoute = item.ActionRoute.Value;
                var actionBtn = new Button
                {
                    Content = string.IsNullOrWhiteSpace(item.ActionLabel) ? $"Open {actionRoute}" : item.ActionLabel,
                    Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
                };
                actionBtn.Click += async (_, _) =>
                {
                    await _notificationCenter.MarkReadAsync(capturedId);
                    _navigationService.NavigateTo(actionRoute);
                };
                actions.Children.Add(actionBtn);
            }

            if (!item.IsRead)
            {
                var markReadBtn = new Button
                {
                    Content = "Mark Read",
                    Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
                };
                markReadBtn.Click += async (_, _) =>
                {
                    await _notificationCenter.MarkReadAsync(capturedId);
                    await LoadLiveNotificationsAsync();
                };
                actions.Children.Add(markReadBtn);
            }

            var dismissBtn = new Button
            {
                Content = "Dismiss",
                Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
            };
            dismissBtn.Click += async (_, _) =>
            {
                await _notificationCenter.DismissAsync(capturedId);
                await LoadLiveNotificationsAsync();
            };
            actions.Children.Add(dismissBtn);

            body.Children.Add(actions);

            var localTime = item.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var readLabel = item.IsRead ? "Read" : "Unread";
            var desktopTag = item.DeliveredToWindows ? "  •  Windows Toast Sent" : string.Empty;

            NotificationsListHost.Children.Add(new SurfaceCard
            {
                Title = item.Title,
                Subtitle = $"{item.Category}  •  {localTime}  •  {readLabel}{desktopTag}",
                IconGlyph = GetCategoryGlyph(item.Category),
                HeaderRight = new StatusChip
                {
                    Text = item.Severity.ToString().ToUpperInvariant(),
                    Tone = StatusToneMapper.FromSeverity(item.Severity),
                },
                CardContent = body,
            });
        }
    }

    private void RenderPreviewItems()
    {
        var unreadCount = _previewItems.Count(i => i.IsUnread);
        UnreadChip.Text = $"{unreadCount} UNREAD";
        UnreadChip.Tone = unreadCount > 0 ? StatusChipTone.Info : StatusChipTone.Neutral;
        MarkReadButton.IsEnabled = unreadCount > 0;
        ClearAllButton.IsEnabled = _previewItems.Count > 0;

        NotificationsListHost.Children.Clear();
        foreach (var item in _previewItems)
        {
            NotificationsListHost.Children.Add(new SurfaceCard
            {
                Title = item.Title,
                Subtitle = $"{item.TimestampLabel}{(item.IsUnread ? "  •  Unread" : "  •  Read")}",
                IconGlyph = "\uEA8F",
                HeaderRight = new StatusChip { Text = item.Severity.ToString().ToUpperInvariant(), Tone = StatusToneMapper.FromSeverity(item.Severity) },
                CardContent = new TextBlock { Text = item.Message, Style = (Style)Application.Current.Resources["BodyTextStyle"], TextWrapping = TextWrapping.Wrap },
            });
        }
    }

    private async void OnMarkAllReadClick(object sender, RoutedEventArgs e)
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            for (var i = 0; i < _previewItems.Count; i++)
            {
                _previewItems[i] = _previewItems[i] with { IsUnread = false };
            }

            RenderItems();
            return;
        }

        await _notificationCenter.MarkAllReadAsync();
        await LoadLiveNotificationsAsync();
    }

    private async void OnClearAllClick(object sender, RoutedEventArgs e)
    {
        if (_dataProvider.IsDesignPreviewMode)
        {
            _previewItems.Clear();
            RenderItems();
            return;
        }

        await _notificationCenter.ClearAllAsync();
        await LoadLiveNotificationsAsync();
        _toastService.Show("Notifications Cleared", "All local notification history has been cleared.", DiagnosticSeverity.Healthy);
    }

    private void OnOpenPreferencesClick(object sender, RoutedEventArgs e) =>
        _navigationService.NavigateTo(NavigationRoute.Settings);

    private static string GetCategoryGlyph(NotificationCategory category) => category switch
    {
        NotificationCategory.Thermal => "\uE9CA",
        NotificationCategory.Memory => "\uE964",
        NotificationCategory.Profile => "\uE77B",
        NotificationCategory.Session => "\uE9D9",
        NotificationCategory.Integration => "\uEA86",
        NotificationCategory.Diagnostics => "\uE95E",
        _ => "\uEA8F",
    };
}
