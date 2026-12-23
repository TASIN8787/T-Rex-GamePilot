using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TRex.GamePilot.Core.Abstractions;
using TRex.GamePilot.Core.Configuration;
using TRex.GamePilot.Core.Domain;
using TRex.GamePilot.Core.Games;
using TRex.GamePilot.Core.Hardware;
using TRex.GamePilot.Core.Navigation;
using TRex.GamePilot.Core.Notifications;
using TRex.GamePilot.Core.Persistence;

namespace TRex.GamePilot.Infrastructure.Notifications;

internal static partial class NotifLog
{
    [LoggerMessage(EventId = 12001, Level = LogLevel.Information, Message = "Published notification [{Category}/{Severity}] '{Title}' (desktop={Desktop}).")]
    public static partial void Published(ILogger logger, NotificationCategory category, DiagnosticSeverity severity, string title, bool desktop);

    [LoggerMessage(EventId = 12002, Level = LogLevel.Warning, Message = "Windows desktop notification fallback triggered: {Reason}")]
    public static partial void DesktopFallback(ILogger logger, string reason);
}

/// <summary>
/// Default headless/fallback desktop notification sender when WinUI AppNotificationManager is not registered.
/// </summary>
public sealed class UnavailableWindowsDesktopNotificationSender : IWindowsDesktopNotificationSender
{
    public WindowsNotificationCapability GetCapability() => new(
        IsSupported: false,
        IsPermissionGranted: false,
        StatusMessage: "Windows desktop toast delivery is unavailable in this host; notifications remain active inside GamePilot's Notification Centre.");

    public OperationResult<bool> TrySend(NotificationRecord record) =>
        OperationResult.Failure<bool>("WINDOWS_TOAST_UNSUPPORTED", "Windows desktop toast delivery is unavailable in this host.");
}

/// <summary>
/// Local-first Notification Centre with SQLite persistence, per-category preferences,
/// cooldown & deduplication spam prevention, quiet hours, active-game suppression,
/// sustained telemetry threshold monitoring (>= 3 samples), and graceful Windows desktop delivery.
/// </summary>
public sealed class NotificationCenterService : INotificationCenterService
{
    private const int RequiredSustainedSamples = 3;

    private readonly INotificationRepository _repository;
    private readonly ISettingsStore _settingsStore;
    private readonly IWindowsDesktopNotificationSender _desktopSender;
    private readonly ISystemClock _clock;
    private readonly ILogger<NotificationCenterService> _logger;
    private readonly Func<TimeSpan> _localTimeProvider;
    private readonly Func<ActiveGameSessionState?>? _activeGameProvider;
    private readonly Func<string?>? _activeProfileIdProvider;
    private readonly IProfileRepository? _profileRepository;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _cooldownTracker = new(StringComparer.OrdinalIgnoreCase);

    private int _unreadCount;
    private int _sustainedCpuThermalCount;
    private int _sustainedGpuThermalCount;
    private int _sustainedMemoryPressureCount;
    private string? _cachedProfileId;
    private PersistedProfileRecord? _cachedProfile;
    private bool _disposed;

    public NotificationCenterService(
        INotificationRepository repository,
        ISettingsStore settingsStore,
        IWindowsDesktopNotificationSender desktopSender,
        ISystemClock clock,
        ILogger<NotificationCenterService> logger,
        Func<TimeSpan>? localTimeProvider = null,
        Func<ActiveGameSessionState?>? activeGameProvider = null,
        Func<string?>? activeProfileIdProvider = null,
        IProfileRepository? profileRepository = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _desktopSender = desktopSender ?? throw new ArgumentNullException(nameof(desktopSender));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _localTimeProvider = localTimeProvider ?? (() => _clock.UtcNow.ToLocalTime().TimeOfDay);
        _activeGameProvider = activeGameProvider;
        _activeProfileIdProvider = activeProfileIdProvider;
        _profileRepository = profileRepository;
    }

    public int UnreadCount => Volatile.Read(ref _unreadCount);

    public WindowsNotificationCapability WindowsCapability => _desktopSender.GetCapability();

