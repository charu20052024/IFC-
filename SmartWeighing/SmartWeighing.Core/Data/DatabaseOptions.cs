using System.IO;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Configuration for the authoritative local SQLite database host.
/// Enforces local NTFS/filesystem storage and rejects UNC or mapped
/// network-share paths when WAL mode is enabled.
/// </summary>
public sealed record DatabaseOptions
{
    public string DatabasePath { get; }
    public int BusyTimeoutMs { get; }
    public bool EnableWal { get; }

    public DatabaseOptions(
        string? databasePath = null,
        int busyTimeoutMs = 5000,
        bool enableWal = true)
    {
        var resolvedPath = string.IsNullOrWhiteSpace(databasePath)
            ? GetDefaultDatabasePath()
            : databasePath.Trim();

        if (busyTimeoutMs < 0)
            throw new ArgumentOutOfRangeException(nameof(busyTimeoutMs), "Busy timeout cannot be negative.");

        ValidateLocalDatabasePath(resolvedPath);

        DatabasePath = Path.GetFullPath(resolvedPath);
        BusyTimeoutMs = busyTimeoutMs;
        EnableWal = enableWal;
    }

    public static string GetDefaultDatabasePath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SmartWeighing");
        return Path.Combine(dir, "weighpos.db");
    }

    public static void ValidateLocalDatabasePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Database path is required.", nameof(path));

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"NETWORK_SHARE_NOT_SUPPORTED: SQLite WAL databases cannot be hosted on UNC network share '{trimmed}'. Use a local disk path.");
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsUnc)
        {
            throw new InvalidOperationException(
                $"NETWORK_SHARE_NOT_SUPPORTED: SQLite WAL databases cannot be hosted on UNC network share '{trimmed}'. Use a local disk path.");
        }

        var fullPath = Path.GetFullPath(trimmed);
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrWhiteSpace(root))
        {
            if (root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"NETWORK_SHARE_NOT_SUPPORTED: SQLite WAL databases cannot be hosted on network path '{trimmed}'. Use a local disk path.");
            }

            try
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType == DriveType.Network)
                {
                    throw new InvalidOperationException(
                        $"NETWORK_SHARE_NOT_SUPPORTED: SQLite WAL databases cannot be hosted on mapped network drive '{root}'. Use a local disk path.");
                }
            }
            catch (ArgumentException)
            {
                // Non-drive roots (e.g. relative/POSIX paths) are allowed if not UNC.
            }
        }
    }
}
