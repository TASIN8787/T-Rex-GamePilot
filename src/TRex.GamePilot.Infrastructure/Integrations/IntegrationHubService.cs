using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Integrations;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Integrations;

internal static partial class IntegrationHubLog
{
    [LoggerMessage(EventId = 11001, Level = LogLevel.Warning, Message = "Isolated optional integration adapter '{IntegrationId}' threw an error: {Error}")]
    public static partial void AdapterErrorIsolated(ILogger logger, string integrationId, string error);
}

/// <summary>
/// Coordinates all optional third-party integration adapters behind a single capability-gated hub.
/// Isolates every adapter error so core startup and operation never fail if optional tools are absent or broken.
/// </summary>
public sealed class IntegrationHubService : IIntegrationHubService
{
    private readonly List<IIntegrationAdapter> _adapters;
    private readonly Dictionary<string, IIntegrationAdapter> _byId;
    private readonly IIntegrationPreferenceRepository _preferenceRepository;
    private readonly ISystemClock _clock;
    private readonly ILogger<IntegrationHubService> _logger;
    private readonly IUriLaunchHandler? _uriLaunchHandler;

    public IntegrationHubService(
        IEnumerable<IIntegrationAdapter> adapters,
        IIntegrationPreferenceRepository preferenceRepository,
        ISystemClock clock,
        ILogger<IntegrationHubService> logger,
        IUriLaunchHandler? uriLaunchHandler = null)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        _adapters = adapters.ToList();
        _byId = _adapters.ToDictionary(a => a.Descriptor.Id, StringComparer.OrdinalIgnoreCase);
        _preferenceRepository = preferenceRepository ?? throw new ArgumentNullException(nameof(preferenceRepository));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _uriLaunchHandler = uriLaunchHandler;
    }

    public event EventHandler? IntegrationsChanged;

    public IReadOnlyList<IntegrationDescriptor> GetCatalog() =>
        _adapters.Select(a => a.Descriptor).ToList();

    public IntegrationStatusReport? GetStatus(string integrationId) =>
        !string.IsNullOrWhiteSpace(integrationId) && _byId.TryGetValue(integrationId, out var adapter)
            ? adapter.CurrentStatus
            : null;

    public async Task<IReadOnlyList<IntegrationStatusReport>> RefreshAllStatusesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PersistedIntegrationPreferenceRecord> prefs = [];
        try
        {
            prefs = await _preferenceRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            IntegrationHubLog.AdapterErrorIsolated(_logger, "preferences", ex.Message);
        }

        var prefMap = prefs.ToDictionary(p => p.IntegrationId, StringComparer.OrdinalIgnoreCase);
        var reports = new List<IntegrationStatusReport>(_adapters.Count);

        foreach (var adapter in _adapters)
        {
            try
            {
                var endpoint = prefMap.TryGetValue(adapter.Descriptor.Id, out var pref) ? pref.EndpointAddress : null;
                var status = await adapter.InspectAsync(endpoint, cancellationToken).ConfigureAwait(false);
                reports.Add(status);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                IntegrationHubLog.AdapterErrorIsolated(_logger, adapter.Descriptor.Id, ex.Message);
                reports.Add(new IntegrationStatusReport(
                    IntegrationId: adapter.Descriptor.Id,
                    DisplayName: adapter.Descriptor.DisplayName,
                    Category: adapter.Descriptor.Category,
                    DetectedVersion: null,
                    IsInstalled: false,
                    State: ProviderConnectionState.Error,
                    StatusLabel: "ERROR (ISOLATED)",
                    ActiveCapabilities: IntegrationCapabilities.None,
                    CompatibilityNote: "Adapter error was isolated so core GamePilot remains unaffected.",
                    HealthMessage: "Integration inspection encountered an isolated error.",
                    LastError: ex.Message,
                    DetectedPathOrEndpoint: adapter.Descriptor.DefaultEndpointOrPath,
                    OfficialDocsUrl: adapter.Descriptor.OfficialDocsUrl,
                    CheckedUtc: _clock.UtcNow));
            }
        }

        IntegrationsChanged?.Invoke(this, EventArgs.Empty);
        return reports;
    }

    public async Task<OperationResult<IntegrationStatusReport>> ConnectAsync(
        string integrationId,
        string? endpointOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(integrationId, out var adapter))
        {
            return OperationResult.Failure<IntegrationStatusReport>("INTEGRATION_NOT_FOUND", $"Unknown integration '{integrationId}'.");
        }

        try
        {
            var effectiveEndpoint = endpointOverride;
            if (string.IsNullOrWhiteSpace(effectiveEndpoint))
            {
                var prefs = await _preferenceRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
                effectiveEndpoint = prefs.FirstOrDefault(p => string.Equals(p.IntegrationId, integrationId, StringComparison.OrdinalIgnoreCase))?.EndpointAddress;
            }

            var result = await adapter.ConnectAsync(effectiveEndpoint, cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                await _preferenceRepository.UpsertAsync(new PersistedIntegrationPreferenceRecord(
                    integrationId,
                    IsEnabled: true,
                    EndpointAddress: effectiveEndpoint ?? adapter.Descriptor.DefaultEndpointOrPath,
                    AutoConnect: false,
                    UpdatedUtc: _clock.UtcNow), cancellationToken).ConfigureAwait(false);
            }

            IntegrationsChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            IntegrationHubLog.AdapterErrorIsolated(_logger, integrationId, ex.Message);
            return OperationResult.Failure<IntegrationStatusReport>("INTEGRATION_CONNECT_ERROR", $"Isolated error connecting '{adapter.Descriptor.DisplayName}': {ex.Message}");
        }
    }

    public async Task<OperationResult<IntegrationStatusReport>> DisconnectAsync(
        string integrationId,
        CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(integrationId, out var adapter))
        {
            return OperationResult.Failure<IntegrationStatusReport>("INTEGRATION_NOT_FOUND", $"Unknown integration '{integrationId}'.");
        }

        try
        {
            var result = await adapter.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            IntegrationsChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch (Exception ex)
        {
            IntegrationHubLog.AdapterErrorIsolated(_logger, integrationId, ex.Message);
            return OperationResult.Failure<IntegrationStatusReport>("INTEGRATION_DISCONNECT_ERROR", ex.Message);
        }
    }

    public async Task<int> DisconnectAllAsync(CancellationToken cancellationToken = default)
    {
        var disconnected = 0;
        for (var i = 0; i < _adapters.Count; i++)
        {
            var adapter = _adapters[i];
            if (adapter.CurrentStatus.State != ProviderConnectionState.Connected)
            {
                continue;
            }

            try
            {
                var res = await adapter.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                if (res.IsSuccess)
                {
                    disconnected++;
                }
            }
            catch (Exception ex)
            {
                IntegrationHubLog.AdapterErrorIsolated(_logger, adapter.Descriptor.Id, ex.Message);
            }
        }

        if (disconnected > 0)
        {
            IntegrationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return disconnected;
    }

    public async Task<OperationResult<bool>> LaunchCompanionAsync(
        string integrationId,
        CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(integrationId, out var adapter))
        {
            return OperationResult.Failure<bool>("INTEGRATION_NOT_FOUND", $"Unknown integration '{integrationId}'.");
        }

        try
        {
            return await adapter.LaunchCompanionHandoffAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            IntegrationHubLog.AdapterErrorIsolated(_logger, integrationId, ex.Message);
            return OperationResult.Failure<bool>("INTEGRATION_HANDOFF_ERROR", ex.Message);
        }
    }

    public async Task<OperationResult<bool>> OpenDocumentationAsync(
        string integrationId,
        CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(integrationId, out var adapter))
        {
            return OperationResult.Failure<bool>("INTEGRATION_NOT_FOUND", $"Unknown integration '{integrationId}'.");
        }

        if (!Uri.TryCreate(adapter.Descriptor.OfficialDocsUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Failure<bool>("INTEGRATION_INVALID_DOC_URL", "Official documentation URL must use HTTPS.");
        }

        if (_uriLaunchHandler is null)
        {
            return OperationResult.Failure<bool>("URI_HANDLER_UNAVAILABLE", "External documentation launcher is unavailable in this environment.");
        }

        return await _uriLaunchHandler.LaunchUriAsync(uri, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<PersistedIntegrationPreferenceRecord>> GetPreferencesAsync(CancellationToken cancellationToken = default) =>
        _preferenceRepository.GetAllAsync(cancellationToken);

    public async Task<OperationResult<PersistedIntegrationPreferenceRecord>> SavePreferenceAsync(
        PersistedIntegrationPreferenceRecord preference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preference);

        var endpoint = preference.EndpointAddress?.Trim();
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            if (string.Equals(preference.IntegrationId, "openrgb", StringComparison.OrdinalIgnoreCase))
            {
                if (!OpenRgbSdkClient.TryParseHostAndPort(endpoint, out _, out _))
                {
                    return OperationResult.Failure<PersistedIntegrationPreferenceRecord>(
                        "INTEGRATION_INVALID_ENDPOINT",
                        "OpenRGB endpoint must be a local loopback address (e.g. 127.0.0.1:6742 or [::1]:6742).");
                }
            }
            else if (string.Equals(preference.IntegrationId, "fancontrol", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(Path.GetFileName(endpoint), "FanControl.exe", StringComparison.OrdinalIgnoreCase) ||
                    !Storage.LocalFileSecurityHelper.IsSafeLocalFilePath(endpoint, requireFixedDrive: true, rejectProtectedSystemPaths: true))
                {
                    return OperationResult.Failure<PersistedIntegrationPreferenceRecord>(
                        "INTEGRATION_INVALID_PATH",
                        "FanControl path must point to a local fixed-drive FanControl.exe file (no network shares or symlinks).");
                }
            }
            else if (string.Equals(preference.IntegrationId, "presentmon", StringComparison.OrdinalIgnoreCase))
            {
                if (!endpoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    !Storage.LocalFileSecurityHelper.IsSafeLocalFilePath(endpoint, requireFixedDrive: true))
                {
                    return OperationResult.Failure<PersistedIntegrationPreferenceRecord>(
                        "INTEGRATION_INVALID_PATH",
                        "PresentMon library override must point to a local fixed-drive .dll file (no network shares or symlinks).");
                }
            }
        }

        var res = await _preferenceRepository.UpsertAsync(preference, cancellationToken).ConfigureAwait(false);
        if (res.IsSuccess)
        {
            IntegrationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return res;
    }
}