    public event EventHandler? NotificationsChanged;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await PruneExpiredAsync(cancellationToken).ConfigureAwait(false);
        await RefreshUnreadCountAsync(cancellationToken).ConfigureAwait(false);
        NotificationsChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<IReadOnlyList<NotificationRecord>> GetNotificationsAsync(int limit = 200, CancellationToken cancellationToken = default) =>
        _repository.GetActiveAsync(limit, cancellationToken);

    public async Task<NotificationPublishResult> PublishAsync(
        NotificationPublishRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Notification title is required.", nameof(request));
        }

        NotificationRecord? createdRecord = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var nowUtc = _clock.UtcNow;

            if (!IsCategoryEnabled(request.Category, options))
            {
                return new NotificationPublishResult(
                    NotificationPublishStatus.SuppressedByCategory,
                    null,
                    false,
                    $"Category '{request.Category}' notifications are disabled in Settings.");
            }

            var isCritical = request.Severity == DiagnosticSeverity.Critical;
            var activeGame = _activeGameProvider?.Invoke();
            var activeProfile = await ResolveActiveProfileAsync(_activeProfileIdProvider?.Invoke(), cancellationToken).ConfigureAwait(false);

            // Respect global and per-profile active-game non-critical suppression.
            if (!isCritical && activeGame is { IsAmbiguous: false })
            {
                var suppressForGame = options.SuppressNonCriticalDuringGame ||
                    ReadProfileSuppressNonCritical(activeProfile);
                if (suppressForGame)
                {
                    return new NotificationPublishResult(
                        NotificationPublishStatus.SuppressedByActiveGame,
                        null,
                        false,
                        $"Non-critical alert suppressed while '{activeGame.GameTitle ?? activeGame.ProcessName}' is running.");
                }
            }

            // Quiet hours suppress non-critical alerts completely and suppress desktop popups for critical alerts.
            var inQuietHours = options.QuietHoursEnabled &&
                IsWithinQuietHours(_localTimeProvider(), options.QuietHoursStartHour, options.QuietHoursEndHour);
            if (inQuietHours && !isCritical)
            {
                return new NotificationPublishResult(
                    NotificationPublishStatus.SuppressedByQuietHours,
                    null,
                    false,
                    $"Suppressed during Quiet Hours ({options.QuietHoursStartHour:D2}:00–{options.QuietHoursEndHour:D2}:00).");
            }

            var dedupKey = string.IsNullOrWhiteSpace(request.DeduplicationKey)
                ? $"{request.Category}:{request.Title.Trim()}"
                : request.DeduplicationKey.Trim();

            var cooldown = TimeSpan.FromMinutes(Math.Clamp(options.AlertCooldownMinutes, AppOptions.MinAlertCooldownMinutes, AppOptions.MaxAlertCooldownMinutes));
            if (!request.BypassCooldown &&
                _cooldownTracker.TryGetValue(dedupKey, out var lastSentUtc) &&
                (nowUtc - lastSentUtc) < cooldown)
            {
                return new NotificationPublishResult(
                    NotificationPublishStatus.SuppressedByCooldown,
                    null,
                    false,
                    $"Alert deduplicated within {options.AlertCooldownMinutes}-minute cooldown window.");
            }

            var record = new NotificationRecord(
                Id: Guid.NewGuid().ToString("N"),
                Category: request.Category,
                Severity: request.Severity,
                Title: request.Title.Trim(),
                Message: request.Message.Trim(),
                DeduplicationKey: dedupKey,
                CreatedUtc: nowUtc,
                IsRead: false,
                IsDismissed: false,
                ActionRoute: request.ActionRoute,
                ActionLabel: request.ActionLabel,
                DeliveredToWindows: false);

            // Persist locally BEFORE dispatching Windows desktop toast so a DB error never leaves a ghost toast without cooldown.
            var insert = await _repository.InsertAsync(record, cancellationToken).ConfigureAwait(false);
            if (insert.IsFailure)
            {
                return new NotificationPublishResult(
                    NotificationPublishStatus.SuppressedDuplicate,
                    null,
                    false,
                    insert.Error?.Message ?? "Notification could not be persisted.");
            }

