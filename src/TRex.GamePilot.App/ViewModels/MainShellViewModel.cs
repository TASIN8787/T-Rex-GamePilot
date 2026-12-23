using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Hardware;

namespace TRex.GamePilot.App.ViewModels;

public sealed partial class NavigationItemViewModel : ObservableObject
{
    public NavigationItemViewModel(NavigationItemDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Descriptor = descriptor;
    }

    public NavigationItemDescriptor Descriptor { get; }

    public NavigationRoute Route => Descriptor.Route;

    public string Title => Descriptor.Title;

    public string Subtitle => Descriptor.Subtitle;

    public string Glyph => Descriptor.Glyph;

    public string AutomationId => Descriptor.AutomationId;

    public string TooltipText => string.IsNullOrWhiteSpace(Descriptor.KeyboardShortcutHint)
        ? Descriptor.Title
        : $"{Descriptor.Title} ({Descriptor.KeyboardShortcutHint})";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial int BadgeCount { get; set; }

    public bool HasBadge => BadgeCount > 0;

    partial void OnBadgeCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasBadge));
    }
}

public sealed partial class MainShellViewModel : ObservableObject, IDisposable
{
    private readonly INavigationCatalog _catalog;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;
    private readonly IAppInfoProvider _appInfo;
    private readonly ISensorPollingService _pollingService;
    private readonly IGameProcessMonitorService _processMonitor;
    private readonly INotificationCenterService _notificationCenter;
    private DispatcherQueue? _dispatcherQueue;
    private int _pendingTelemetryUpdate;
    private bool _disposed;

    public MainShellViewModel(
        INavigationCatalog catalog,
        INavigationService navigationService,
        IToastService toastService,
        IAppInfoProvider appInfo,
        IWorkspacePageDataProvider dataProvider,
        ISensorPollingService pollingService,
        IGameProcessMonitorService processMonitor,
        INotificationCenterService notificationCenter)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _appInfo = appInfo ?? throw new ArgumentNullException(nameof(appInfo));
        _pollingService = pollingService ?? throw new ArgumentNullException(nameof(pollingService));
        _processMonitor = processMonitor ?? throw new ArgumentNullException(nameof(processMonitor));
        _notificationCenter = notificationCenter ?? throw new ArgumentNullException(nameof(notificationCenter));
        ArgumentNullException.ThrowIfNull(dataProvider);

        IsDesignPreviewMode = dataProvider.IsDesignPreviewMode;
        if (IsDesignPreviewMode)
        {
            GlobalStatusText = "DESIGN PREVIEW • DEBUG SAMPLE DATA";
            GlobalStatusTone = StatusChipTone.Info;
            BottomStatusLeft = "DESIGN PREVIEW MODE (DEBUG ONLY)  •  Sample Board Fixtures — Not Live PC Readings";
        }
        else
        {
            _pollingService.SnapshotUpdated += OnHardwareSnapshotUpdated;
            _processMonitor.ActiveGameChanged += OnActiveGameChanged;
            ApplyHardwareStatus(_pollingService.LatestSnapshot);
            ApplyActiveGameStatus(_processMonitor.ActiveGame);
        }

        PrimaryItems = new ObservableCollection<NavigationItemViewModel>(
            _catalog.PrimaryItems.Select(d => new NavigationItemViewModel(d)));
        FooterItems = new ObservableCollection<NavigationItemViewModel>(
            _catalog.FooterItems.Select(d => new NavigationItemViewModel(d)));

        SearchSuggestions = new ObservableCollection<NavigationItemDescriptor>();

        _navigationService.Navigated += OnNavigated;
        _toastService.ToastPublished += OnToastPublished;
        if (!IsDesignPreviewMode)
        {
            _notificationCenter.NotificationsChanged += OnNotificationsChanged;
            ApplyUnreadBadge(_notificationCenter.UnreadCount);
        }

