using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.App.ViewModels;
using TRex.GamePilot.App.Views;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Navigation;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace TRex.GamePilot.App;

public sealed partial class MainWindow : Window
{
    private const int DefaultWindowWidth = 1440;
    private const int DefaultWindowHeight = 900;
    private const int MinWindowWidth = 1024;
    private const int MinWindowHeight = 680;
    private const int MaxCachedPages = 3;

    private readonly INavigationService _navigationService;
    private readonly IFilePickerService _filePickerService;
    private readonly IAppDialogService _dialogService;
    private readonly IAppInfoProvider _appInfo;
    private readonly IPageFactory _pageFactory;
    private readonly List<SidebarNavItem> _navControls = [];
    private readonly Dictionary<NavigationRoute, UserControl> _pageCache = [];
    private readonly LinkedList<NavigationRoute> _pageLru = [];
    private readonly UISettings _uiSettings = new();
    private UserControl? _activePage;
    private Storyboard? _activeEntranceStoryboard;
    private bool _hasRenderedInitialPage;
    private bool _reducedMotion;

    public void SetReducedMotion(bool reducedMotion)
    {
        _reducedMotion = reducedMotion;
    }

    public MainWindow(
        MainShellViewModel viewModel,
        INavigationService navigationService,
        IFilePickerService filePickerService,
        IAppDialogService dialogService,
        IAppInfoProvider appInfo,
        IPageFactory pageFactory)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _appInfo = appInfo ?? throw new ArgumentNullException(nameof(appInfo));
        _pageFactory = pageFactory ?? throw new ArgumentNullException(nameof(pageFactory));

        InitializeComponent();
        Title = _appInfo.ProductName;
        DesignPreviewRibbon.Visibility = ViewModel.IsDesignPreviewMode ? Visibility.Visible : Visibility.Collapsed;

        ViewModel.AttachDispatcher(DispatcherQueue);
        _filePickerService.AttachWindowHandle(WindowNative.GetWindowHandle(this));
        ConfigureWindowChrome();
        BuildNavigationRail();

        _dialogService.AttachXamlRoot(() => RootLayout.XamlRoot);
        ViewModel.PropertyChanged += OnShellPropertyChanged;
        ViewModel.NavBadgesChanged += OnNavBadgesChanged;
        _navigationService.Navigated += OnNavigated;