            _cooldownTracker[dedupKey] = nowUtc;
            PruneOldCooldownKeys(nowUtc, cooldown);

            var deliveredToWindows = false;
            if (request.RequestWindowsDesktopToast &&
                options.EnableWindowsDesktopNotifications &&
                !inQuietHours)
            {
                var cap = _desktopSender.GetCapability();
                if (cap.IsSupported && cap.IsPermissionGranted)
                {
                    var sendRes = _desktopSender.TrySend(record);
                    if (sendRes.IsSuccess && sendRes.Value)
                    {
                        deliveredToWindows = true;
                        record = record with { DeliveredToWindows = true };
                    }
                    else if (sendRes.Error is not null)
                    {
                        NotifLog.DesktopFallback(_logger, sendRes.Error.Message);
                    }
                }
            }

            createdRecord = record;

            Interlocked.Increment(ref _unreadCount);
            NotifLog.Published(_logger, record.Category, record.Severity, record.Title, deliveredToWindows);
        }
        finally
        {
            _gate.Release();
        }

        NotificationsChanged?.Invoke(this, EventArgs.Empty);

        return new NotificationPublishResult(
            NotificationPublishStatus.Published,
            createdRecord,
            createdRecord?.DeliveredToWindows ?? false,
            "Notification delivered to local Notification Centre.");
    }

    private int _telemetryEvalInFlight;

    public async Task EvaluateTelemetryTickAsync(
        HardwarePollSnapshot snapshot,
        ActiveGameSessionState? activeGame,
        string? activeProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.IsStale || snapshot.Readings.Count == 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _telemetryEvalInFlight, 1) != 0)
        {
            return;
        }

        try
        {
            await EvaluateTelemetryTickCoreAsync(snapshot, activeGame, activeProfileId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _telemetryEvalInFlight, 0);
        }
    }

    private async Task EvaluateTelemetryTickCoreAsync(
        HardwarePollSnapshot snapshot,
        ActiveGameSessionState? activeGame,
        string? activeProfileId,
        CancellationToken cancellationToken)
    {
        var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var activeProfile = await ResolveActiveProfileAsync(activeProfileId, cancellationToken).ConfigureAwait(false);
        var profileAllowsThermal = ReadProfileThermalEnabled(activeProfile);
        var profileAllowsMemory = ReadProfileMemoryEnabled(activeProfile);

        // 1. Sustained CPU thermal monitoring (>= 3 consecutive ticks prevents single-sample spam)
        if (options.EnableThermalAlerts && profileAllowsThermal)
        {
            var cpuTemp = ExtractMaxValid(snapshot.Readings, HardwareCategory.Processor, HardwareSensorType.Temperature);
            if (cpuTemp.HasValue && cpuTemp.Value >= options.CpuTempAlertThresholdCelsius)
            {
                if (++_sustainedCpuThermalCount >= RequiredSustainedSamples)
                {
                    var severity = cpuTemp.Value >= options.CpuTempAlertThresholdCelsius + 7
                        ? DiagnosticSeverity.Critical
                        : DiagnosticSeverity.Warning;
                    await PublishAsync(new NotificationPublishRequest(
                        Category: NotificationCategory.Thermal,
                        Severity: severity,
                        Title: $"Elevated CPU Temperature ({cpuTemp.Value:F0}°C)",
                        Message: $"Sustained CPU temperature reached {cpuTemp.Value:F1}°C across {RequiredSustainedSamples} consecutive samples (threshold: {options.CpuTempAlertThresholdCelsius}°C). Inspect cooling and airflow in Hardware Monitor or Troubleshooting.",
                        DeduplicationKey: "thermal:cpu-high",
                        ActionRoute: NavigationRoute.Hardware,
                        ActionLabel: "Inspect Hardware"), cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                _sustainedCpuThermalCount = 0;
            }

            var gpuTemp = ExtractMaxValid(snapshot.Readings, HardwareCategory.Graphics, HardwareSensorType.Temperature);
            if (gpuTemp.HasValue && gpuTemp.Value >= options.GpuTempAlertThresholdCelsius)
            {
                if (++_sustainedGpuThermalCount >= RequiredSustainedSamples)
                {
                    var severity = gpuTemp.Value >= options.GpuTempAlertThresholdCelsius + 7
                        ? DiagnosticSeverity.Critical
                        : DiagnosticSeverity.Warning;
                    await PublishAsync(new NotificationPublishRequest(
                        Category: NotificationCategory.Thermal,
                        Severity: severity,
                        Title: $"Elevated GPU Temperature ({gpuTemp.Value:F0}°C)",
                        Message: $"Sustained GPU temperature reached {gpuTemp.Value:F1}°C across {RequiredSustainedSamples} consecutive samples (threshold: {options.GpuTempAlertThresholdCelsius}°C). Check GPU fan telemetry and case airflow.",
                        DeduplicationKey: "thermal:gpu-high",
                        ActionRoute: NavigationRoute.Cooling,
                        ActionLabel: "Open Cooling"), cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                _sustainedGpuThermalCount = 0;
            }
        }

        // 2. Sustained Memory pressure monitoring
        if (options.EnableMemoryAlerts && profileAllowsMemory)
        {
            var memPct = ExtractMemoryUsagePercent(snapshot.Readings);
            if (memPct.HasValue && memPct.Value >= options.MemoryUsageAlertThresholdPercent)
            {
                if (++_sustainedMemoryPressureCount >= RequiredSustainedSamples)
                {
                    var severity = memPct.Value >= 96.0 ? DiagnosticSeverity.Critical : DiagnosticSeverity.Warning;
                    var contextNote = activeGame is not null
                        ? $" while '{activeGame.GameTitle ?? activeGame.ProcessName}' is running"
                        : string.Empty;
                    await PublishAsync(new NotificationPublishRequest(
                        Category: NotificationCategory.Memory,
                        Severity: severity,
                        Title: $"High Memory Pressure ({memPct.Value:F0}%)",
                        Message: $"System RAM utilization remained at {memPct.Value:F1}%{contextNote} (threshold: {options.MemoryUsageAlertThresholdPercent}%). Review background apps or run Diagnostics.",
                        DeduplicationKey: "memory:high-pressure",
                        ActionRoute: NavigationRoute.Diagnostics,
                        ActionLabel: "Open Diagnostics"), cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                _sustainedMemoryPressureCount = 0;
            }
        }
    }

    public async Task<OperationResult<bool>> MarkReadAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await _repository.MarkReadAsync(id, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && result.Value)
        {
            await RefreshUnreadCountAsync(cancellationToken).ConfigureAwait(false);
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<int>> MarkAllReadAsync(CancellationToken cancellationToken = default)
    {
        var result = await _repository.MarkAllReadAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            Interlocked.Exchange(ref _unreadCount, 0);
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<bool>> DismissAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await _repository.DismissAsync(id, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && result.Value)
        {
            await RefreshUnreadCountAsync(cancellationToken).ConfigureAwait(false);
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<int>> ClearAllAsync(CancellationToken cancellationToken = default)
    {
        var result = await _repository.ClearAllAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            Interlocked.Exchange(ref _unreadCount, 0);
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<OperationResult<int>> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        var options = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var retentionDays = Math.Clamp(options.NotificationRetentionDays, AppOptions.MinNotificationRetentionDays, AppOptions.MaxNotificationRetentionDays);
        var cutoff = _clock.UtcNow.AddDays(-retentionDays);
        var result = await _repository.PruneOlderThanAsync(cutoff, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess && result.Value > 0)
        {
            await RefreshUnreadCountAsync(cancellationToken).ConfigureAwait(false);
            NotificationsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public bool IsWithinQuietHours(TimeSpan localTimeOfDay, int startHour, int endHour)
    {
        var clampedStart = Math.Clamp(startHour, 0, 23);
        var clampedEnd = Math.Clamp(endHour, 0, 23);
        if (clampedStart == clampedEnd)
        {
            return false;
        }

        var start = TimeSpan.FromHours(clampedStart);
        var end = TimeSpan.FromHours(clampedEnd);

        // Overnight range (e.g. 22:00 -> 07:00)
        if (start > end)
        {
            return localTimeOfDay >= start || localTimeOfDay < end;
        }

        // Same-day range (e.g. 13:00 -> 17:00)
        return localTimeOfDay >= start && localTimeOfDay < end;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private async Task<PersistedProfileRecord?> ResolveActiveProfileAsync(string? profileId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profileId) || _profileRepository is null)
        {
            _cachedProfileId = null;
            _cachedProfile = null;
            return null;
        }

        if (string.Equals(_cachedProfileId, profileId, StringComparison.OrdinalIgnoreCase))
        {
            return _cachedProfile;
        }

        var profile = await _profileRepository.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false);
        _cachedProfileId = profileId;
        _cachedProfile = profile;
        return profile;
    }

    private async Task RefreshUnreadCountAsync(CancellationToken cancellationToken)
    {
        var items = await _repository.GetActiveAsync(500, cancellationToken).ConfigureAwait(false);
        var count = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (!items[i].IsRead && !items[i].IsDismissed)
            {
                count++;
            }
        }

        Interlocked.Exchange(ref _unreadCount, count);
    }

    private void PruneOldCooldownKeys(DateTimeOffset nowUtc, TimeSpan cooldown)
    {
        if (_cooldownTracker.Count <= 64)
        {
            return;
        }

        List<string>? expired = null;
        foreach (var kv in _cooldownTracker)
        {
            if ((nowUtc - kv.Value) >= cooldown)
            {
                expired ??= [];
                expired.Add(kv.Key);
            }
        }

        if (expired is not null)
        {
            for (var i = 0; i < expired.Count; i++)
            {
                _cooldownTracker.Remove(expired[i]);
            }
        }
    }

    private static bool IsCategoryEnabled(NotificationCategory category, AppOptions options) => category switch
    {
        NotificationCategory.Thermal => options.EnableThermalAlerts,
        NotificationCategory.Memory => options.EnableMemoryAlerts,
        NotificationCategory.Profile => options.EnableProfileAlerts,
        NotificationCategory.Session => options.EnableSessionAlerts,
        NotificationCategory.Integration => options.EnableIntegrationAlerts,
        NotificationCategory.Diagnostics => true,
        NotificationCategory.System => true,
        _ => true,
    };

    private static double? ExtractMaxValid(
        IReadOnlyList<HardwareSensorReading> readings,
        HardwareCategory category,
        HardwareSensorType sensorType)
    {
        double? max = null;
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category == category &&
                r.SensorType == sensorType &&
                r.Quality == SensorQuality.Valid &&
                r.Value is { } val &&
                double.IsFinite(val) &&
                (max is null || val > max.Value))
            {
                max = val;
            }
        }

        return max;
    }

    private static double? ExtractMemoryUsagePercent(IReadOnlyList<HardwareSensorReading> readings)
    {
        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            if (r.Category == HardwareCategory.Memory &&
                r.SensorType == HardwareSensorType.Load &&
                r.Quality == SensorQuality.Valid &&
                r.Value is { } val &&
                double.IsFinite(val) &&
                !r.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
            {
                return val;
            }
        }

        return null;
    }

    private static bool ReadProfileSuppressNonCritical(PersistedProfileRecord? profile) =>
        TryReadProfileBoolFlag(profile, "suppressNonCriticalDuringGame", defaultValue: false);

    private static bool ReadProfileThermalEnabled(PersistedProfileRecord? profile) =>
        TryReadProfileBoolFlag(profile, "thermalAlerts", defaultValue: true);

    private static bool ReadProfileMemoryEnabled(PersistedProfileRecord? profile) =>
        TryReadProfileBoolFlag(profile, "memoryPressureAlerts", defaultValue: true);

    private static bool TryReadProfileBoolFlag(PersistedProfileRecord? profile, string propertyName, bool defaultValue)
    {
        if (profile is null || string.IsNullOrWhiteSpace(profile.NotificationsJson))
        {
            return defaultValue;
        }

        try
        {
            using var doc = JsonDocument.Parse(profile.NotificationsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(propertyName, out var prop) &&
                prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return prop.GetBoolean();
            }
        }
        catch (JsonException)
        {
            // Ignore malformed JSON; fall back to default.
        }

        return defaultValue;
    }
}