        SyncRouteMetadata(_navigationService.CurrentRoute);
    }

    public event EventHandler? NavBadgesChanged;

    public ObservableCollection<NavigationItemViewModel> PrimaryItems { get; }

    public ObservableCollection<NavigationItemViewModel> FooterItems { get; }

    public ObservableCollection<NavigationItemDescriptor> SearchSuggestions { get; }

    public string ProductName => _appInfo.ProductName;

    public string VersionDisplay => _appInfo.VersionDisplay;

    public bool IsDesignPreviewMode { get; }

    [ObservableProperty]
    public partial NavigationRoute CurrentRoute { get; set; }

    [ObservableProperty]
    public partial string CurrentPageTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CurrentPageSubtitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BreadcrumbText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSidebarCollapsed { get; set; }

    [ObservableProperty]
    public partial string SearchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GlobalStatusText { get; set; } = "Connecting...";

    [ObservableProperty]
    public partial StatusChipTone GlobalStatusTone { get; set; } = StatusChipTone.Neutral;

    [ObservableProperty]
    public partial string BottomStatusLeft { get; set; } = "Starting hardware monitor...";

    [ObservableProperty]
    public partial string BottomStatusRight { get; set; } = "No active game";

    [ObservableProperty]
    public partial ToastNotification? ActiveToast { get; set; }

    public bool HasActiveToast => ActiveToast is not null;

    public string SidebarToggleTooltip => IsSidebarCollapsed
        ? "Expand navigation sidebar (Ctrl+B)"
        : "Collapse navigation sidebar (Ctrl+B)";

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(SidebarToggleTooltip));
    }

    partial void OnActiveToastChanged(ToastNotification? value)
    {
        OnPropertyChanged(nameof(HasActiveToast));
    }

    [RelayCommand]
    private void Navigate(NavigationRoute route)
    {
        _navigationService.NavigateTo(route);
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
    }

    [RelayCommand]
    private void OpenNotifications()
    {
        _navigationService.NavigateTo(NavigationRoute.Notifications);
    }

    [RelayCommand]
    private void DismissToast()
    {
        ActiveToast = null;
    }

    public void UpdateSearchSuggestions(string query)
    {
        SearchQuery = query;
        SearchSuggestions.Clear();

        var trimmed = query.Trim();
        var matches = string.IsNullOrEmpty(trimmed)
            ? _catalog.AllItems.Take(6)
            : _catalog.AllItems.Where(item =>
                item.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                item.Subtitle.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

        foreach (var match in matches)
        {
            SearchSuggestions.Add(match);
        }
    }

    public bool TryExecuteSearch(string query)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        var match = _catalog.AllItems.FirstOrDefault(item =>
            item.Title.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
            item.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            item.Subtitle.Contains(trimmed, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            _toastService.Show(
                "No Matching Section",
                $"No workspace module matched \"{trimmed}\". Search installed games inside Game Library or sensors inside Hardware > Sensor Compatibility.",
                DiagnosticSeverity.Information);
            return false;
        }

        _navigationService.NavigateTo(match.Route);
        return true;
    }

    private void OnNavigated(object? sender, NavigationRoute route)
    {
        SyncRouteMetadata(route);
    }

    private void OnToastPublished(object? sender, ToastNotification notification)
    {
        if (_disposed)
        {
            return;
        }

        var dispatcher = _dispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    ActiveToast = notification;
                }
            });
        }
        else
        {
            ActiveToast = notification;
        }
    }

    private void SyncRouteMetadata(NavigationRoute route)
    {
        var descriptor = _catalog.GetByRoute(route);
        CurrentRoute = route;
        CurrentPageTitle = descriptor.Title;
        CurrentPageSubtitle = descriptor.Subtitle;
        BreadcrumbText = route == NavigationRoute.Overview
            ? "Home / Overview"
            : $"Home / {descriptor.Title}";

        foreach (var item in PrimaryItems)
        {
            item.IsSelected = item.Route == route;
        }

        foreach (var item in FooterItems)
        {
            item.IsSelected = item.Route == route;
        }
    }

    public void AttachDispatcher(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue ?? throw new ArgumentNullException(nameof(dispatcherQueue));
        if (!IsDesignPreviewMode)
        {
            ApplyHardwareStatus(_pollingService.LatestSnapshot);
            ApplyActiveGameStatus(_processMonitor.ActiveGame);
        }
    }

    public void RefreshHardwareStatus()
    {
        if (!IsDesignPreviewMode)
        {
            ApplyHardwareStatus(_pollingService.LatestSnapshot);
            ApplyActiveGameStatus(_processMonitor.ActiveGame);
        }
    }

    private void OnActiveGameChanged(object? sender, ActiveGameSessionState? session)
    {
        if (_disposed || IsDesignPreviewMode)
        {
            return;
        }

        _dispatcherQueue?.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                ApplyActiveGameStatus(session);
            }
        });
    }

    private void ApplyActiveGameStatus(ActiveGameSessionState? session)
    {
        if (session is null)
        {
            BottomStatusRight = "No active game";
        }
        else if (session.IsAmbiguous)
        {
            BottomStatusRight = $"Confirm process: {session.ProcessName}";
        }
        else
        {
            BottomStatusRight = $"Playing: {session.GameTitle}";
        }
    }

    private void OnHardwareSnapshotUpdated(object? sender, HardwarePollSnapshot snapshot)
    {
        if (_disposed || IsDesignPreviewMode)
        {
            return;
        }

        var dispatcher = _dispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _pendingTelemetryUpdate, 1) != 0)
        {
            return;
        }

        if (!dispatcher.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _pendingTelemetryUpdate, 0);
            if (!_disposed)
            {
                ApplyHardwareStatus(_pollingService.LatestSnapshot);
            }
        }))
        {
            Interlocked.Exchange(ref _pendingTelemetryUpdate, 0);
        }
    }

    private void ApplyHardwareStatus(HardwarePollSnapshot snapshot)
    {
        var (validCount, _) = HardwareProjectionService.CountPhysicalReadings(snapshot.Readings);
        var presetLabel = _pollingService.ActivePreset switch
        {
            MonitoringPreset.Balanced => "Balanced 1.0s",
            MonitoringPreset.Detailed => "Detailed 0.5s",
            _ => "Low Resource 2.0s",
        };
        var hasData = snapshot.Readings.Count > 0 || snapshot.Devices.Count > 0;
        var refreshText = hasData
            ? snapshot.CapturedUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : "Not yet refreshed";

        if (snapshot.IsStale)
        {
            GlobalStatusText = $"Stale • {refreshText}";
            GlobalStatusTone = StatusChipTone.Warning;
            BottomStatusLeft = $"{snapshot.ProviderName}  •  {presetLabel}  •  Stale since {refreshText}";
            return;
        }

        if (snapshot.ProviderState == ProviderConnectionState.Error && validCount == 0)
        {
            GlobalStatusText = "Sensor error";
            GlobalStatusTone = StatusChipTone.Critical;
            BottomStatusLeft = $"{snapshot.ProviderName} error  •  {snapshot.ErrorMessage ?? "Check Sensor Compatibility"}";
            return;
        }

        if (!_pollingService.IsRunning && validCount == 0)
        {
            GlobalStatusText = "Paused";
            GlobalStatusTone = StatusChipTone.Neutral;
            BottomStatusLeft = $"{snapshot.ProviderName}  •  Monitoring paused";
            return;
        }

        if (validCount > 0)
        {
            var sensorWord = validCount == 1 ? "sensor" : "sensors";
            GlobalStatusText = _pollingService.IsRunning
                ? $"{validCount} {sensorWord} live"
                : "Paused";
            GlobalStatusTone = _pollingService.IsRunning ? StatusChipTone.Healthy : StatusChipTone.Neutral;
            var mode = _pollingService.IsRunning ? presetLabel : "Paused";
            BottomStatusLeft = $"{snapshot.ProviderName}  •  {mode}  •  Updated {refreshText}";
            return;
        }

        GlobalStatusText = "Connecting...";
        GlobalStatusTone = StatusChipTone.Neutral;
        BottomStatusLeft = $"Connecting to {snapshot.ProviderName} ({presetLabel})...";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _navigationService.Navigated -= OnNavigated;
        _toastService.ToastPublished -= OnToastPublished;
        if (!IsDesignPreviewMode)
        {
            _pollingService.SnapshotUpdated -= OnHardwareSnapshotUpdated;
            _processMonitor.ActiveGameChanged -= OnActiveGameChanged;
            _notificationCenter.NotificationsChanged -= OnNotificationsChanged;
        }
    }

    private void OnNotificationsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var unread = _notificationCenter.UnreadCount;
        var dispatcher = _dispatcherQueue;
        if (dispatcher is not null)
        {
            dispatcher.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    ApplyUnreadBadge(unread);
                }
            });
        }
        else
        {
            ApplyUnreadBadge(unread);
        }
    }

    private void ApplyUnreadBadge(int unread)
    {
        foreach (var item in FooterItems)
        {
            if (item.Route == NavigationRoute.Notifications)
            {
                item.BadgeCount = unread;
                break;
            }
        }

        NavBadgesChanged?.Invoke(this, EventArgs.Empty);
    }
}