        RenderRoute(_navigationService.CurrentRoute);
        ApplySidebarState();
        SyncNavBadges();
        SyncBottomStatusDot();
    }

    public MainShellViewModel ViewModel { get; }

    public void ApplyLaunchOverrides(
        int? requestedWidth,
        int? requestedHeight,
        NavigationRoute? initialRoute,
        bool collapseSidebar = false,
        string? initialSubTab = null)
    {
        if (requestedWidth is > 0 && requestedHeight is > 0)
        {
            var clampedWidth = Math.Clamp(requestedWidth.Value, MinWindowWidth, 3840);
            var clampedHeight = Math.Clamp(requestedHeight.Value, MinWindowHeight, 2160);
            AppWindow.Resize(new SizeInt32(clampedWidth, clampedHeight));
            CenterWindowOnDisplay(clampedWidth, clampedHeight);
        }

        if (initialRoute is not null)
        {
            _navigationService.NavigateTo(initialRoute.Value);
        }

        if (!string.IsNullOrWhiteSpace(initialSubTab))
        {
            if (_activePage is HardwarePage hwPage)
            {
                hwPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is GameLibraryPage glPage)
            {
                glPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is ProfilesPage profilesPage)
            {
                profilesPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is PerformancePage perfPage)
            {
                perfPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is DiagnosticsPage diagPage)
            {
                diagPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is TroubleshootingPage troubleshootPage)
            {
                troubleshootPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is CoolingPage coolingPage)
            {
                coolingPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is RgbLightingPage rgbPage)
            {
                rgbPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is IntegrationsPage integrationsPage)
            {
                integrationsPage.SelectSubTab(initialSubTab);
            }
            else if (_activePage is SettingsPage settingsPage)
            {
                settingsPage.SelectCategory(initialSubTab);
            }
        }

        if (collapseSidebar)
        {
            ViewModel.IsSidebarCollapsed = true;
        }
    }

    public void HideToTray()
    {
        AppWindow.Hide();
    }

    public void ShowAndActivateFromTray()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        Activate();
    }

    public void DetachActivePage()
    {
        if (_activePage is IActivatablePage activatable)
        {
            activatable.OnNavigatedFrom();
        }

        _pageCache.Clear();
        _pageLru.Clear();
        PageContentHost.Content = null;
        _activePage = null;

        ViewModel.PropertyChanged -= OnShellPropertyChanged;
        ViewModel.NavBadgesChanged -= OnNavBadgesChanged;
        _navigationService.Navigated -= OnNavigated;
    }

    private void OnNavBadgesChanged(object? sender, EventArgs e)
    {
        SyncNavBadges();
    }

    private void SyncNavBadges()
    {
        var badges = new Dictionary<NavigationRoute, int>();
        foreach (var item in ViewModel.PrimaryItems)
        {
            badges[item.Route] = item.BadgeCount;
        }

        foreach (var item in ViewModel.FooterItems)
        {
            badges[item.Route] = item.BadgeCount;
        }

        foreach (var control in _navControls)
        {
            if (badges.TryGetValue(control.Route, out var count))
            {
                control.BadgeCount = count;
            }
        }
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // Native Windows 11 MicaAlt backdrop for authentic OS depth (safe solid fallback on Windows 10 / unsupported).
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            RootLayout.Background = new SolidColorBrush(Colors.Transparent);
        }

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "TRexAppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = AppWindow.TitleBar;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0xA6, 0xAD, 0xB8);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0x34, 0x3B, 0x45);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(0xFF, 0xF4, 0xF5, 0xF7);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(0xFF, 0x20, 0x24, 0x2B);
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(0xFF, 0xF4, 0xF5, 0xF7);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x77, 0x7F, 0x8C);
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = MinWindowWidth;
            presenter.PreferredMinimumHeight = MinWindowHeight;
        }

        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var targetWidth = Math.Min(DefaultWindowWidth, displayArea.WorkArea.Width - 40);
        var targetHeight = Math.Min(DefaultWindowHeight, displayArea.WorkArea.Height - 40);
        targetWidth = Math.Max(targetWidth, MinWindowWidth);
        targetHeight = Math.Max(targetHeight, MinWindowHeight);

        AppWindow.Resize(new SizeInt32(targetWidth, targetHeight));
        CenterWindowOnDisplay(targetWidth, targetHeight);
    }

    private void CenterWindowOnDisplay(int width, int height)
    {
        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var x = displayArea.WorkArea.X + Math.Max(0, (displayArea.WorkArea.Width - width) / 2);
        var y = displayArea.WorkArea.Y + Math.Max(0, (displayArea.WorkArea.Height - height) / 2);
        AppWindow.Move(new PointInt32(x, y));
    }

    private void BuildNavigationRail()
    {
        PrimaryNavHost.Children.Clear();
        FooterNavHost.Children.Clear();
        _navControls.Clear();

        foreach (var item in ViewModel.PrimaryItems)
        {
            var control = CreateNavControl(item);
            PrimaryNavHost.Children.Add(control);
            _navControls.Add(control);
        }

        foreach (var item in ViewModel.FooterItems)
        {
            var control = CreateNavControl(item);
            FooterNavHost.Children.Add(control);
            _navControls.Add(control);
        }
    }

    private SidebarNavItem CreateNavControl(NavigationItemViewModel item)
    {
        var control = new SidebarNavItem
        {
            Route = item.Route,
            Title = item.Title,
            Glyph = item.Glyph,
            TooltipText = item.TooltipText,
            ItemAutomationId = item.AutomationId,
            IsSelected = item.IsSelected,
            IsCompact = ViewModel.IsSidebarCollapsed,
            BadgeCount = item.BadgeCount,
        };

        control.Invoked += OnNavItemInvoked;
        return control;
    }

    private void OnNavItemInvoked(object? sender, NavigationRoute route)
    {
        _navigationService.NavigateTo(route);
    }

    private void OnNavigated(object? sender, NavigationRoute route)
    {
        RenderRoute(route);
        SyncNavSelection(route);
    }

    private void RenderRoute(NavigationRoute route)
    {
        if (!_pageCache.TryGetValue(route, out var page))
        {
            page = _pageFactory.CreatePage(route);
            _pageCache[route] = page;
        }
        else
        {
            _pageLru.Remove(route);
        }

        _pageLru.AddFirst(route);

        if (!ReferenceEquals(_activePage, page) && _activePage is IActivatablePage outgoing)
        {
            outgoing.OnNavigatedFrom();
        }

        PageContentHost.Content = page;
        _activePage = page;

        // Keep at most MaxCachedPages inactive visual trees in memory to stay well below the RAM budget.
        while (_pageLru.Count > MaxCachedPages)
        {
            var oldest = _pageLru.Last!.Value;
            _pageLru.RemoveLast();
            if (oldest != route && _pageCache.TryGetValue(oldest, out var evicted) && !ReferenceEquals(evicted, _activePage))
            {
                if (evicted is IActivatablePage activatableEvicted)
                {
                    activatableEvicted.OnNavigatedFrom();
                }

                _pageCache.Remove(oldest);
            }
        }

        if (page is IActivatablePage incoming)
        {
            incoming.OnNavigatedTo();
        }

        ContentScroller.ChangeView(0, 0, null, disableAnimation: true);

        if (_hasRenderedInitialPage && !_reducedMotion && _uiSettings.AnimationsEnabled)
        {
            RunPageEntranceAnimation();
        }

        _hasRenderedInitialPage = true;
    }

    private void RunPageEntranceAnimation()
    {
        _activeEntranceStoryboard?.Stop();
        var storyboard = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EasingFunction = ease,
        };
        Storyboard.SetTarget(fade, PageContentHost);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation
        {
            From = 8.0,
            To = 0.0,
            Duration = new Duration(TimeSpan.FromMilliseconds(160)),
            EasingFunction = ease,
        };
        Storyboard.SetTarget(slide, PageEntranceTranslate);
        Storyboard.SetTargetProperty(slide, "Y");

        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        _activeEntranceStoryboard = storyboard;
        storyboard.Begin();
    }

    private void SyncNavSelection(NavigationRoute activeRoute)
    {
        foreach (var control in _navControls)
        {
            control.IsSelected = control.Route == activeRoute;
        }
    }

    private void ApplySidebarState()
    {
        var compact = ViewModel.IsSidebarCollapsed;
        SidebarColumn.Width = new GridLength(compact ? 66 : 228);
        BrandWordmarkPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        BrandIconImage.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SidebarVersionText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SidebarToggleButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Right;

        foreach (var control in _navControls)
        {
            control.IsCompact = compact;
        }
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(MainShellViewModel.IsSidebarCollapsed), StringComparison.Ordinal))
        {
            ApplySidebarState();
        }
        else if (string.Equals(e.PropertyName, nameof(MainShellViewModel.ActiveToast), StringComparison.Ordinal))
        {
            UpdateToastBanner();
        }
        else if (string.Equals(e.PropertyName, nameof(MainShellViewModel.GlobalStatusTone), StringComparison.Ordinal))
        {
            SyncBottomStatusDot();
        }
    }

    private void SyncBottomStatusDot()
    {
        var key = ViewModel.GlobalStatusTone switch
        {
            StatusChipTone.Healthy => "StatusHealthyBrush",
            StatusChipTone.Warning => "StatusWarningBrush",
            StatusChipTone.Critical => "StatusCriticalBrush",
            StatusChipTone.Info => "StatusInfoBrush",
            _ => "TextMutedBrush",
        };

        if (Application.Current.Resources.TryGetValue(key, out var obj) && obj is Brush brush)
        {
            BottomStatusDot.Fill = brush;
        }
    }

    private void UpdateToastBanner()
    {
        var toast = ViewModel.ActiveToast;
        if (toast is null)
        {
            ToastBanner.Visibility = Visibility.Collapsed;
            return;
        }

        ToastTitleText.Text = toast.Title;
        ToastMessageText.Text = toast.Message;
        ToastBanner.Visibility = Visibility.Visible;
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            ViewModel.UpdateSearchSuggestions(sender.Text);
        }
    }

    private void OnSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is NavigationItemDescriptor descriptor)
        {
            _navigationService.NavigateTo(descriptor.Route);
            sender.Text = string.Empty;
        }
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is NavigationItemDescriptor descriptor)
        {
            _navigationService.NavigateTo(descriptor.Route);
            sender.Text = string.Empty;
            return;
        }

        if (ViewModel.TryExecuteSearch(args.QueryText))
        {
            sender.Text = string.Empty;
        }
    }

    private void OnShortcutOverview(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _navigationService.NavigateTo(NavigationRoute.Overview);
        args.Handled = true;
    }

    private void OnShortcutHardware(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _navigationService.NavigateTo(NavigationRoute.Hardware);
        args.Handled = true;
    }

    private void OnShortcutGameLibrary(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _navigationService.NavigateTo(NavigationRoute.GameLibrary);
        args.Handled = true;
    }

    private void OnShortcutPerformance(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _navigationService.NavigateTo(NavigationRoute.Performance);
        args.Handled = true;
    }

    private void OnShortcutDiagnostics(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _navigationService.NavigateTo(NavigationRoute.Diagnostics);
        args.Handled = true;
    }

    private void OnShortcutSettings(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _navigationService.NavigateTo(NavigationRoute.Settings);
        args.Handled = true;
    }

    private void OnShortcutToggleSidebar(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ViewModel.ToggleSidebarCommand.Execute(null);
        args.Handled = true;
    }

    private void OnShortcutFocusSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        GlobalSearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }
}
