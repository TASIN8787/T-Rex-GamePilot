using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TRex.GamePilot.App.Controls;
using TRex.GamePilot.App.Services;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.App.Views;

public sealed partial class IntegrationsPage : UserControl, IActivatablePage
{
    private readonly IWorkspacePageDataProvider _dataProvider;
    private readonly ILocalDatabaseService _databaseService;
    private readonly IIntegrationHubService _hubService;
    private readonly IToastService _toastService;

    private readonly IReadOnlyList<IntegrationDescriptor> _catalog;
    private IReadOnlyList<IntegrationStatusReport> _statuses = [];
    private IReadOnlyList<PersistedIntegrationPreferenceRecord> _preferences = [];
    private IntegrationDescriptor _selectedDescriptor;
    private bool _isActive;

    public IntegrationsPage(
        IWorkspacePageDataProvider dataProvider,
        ILocalDatabaseService databaseService,
        IIntegrationHubService hubService,
        IToastService toastService)
    {
        _dataProvider = dataProvider ?? throw new ArgumentNullException(nameof(dataProvider));
        _databaseService = databaseService ?? throw new ArgumentNullException(nameof(databaseService));
        _hubService = hubService ?? throw new ArgumentNullException(nameof(hubService));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));

        _catalog = _hubService.GetCatalog();
        _selectedDescriptor = _catalog[0];

        InitializeComponent();
        SubNavBar.SetTabs(
        [
            new("catalogue", "Integrations Catalogue"),
            new("detail", "Integration Detail & Status"),
        ], "catalogue");
        SubNavBar.SelectionChanged += (_, key) => ApplySubTabVisibility(key);

        RenderCatalogue();
        RenderDetail(_selectedDescriptor);
    }

    public void SelectSubTab(string key)
    {
        var normalized = string.Equals(key, "detail", StringComparison.OrdinalIgnoreCase) ? "detail" : "catalogue";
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
        _hubService.IntegrationsChanged += OnIntegrationsChanged;
        _ = RefreshAsync();
    }

    public void OnNavigatedFrom()
    {
        if (!_isActive)
        {
            return;
        }

        _isActive = false;
        _hubService.IntegrationsChanged -= OnIntegrationsChanged;
    }

    private void ApplySubTabVisibility(string key)
    {
        CatalogueSection.Visibility = key == "catalogue" ? Visibility.Visible : Visibility.Collapsed;
        DetailSection.Visibility = key == "detail" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnIntegrationsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isActive)
            {
                _statuses = _catalog
                    .Select(c => _hubService.GetStatus(c.Id))
                    .Where(s => s is not null)
                    .Cast<IntegrationStatusReport>()
                    .ToList();
                RenderCatalogue();
                RenderDetail(_selectedDescriptor);
            }
        });
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_databaseService.CurrentHealth.State == DatabaseState.Uninitialized)
            {
                await _databaseService.InitializeAsync();
            }

            _preferences = await _hubService.GetPreferencesAsync();
            _statuses = await _hubService.RefreshAllStatusesAsync();
            RenderCatalogue();
            RenderDetail(_selectedDescriptor);
        }
        catch (Exception ex)
        {
            _toastService.Show("Integrations Refresh Notice", ex.Message, DiagnosticSeverity.Warning);
        }
    }

    private IntegrationStatusReport? FindStatus(string id) =>
        _statuses.FirstOrDefault(s => string.Equals(s.IntegrationId, id, StringComparison.OrdinalIgnoreCase))
        ?? _hubService.GetStatus(id);

    private void RenderCatalogue()
    {
        var connectedCount = _catalog.Count(c => FindStatus(c.Id)?.State == ProviderConnectionState.Connected);
        IntegrationsChip.Text = $"{connectedCount} of {_catalog.Count} connected";
        IntegrationsChip.Tone = connectedCount > 0 ? StatusChipTone.Healthy : StatusChipTone.Neutral;

        IntegrationsBanner.Visibility = _dataProvider.IsDesignPreviewMode ? Visibility.Visible : Visibility.Collapsed;
        if (_dataProvider.IsDesignPreviewMode)
        {
            IntegrationsBanner.Title = "Design Preview Integrations";
            IntegrationsBanner.Message = "Sample integration states for layout verification.";
            IntegrationsBanner.Tone = StatusChipTone.Info;
        }

        CatalogueGrid.Children.Clear();
        CatalogueGrid.RowDefinitions.Clear();
        var rows = (int)Math.Ceiling(_catalog.Count / 3.0);
        for (var r = 0; r < rows; r++)
        {
            CatalogueGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < _catalog.Count; i++)
        {
            var desc = _catalog[i];
            var status = FindStatus(desc.Id);
            var state = status?.State ?? ProviderConnectionState.NotConfigured;
            var statusLabel = status?.StatusLabel ?? "NOT SCANNED";

            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = desc.Description,
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = $"License: {desc.LicenseIdentifier}  •  {(status?.DetectedVersion ?? "Not detected")}",
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = status?.HealthMessage ?? desc.DefaultEndpointOrPath,
                Style = (Style)Application.Current.Resources["CaptionTextStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            var captured = desc;

            var inspectBtn = new Button
            {
                Content = "Details",
                Style = (Style)Application.Current.Resources["SecondaryActionButtonStyle"],
            };
            AutomationProperties.SetName(inspectBtn, $"Inspect details for {desc.DisplayName}");
            inspectBtn.Click += (_, _) =>
            {
                _selectedDescriptor = captured;
                RenderDetail(captured);
                SelectSubTab("detail");
            };
            actions.Children.Add(inspectBtn);

            if (desc.SupportedCapabilities.HasFlag(IntegrationCapabilities.CompanionLaunchHandoff) && status?.IsInstalled == true)
            {
                var launchBtn = new Button
                {
                    Content = "Open App",
                    Style = (Style)Application.Current.Resources["PrimaryActionButtonStyle"],
                };
                AutomationProperties.SetName(launchBtn, $"Open {desc.DisplayName} companion hand-off");
                launchBtn.Click += async (_, _) => await LaunchCompanionAsync(captured);
                actions.Children.Add(launchBtn);
            }
            else
            {
                var isConnected = state == ProviderConnectionState.Connected;
                var actionBtn = new Button
                {
                    Content = isConnected ? "Disconnect" : "Connect",
                    Style = (Style)Application.Current.Resources["OutlineActionButtonStyle"],
                };
                AutomationProperties.SetName(actionBtn, isConnected ? $"Disconnect {desc.DisplayName}" : $"Connect {desc.DisplayName}");
                actionBtn.Click += async (_, _) =>
                {
                    if (isConnected)
                    {
                        await DisconnectIntegrationAsync(captured);
                    }
                    else
                    {
                        await ConnectIntegrationAsync(captured);
                    }
                };
                actions.Children.Add(actionBtn);
            }

            body.Children.Add(actions);

            var card = new SurfaceCard
            {
                Title = desc.DisplayName,
                Subtitle = desc.Category,
                IconGlyph = ResolveIntegrationGlyph(desc.Id),
                HeaderRight = new StatusChip
                {
                    Text = FormatIntegrationStatusLabel(statusLabel),
                    Tone = StatusToneMapper.FromConnection(state),
                },
                CardContent = body,
            };

            Grid.SetRow(card, i / 3);
            Grid.SetColumn(card, i % 3);
            CatalogueGrid.Children.Add(card);
        }
    }

    private static string ResolveIntegrationGlyph(string id) => id.ToLowerInvariant() switch
    {
        "librehardwaremonitor" => "\uE950",
        "openrgb" => "\uE781",
        "fancontrol" => "\uE9CA",
        "hwinfo" => "\uE9D9",
        "presentmon" => "\uE916",
        _ => "\uEA86",
    };

    private static string FormatIntegrationStatusLabel(string raw) => raw.ToUpperInvariant() switch
    {
        "CONNECTED" => "Connected",
        "DISCONNECTED" => "Disconnected",
        "NOT INSTALLED" => "Not installed",
        "NOT SCANNED" => "Not scanned",
        "NOT CONFIGURED" => "Not configured",
        _ => raw,
    };

    private void RenderDetail(IntegrationDescriptor desc)
    {
        var status = FindStatus(desc.Id);
        var state = status?.State ?? ProviderConnectionState.NotConfigured;
        var statusLabel = status?.StatusLabel ?? "NOT CONFIGURED";
        var pref = _preferences.FirstOrDefault(p => string.Equals(p.IntegrationId, desc.Id, StringComparison.OrdinalIgnoreCase));

        DetailCard.Title = desc.DisplayName;
        DetailCard.Subtitle = $"{desc.Category}  •  {(desc.IsBundled ? "Core Bundled Library" : "Optional External Companion (Not Bundled)")}";
        DetailCard.HeaderRight = new StatusChip
        {
            Text = statusLabel,
            Tone = StatusToneMapper.FromConnection(state),
        };
        DetailDescriptionText.Text = desc.Description;

        EndpointRow.ValueDisplay = status?.DetectedPathOrEndpoint ?? desc.DefaultEndpointOrPath;
        EndpointRow.SourceLabel = status?.DetectedVersion ?? "Not detected locally";

        LicenseRow.ValueDisplay = desc.LicenseIdentifier;
        LicenseRow.SourceLabel = desc.LicenseSummary;

        HealthRow.ValueDisplay = statusLabel;
        HealthRow.SourceLabel = status is not null ? $"{status.HealthMessage} {status.CompatibilityNote}" : "Click Refresh Status to inspect.";

        EndpointConfigGrid.Visibility = desc.Id is "openrgb" or "fancontrol" ? Visibility.Visible : Visibility.Collapsed;
        CustomEndpointBox.Text = pref?.EndpointAddress ?? desc.DefaultEndpointOrPath;

        CapabilitiesPanel.Children.Clear();
        foreach (var capText in desc.CapabilityDescriptions)
        {
            CapabilitiesPanel.Children.Add(new SensorRow
            {
                IconGlyph = state == ProviderConnectionState.Connected ? "\uE73E" : "\uE946",
                Label = capText,
                ValueDisplay = state == ProviderConnectionState.Connected ? "Active" : "Gated",
            });
        }

        DetailConnectButton.Content = state == ProviderConnectionState.Connected ? "Disconnect" : "Connect / Probe";
        DetailLaunchButton.Visibility = desc.SupportedCapabilities.HasFlag(IntegrationCapabilities.CompanionLaunchHandoff)
            ? Visibility.Visible
            : Visibility.Collapsed;
        DetailLaunchButton.IsEnabled = status?.IsInstalled == true;
    }

    private async Task ConnectIntegrationAsync(IntegrationDescriptor desc)
    {
        var customEndpoint = EndpointConfigGrid.Visibility == Visibility.Visible &&
                             string.Equals(_selectedDescriptor.Id, desc.Id, StringComparison.OrdinalIgnoreCase)
            ? CustomEndpointBox.Text.Trim()
            : null;

        var res = await _hubService.ConnectAsync(desc.Id, customEndpoint);
        if (res.IsSuccess)
        {
            _toastService.Show($"{desc.DisplayName} Connected", res.Value?.HealthMessage ?? "Connection verified.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show($"{desc.DisplayName} Unavailable", res.Error?.Message ?? "Provider not reachable.", DiagnosticSeverity.Warning);
        }

        await RefreshAsync();
    }

    private async Task DisconnectIntegrationAsync(IntegrationDescriptor desc)
    {
        var res = await _hubService.DisconnectAsync(desc.Id);
        if (res.IsSuccess)
        {
            _toastService.Show($"{desc.DisplayName} Disconnected", res.Value?.HealthMessage ?? "Disconnected cleanly.", DiagnosticSeverity.Information);
        }

        await RefreshAsync();
    }

    private async Task LaunchCompanionAsync(IntegrationDescriptor desc)
    {
        var res = await _hubService.LaunchCompanionAsync(desc.Id);
        if (res.IsSuccess)
        {
            _toastService.Show($"{desc.DisplayName} Hand-Off Launched", $"Opened installed {desc.DisplayName} companion application.", DiagnosticSeverity.Healthy);
        }
        else
        {
            _toastService.Show("Hand-Off Unavailable", res.Error?.Message ?? "Companion executable not found.", DiagnosticSeverity.Warning);
        }
    }

    private async void OnRefreshAllClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnSaveEndpointClick(object sender, RoutedEventArgs e)
    {
        var val = CustomEndpointBox.Text.Trim();
        var res = await _hubService.SavePreferenceAsync(new PersistedIntegrationPreferenceRecord(
            _selectedDescriptor.Id,
            IsEnabled: true,
            EndpointAddress: string.IsNullOrWhiteSpace(val) ? null : val,
            AutoConnect: false,
            UpdatedUtc: DateTimeOffset.UtcNow));

        if (res.IsSuccess)
        {
            _toastService.Show("Integration Endpoint Saved", $"Saved custom path/endpoint for {_selectedDescriptor.DisplayName}.", DiagnosticSeverity.Healthy);
            await RefreshAsync();
        }
    }

    private async void OnDetailConnectClick(object sender, RoutedEventArgs e)
    {
        var status = FindStatus(_selectedDescriptor.Id);
        if (status?.State == ProviderConnectionState.Connected)
        {
            await DisconnectIntegrationAsync(_selectedDescriptor);
        }
        else
        {
            await ConnectIntegrationAsync(_selectedDescriptor);
        }
    }

    private async void OnDetailLaunchClick(object sender, RoutedEventArgs e) => await LaunchCompanionAsync(_selectedDescriptor);

    private async void OnDetailDocsClick(object sender, RoutedEventArgs e)
    {
        var res = await _hubService.OpenDocumentationAsync(_selectedDescriptor.Id);
        if (res.IsFailure)
        {
            _toastService.Show("Documentation Notice", res.Error?.Message ?? "Could not open documentation link.", DiagnosticSeverity.Warning);
        }
    }

    private void OnBackToCatalogueClick(object sender, RoutedEventArgs e) => SelectSubTab("catalogue");
}
