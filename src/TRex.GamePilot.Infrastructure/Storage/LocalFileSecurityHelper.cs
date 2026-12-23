using System.Reflection.PortableExecutable;
using System.Text;
using TRex.GamePilot.Infrastructure.Profiles;

namespace TRex.GamePilot.Infrastructure.Storage;

/// <summary>
/// Strict local-filesystem and read-only PE header security helpers.
/// Rejects UNC shares, extended device prefixes, NTFS Alternate Data Streams, reserved DOS names,
/// and reparse points, and parses PE export tables without loading native DLLs or running DllMain.
/// </summary>
public static class LocalFileSecurityHelper
{
    private static readonly HashSet<string> ReservedDosNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Validates that <paramref name="path"/> is a safe, rooted, local filesystem path
    /// (never a UNC share, extended device path, NTFS ADS, reserved DOS name, or symlink/junction).
    /// </summary>
    public static bool IsSafeLocalFilePath(
        string? path,
        bool requireFixedDrive = true,
        bool rejectProtectedSystemPaths = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (trimmed.Length is < 3 or > 32_767)
        {
            return false;
        }

        // Reject control characters and embedded quotes.
        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (ch == '\0' || ch == '\r' || ch == '\n' || ch == '"')
            {
                return false;
            }
        }

        // Reject UNC (\\server\share) and extended device prefixes (\\?\, \\.\).
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        // Must begin with a classic local drive specifier "X:\" or "X:/".
        if (!char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
        {
            return false;
        }

        // Reject NTFS Alternate Data Streams (any ':' after the drive letter).
        if (trimmed.IndexOf(':', 2) >= 0)
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch
        {
            return false;
        }

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        // Reject reserved DOS device names in any path segment.
        var segments = fullPath[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            var baseName = Path.GetFileNameWithoutExtension(seg);
            if (ReservedDosNames.Contains(seg) || ReservedDosNames.Contains(baseName))
            {
                return false;
            }
        }

        if (rejectProtectedSystemPaths && ProtectedProcessDenylist.IsProtectedExecutablePath(fullPath))
        {
            return false;
        }

        if (requireFixedDrive && OperatingSystem.IsWindows())
        {
            try
            {
                var root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrWhiteSpace(root))
                {
                    return false;
                }

                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        // Reject reparse points (symlinks / directory junctions) on the target or any existing ancestor.
        if (HasReparsePointInExistingHierarchy(fullPath))
        {
            return false;
        }

        return true;
    }

    public static bool HasReparsePointInExistingHierarchy(string fullPath)
    {
        try
        {
            var current = fullPath;
            var root = Path.GetPathRoot(fullPath);

            while (!string.IsNullOrWhiteSpace(current) &&
                   !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent;
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Inspects a Windows PE DLL's Export Address Table strictly as read-only bytes in managed code.
    /// Never calls LoadLibrary / NativeLibrary.TryLoad and never executes DllMain.
    /// </summary>
    public static bool VerifyPeExportsWithoutExecution(string dllPath, IReadOnlyList<string> requiredExports)
    {
        ArgumentNullException.ThrowIfNull(requiredExports);
        if (requiredExports.Count == 0 ||
            !IsSafeLocalFilePath(dllPath, requireFixedDrive: true) ||
            !dllPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(dllPath))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var peReader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            var peHeader = peReader.PEHeaders.PEHeader;
            if (peHeader is null)
            {
                return false;
            }

            var exportDir = peHeader.ExportTableDirectory;
            if (exportDir.RelativeVirtualAddress <= 0 || exportDir.Size < 40)
            {
                return false;
            }

            if (!TryRvaToFileOffset(peReader.PEHeaders, exportDir.RelativeVirtualAddress, out var exportOffset))
            {
                return false;
            }

            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            if (exportOffset + 40 > stream.Length)
            {
                return false;
            }

            // IMAGE_EXPORT_DIRECTORY layout:
            // +24: NumberOfNames (uint32)
            // +32: AddressOfNames (uint32 RVA)
            stream.Position = exportOffset + 24;
            var numberOfNames = reader.ReadUInt32();
            stream.Position = exportOffset + 32;
            var addressOfNamesRva = reader.ReadUInt32();

            if (numberOfNames == 0 || numberOfNames > 65_536 || addressOfNamesRva == 0)
            {
                return false;
            }

            if (!TryRvaToFileOffset(peReader.PEHeaders, (int)addressOfNamesRva, out var namesTableOffset))
            {
                return false;
            }

            var remaining = new HashSet<string>(requiredExports, StringComparer.Ordinal);
            var maxTableBytes = (long)numberOfNames * 4L;
            if (namesTableOffset + maxTableBytes > stream.Length)
            {
                return false;
            }

            var nameBuffer = new List<byte>(128);
            for (uint i = 0; i < numberOfNames && remaining.Count > 0; i++)
            {
                stream.Position = namesTableOffset + (i * 4L);
                var nameRva = reader.ReadUInt32();
                if (nameRva == 0 || !TryRvaToFileOffset(peReader.PEHeaders, (int)nameRva, out var nameOffset))
                {
                    continue;
                }

                stream.Position = nameOffset;
                nameBuffer.Clear();
                while (nameBuffer.Count < 256 && stream.Position < stream.Length)
                {
                    var b = stream.ReadByte();
                    if (b <= 0)
                    {
                        break;
                    }

                    nameBuffer.Add((byte)b);
                }

                if (nameBuffer.Count > 0)
                {
                    var exportName = Encoding.ASCII.GetString(nameBuffer.ToArray());
                    remaining.Remove(exportName);
                }
            }

            return remaining.Count == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRvaToFileOffset(PEHeaders headers, int rva, out long fileOffset)
    {
        fileOffset = 0;
        var sectionIndex = headers.GetContainingSectionIndex(rva);
        if (sectionIndex < 0)
        {
            return false;
        }

        var section = headers.SectionHeaders[sectionIndex];
        var delta = (long)rva - section.VirtualAddress;
        if (delta < 0 || delta >= section.SizeOfRawData)
        {
            return false;
        }

        fileOffset = section.PointerToRawData + delta;
        return fileOffset >= 0;
    }
}
