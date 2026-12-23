using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Navigation;
using Windows.UI;

namespace TRex.GamePilot.App.Views;

public sealed partial class RgbLightingPage : UserControl, IActivatablePage
{
    private static readonly string[] EffectNames =
        ["Direct", "Static", "Breathing", "Rainbow", "Wave", "Spectrum", "Reactive", "Off"];

    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly IRgbLightingService _rgbService;
    private readonly INavigationService _navigationService;
    private readonly IToastService _toastService;

    private string _selectedGroup = "All";
    private string? _selectedEffectName;
    private bool _isInitialized;
    private bool _isActive;
    private bool _suppressToggleEvents;

    public RgbLightingPage(
        IWorkspacePageDataProvider dataProvider,
        IRgbLightingService rgbService,
        INavigationService navigationService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _rgbService = rgbService ?? throw new ArgumentNullException(nameof(rgbService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        InitializeComponent();
        InitializeNavigation();
        _isInitialized = true;
        UpdateColorPreview();
        RenderWorkspaceState(_rgbService.CurrentState);
    }

    public void SelectSubTab(string key)
    {
        var normalized = key?.Trim().ToLowerInvariant() switch
        {
            "controller" or "effects" => "controller",
            "compatibility" or "profiles" => "compatibility",
            _ => "overview",
        };
        SubNavBar.SelectTab(normalized);
        ApplySubTabVisibility(normalized);
    }

    public void OnNavigatedTo()
    {
        if (_dataProvider.IsDesignPreviewMode || _isActive)
        {
            return;
        }

        _isActive = true;
        _rgbService.StateChanged += OnRgbStateChanged;
        _ = RefreshStateAsync();
    }

    public void OnNavigatedFrom()
    {
        if (!_isActive)
        {
            return;
        }

        _isActive = false;
        _rgbService.StateChanged -= OnRgbStateChanged;
    }

    private void InitializeNavigation()
    {
        SubNavBar.SetTabs(
        [
            new("overview", "Overview & Device Groups"),
            new("controller", "Lighting Controller"),
            new("compatibility", "Conflicts & Compatibility"),
        ], "overview");
        SubNavBar.SelectionChanged += (_, key) => ApplySubTabVisibility(key);

        GroupFilterBar.SetTabs(
        [
            new("All", "All Devices"),
            new("Motherboard", "Motherboard"),
            new("Memory", "Memory"),
            new("Fans", "Fans"),
            new("GPU", "GPU"),
            new("Peripherals", "Peripherals"),
        ], "All");
        GroupFilterBar.SelectionChanged += (_, group) =>
        {
            _selectedGroup = group;
            RenderDeviceList(_rgbService.CurrentState);
        };
    }

    private void ApplySubTabVisibility(string key)
    {
        OverviewSection.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ControllerSection.Visibility = key == "controller" ? Visibility.Visible : Visibility.Collapsed;
        CompatibilitySection.Visibility = key == "compatibility" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRgbStateChanged(object? sender, RgbWorkspaceState state)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isActive)
            {
                RenderWorkspaceState(state);
            }
        });
    }

    private async Task RefreshStateAsync()
    {
        var state = await _rgbService.RefreshDevicesAndConflictsAsync();
        RenderWorkspaceState(state);
    }

    private void RenderWorkspaceState(RgbWorkspaceState state)
    {
        var connected = state.ConnectionState == ProviderConnectionState.Connected;
        var hasWritableDevices = connected && state.Devices.Any(d => d.SupportsColorWrite);

        RgbStatusChip.Text = connected
            ? $"OPENRGB v{state.NegotiatedProtocolVersion} • {state.Devices.Count} DEVICES"
            : state.ConnectionState == ProviderConnectionState.Error
                ? "OPENRGB ERROR"
                : "OPENRGB DISCONNECTED";
        RgbStatusChip.Tone = StatusToneMapper.FromConnection(state.ConnectionState);

        ConnectOpenRgbButton.Content = connected ? "Disconnect" : "Connect OpenRGB";

        RgbStatusBanner.Title = connected
            ? $"OpenRGB SDK Connected ({state.Endpoint})"
            : $"OpenRGB SDK Disconnected ({state.Endpoint})";
        RgbStatusBanner.Message = state.StatusMessage;
        RgbStatusBanner.Tone = connected ? StatusChipTone.Healthy : StatusChipTone.Neutral;

        if (state.DetectedConflicts.Count > 0)
        {
            ActiveConflictBanner.Visibility = Visibility.Visible;
            ActiveConflictBanner.Title = $"Potential RGB Software Conflict Detected ({state.DetectedConflicts.Count})";
            ActiveConflictBanner.Message = string.Join(" | ", state.DetectedConflicts.Select(c => $"{c.VendorSuiteName} ({c.ProcessName}): {c.Guidance}"));
        }
        else
        {
            ActiveConflictBanner.Visibility = Visibility.Collapsed;
        }

        _suppressToggleEvents = true;
        try
        {
            MasterToggle.IsEnabled = hasWritableDevices;
            MasterToggle.IsOn = hasWritableDevices;
            MasterBrightnessSlider.IsEnabled = hasWritableDevices;
            SyncAllButton.IsEnabled = hasWritableDevices;
            ApplyGroupButton.IsEnabled = hasWritableDevices;
            ApplyAllButton.IsEnabled = hasWritableDevices;
            RestoreRgbButton.IsEnabled = connected && state.CanRestorePreviousState;
        }
        finally
        {
            _suppressToggleEvents = false;
        }

        var brightnessVal = (int)Math.Round(MasterBrightnessSlider.Value);
        MasterBrightnessLabel.Text = hasWritableDevices
            ? $"Master Brightness: {brightnessVal}%"
            : "Master Brightness: Disabled (requires connected OpenRGB device with color capability)";
        ControllerStateHint.Text = hasWritableDevices
            ? $"Ready to apply via OpenRGB SDK ({state.Endpoint})."
            : "Local preview only — connect OpenRGB with compatible devices to apply.";

        BuildEffectButtons(state);
        RenderDeviceList(state);
        RenderConflictsSection(state);
    }

    private void BuildEffectButtons(RgbWorkspaceState state)
    {
        EffectPresetsGrid.Children.Clear();
        var connected = state.ConnectionState == ProviderConnectionState.Connected;

        for (var i = 0; i < EffectNames.Length; i++)
        {
            var effect = EffectNames[i];
            var supported = connected && state.Devices.Any(d =>
                d.Modes.Any(m => m.Name.Contains(effect, StringComparison.OrdinalIgnoreCase)));
            var isSelected = string.Equals(_selectedEffectName, effect, StringComparison.OrdinalIgnoreCase);

            var btn = new Button
            {
                Content = effect,
                Style = (Style)Application.Current.Resources[isSelected ? "PrimaryActionButtonStyle" : "SecondaryActionButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = supported,
            };
            AutomationProperties.SetName(btn, $"Select RGB effect preset {effect}");
            ToolTipService.SetToolTip(btn, supported
                ? $"Confirmed supported by at least one connected OpenRGB device."
                : $"Disabled — no connected OpenRGB device reports '{effect}' mode.");

            var captured = effect;
            btn.Click += (_, _) =>
            {
                _selectedEffectName = string.Equals(_selectedEffectName, captured, StringComparison.OrdinalIgnoreCase) ? null : captured;
                BuildEffectButtons(_rgbService.CurrentState);
            };

            Grid.SetRow(btn, i / 4);
            Grid.SetColumn(btn, i % 4);
            EffectPresetsGrid.Children.Add(btn);
        }
    }

    private void RenderDeviceList(RgbWorkspaceState state)
    {
        DevicesListHost.Children.Clear();
        var filtered = _selectedGroup == "All"
            ? state.Devices
            : state.Devices.Where(d => d.DeviceGroup.Equals(_selectedGroup, StringComparison.OrdinalIgnoreCase)).ToList();

        if (filtered.Count == 0)
        {
            var empty = new EmptyStateView
            {
                IconGlyph = "\uE781",
                Title = state.Devices.Count == 0 ? "No OpenRGB Devices Connected" : $"No Devices in '{_selectedGroup}' Group",
                Description = state.Devices.Count == 0
                    ? "Start OpenRGB with SDK Server enabled (default 127.0.0.1:6742) and click Connect OpenRGB above, or configure your endpoint in Integrations."
                    : "Select 'All Devices' to inspect all discovered lighting zones.",
                StatusText = state.ConnectionState == ProviderConnectionState.Connected ? "0 COMPATIBLE DEVICES" : "OPENRGB DISCONNECTED",
                StatusTone = StatusChipTone.Neutral,
            };
            DevicesListHost.Children.Add(empty);

            if (state.Devices.Count == 0)
            {
                var btn = new Button
                {
                    Content = "Open Integrations Catalogue",
                    Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                AutomationProperties.SetName(btn, "Open Integrations Catalogue");
                btn.Click += (_, _) => _navigationService.NavigateTo(NavigationRoute.Integrations);
                DevicesListHost.Children.Add(btn);
            }

            return;
        }

        foreach (var dev in filtered)
        {
            var activeModeName = dev.ActiveModeIndex >= 0 && dev.ActiveModeIndex < dev.Modes.Count
                ? dev.Modes[dev.ActiveModeIndex].Name
                : "Unknown";

            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(new TextBlock
            {
                Text = $"Active Mode: {activeModeName}  •  LEDs: {dev.LedCount}  •  Write Support: {(dev.SupportsColorWrite ? "Confirmed" : "Unsupported")}",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = dev.StatusNote,
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            var card = new SurfaceCard
            {
                Title = dev.Name,
                Subtitle = $"{dev.DeviceGroup}  •  {(string.IsNullOrWhiteSpace(dev.Vendor) ? "OpenRGB Controller" : dev.Vendor)}",
                IconGlyph = "\uE781",
                HeaderRight = new StatusChip
                {
                    Text = dev.SupportsColorWrite ? "SYNCED" : "UNSUPPORTED",
                    Tone = StatusToneMapper.FromConnection(dev.State),
                },
                CardContent = body,
            };
            DevicesListHost.Children.Add(card);
        }
    }

    private void RenderConflictsSection(RgbWorkspaceState state)
    {
        ConflictsHost.Children.Clear();
        if (state.DetectedConflicts.Count == 0)
        {
            ConflictsHost.Children.Add(new SensorRow
            {
                IconGlyph = "\uE73E",
                Label = "No Conflicting Vendor RGB Suites Running",
                SourceLabel = "Checked read-only process list (iCUE, Armoury Crate, MSI Center, G HUB, Synapse, L-Connect, SignalRGB)",
                ValueDisplay = "Clean",
            });
            return;
        }

        foreach (var c in state.DetectedConflicts)
        {
            ConflictsHost.Children.Add(new SensorRow
            {
                IconGlyph = "\uE7BA",
                Label = $"{c.VendorSuiteName} ({c.ProcessName}, PID {c.ProcessId})",
                SourceLabel = c.Guidance,
                ValueDisplay = "Conflict Risk",
            });
        }
    }

    private async void OnConnectOpenRgbClick(object sender, RoutedEventArgs e)
    {
        if (_rgbService.CurrentState.ConnectionState == ProviderConnectionState.Connected)
        {
            await _rgbService.DisconnectAsync();
            _toastService.Show("OpenRGB Disconnected", "Closed OpenRGB SDK TCP session cleanly.", DiagnosticSeverity.Information);
            return;
        }

        var res = await _rgbService.ConnectAsync();
        if (res.IsSuccess)
        {
            _toastService.Show("OpenRGB Connected", res.Value!.StatusMessage, DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("OpenRGB Not Reachable", res.Error?.Message ?? "Ensure OpenRGB SDK Server is enabled on port 6742.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnRefreshRgbClick(object sender, RoutedEventArgs e) => await RefreshStateAsync();

    private async void OnMasterToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized || _suppressToggleEvents)
        {
            return;
        }

        var color = MasterToggle.IsOn ? ReadCurrentColor() : new RgbColorValue(0, 0, 0);
        var brightness = MasterToggle.IsOn ? (int)Math.Round(MasterBrightnessSlider.Value) : 0;
        var res = await _rgbService.ApplyLightingAsync(new RgbLightingRequest(color, brightness));
        if (res.IsFailure)
        {
            _toastService.Show("RGB Update Not Applied", res.Error?.Message ?? "OpenRGB did not confirm the change.", DiagnosticSeverity.Warning);
        }
    }

    private void OnMasterBrightnessChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isInitialized && MasterBrightnessLabel is not null && MasterBrightnessSlider.IsEnabled)
        {
            MasterBrightnessLabel.Text = $"Master Brightness: {(int)Math.Round(MasterBrightnessSlider.Value)}%";
        }
    }

    private async void OnApplyAllClick(object sender, RoutedEventArgs e) => await ApplyLightingAsync(targetGroup: null);

    private async void OnApplyGroupClick(object sender, RoutedEventArgs e) => await ApplyLightingAsync(targetGroup: _selectedGroup);

    private async Task ApplyLightingAsync(string? targetGroup)
    {
        var req = new RgbLightingRequest(
            ReadCurrentColor(),
            (int)Math.Round(MasterBrightnessSlider.Value),
            _selectedEffectName,
            TargetGroup: targetGroup);

        var res = await _rgbService.ApplyLightingAsync(req);
        if (res.IsSuccess)
        {
            _toastService.Show("RGB Lighting Confirmed", res.Value!.StatusMessage, DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("RGB Apply Failed", res.Error?.Message ?? "Could not confirm lighting update.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnRestorePreviousClick(object sender, RoutedEventArgs e)
    {
        var res = await _rgbService.RestorePreviousLightingAsync();
        if (res.IsSuccess)
        {
            _toastService.Show("Previous Lighting Restored", res.Value!.StatusMessage, DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Restore Unavailable", res.Error?.Message ?? "No cached prior state.", DiagnosticSeverity.Warning);
        }
    }

    private void OnRgbSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isInitialized)
        {
            UpdateColorPreview();
        }
    }

    private void OnPresetBlueClick(object sender, RoutedEventArgs e) => SetRgb(65, 105, 245);

    private void OnPresetLimeClick(object sender, RoutedEventArgs e) => SetRgb(199, 243, 107);

    private void OnPresetAmberClick(object sender, RoutedEventArgs e) => SetRgb(244, 187, 85);

    private void SetRgb(byte r, byte g, byte b)
    {
        RedSlider.Value = r;
        GreenSlider.Value = g;
        BlueSlider.Value = b;
        UpdateColorPreview();
    }

    private RgbColorValue ReadCurrentColor() => new(
        (byte)Math.Clamp(RedSlider.Value, 0, 255),
        (byte)Math.Clamp(GreenSlider.Value, 0, 255),
        (byte)Math.Clamp(BlueSlider.Value, 0, 255));

    private void UpdateColorPreview()
    {
        if (RedSlider is null || GreenSlider is null || BlueSlider is null || ColorPreviewSwatch is null || SelectedHexText is null)
        {
            return;
        }

        var c = ReadCurrentColor();
        ColorPreviewSwatch.Background = new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B));
        SelectedHexText.Text = c.ToHexString();
    }
}
