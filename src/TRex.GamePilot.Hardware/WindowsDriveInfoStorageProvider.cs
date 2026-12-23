using TRex.GamePilot.Core.Hardware;

namespace TRex.GamePilot.Hardware;

/// <summary>
/// Standard-user OS storage volume reader using DriveInfo.
/// Caches fixed volume metadata briefly so periodic UI refreshes do not hammer disk I/O.
/// </summary>
public sealed class WindowsDriveInfoStorageProvider : IStorageVolumeProvider
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);

    private readonly object _sync = new();
    private DateTimeOffset _lastReadUtc = DateTimeOffset.MinValue;
    private List<StorageVolumeInfo> _cached = [];

    public void InvalidateCache()
    {
        lock (_sync)
        {
            _lastReadUtc = DateTimeOffset.MinValue;
            _cached = [];
        }
    }

    public IReadOnlyList<StorageVolumeInfo> GetFixedVolumes()
    {
        lock (_sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (_cached.Count > 0 && (now - _lastReadUtc) < CacheDuration)
            {
                return _cached;
            }

            var volumes = new List<StorageVolumeInfo>();
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed)
                    {
                        continue;
                    }

                    try
                    {
                        if (!drive.IsReady || drive.TotalSize <= 0)
                        {
                            continue;
                        }

                        volumes.Add(new StorageVolumeInfo(
                            drive.Name,
                            string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel,
                            drive.DriveFormat,
                            drive.TotalSize,
                            drive.AvailableFreeSpace));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Skip inaccessible or transient fixed volumes cleanly.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Return empty if drive enumeration is denied.
            }

            _cached = volumes;
            _lastReadUtc = now;
            return _cached;
        }
    }
}
