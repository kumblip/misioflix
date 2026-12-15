using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;

namespace Jellyfin.Plugin.MisioFlix.Services;

// Only an administrator-selected, existing directory may be preferred. Never
// guess host mount paths or create a missing mount inside a container.
internal static class CatalogCacheLocation
{
    internal const long PreferredFreeBytes = 512L * 1024 * 1024;
    internal const long WriteFreeBytes = 64L * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, Lazy<string>> Locations = new();
    internal static string ForDataPath(string dataPath) => Locations.GetOrAdd(dataPath,
        path => new Lazy<string>(() => Select(path, Environment.GetEnvironmentVariable("MISIOFLIX_CATALOG_CACHE_DIR")))).Value;

    internal static string Select(string dataPath, string? preferred, Func<string,long>? freeBytes = null)
    {
        var fallback = Path.Combine(dataPath, "misioflix");
        if (string.IsNullOrWhiteSpace(preferred)) return fallback;
        try
        {
            if (!Path.IsPathFullyQualified(preferred) || !Directory.Exists(preferred)) return fallback;
            var root = Path.GetFullPath(preferred);
            if ((freeBytes ?? AvailableBytes)(root) < PreferredFreeBytes) return fallback;
            var folder = Path.Combine(root, "misioflix-catalog-cache-v1");
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return fallback;
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(folder,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using (var probe = new FileStream(Path.Combine(folder, ".probe-" + Guid.NewGuid().ToString("N")),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
            { probe.WriteByte(0); }
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return fallback; }
    }

    private static long AvailableBytes(string path)
    {
        var full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var drive = DriveInfo.GetDrives().Where(d =>
        {
            var root = Path.TrimEndingDirectorySeparator(d.RootDirectory.FullName);
            return full.Equals(root, comparison) || full.StartsWith(
                Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, comparison);
        }).OrderByDescending(d => d.RootDirectory.FullName.Length).FirstOrDefault();
        return drive?.AvailableFreeSpace ?? 0;
    }

    internal static bool CanWrite(string folder)
    {
        try { return AvailableBytes(folder) >= WriteFreeBytes; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}
