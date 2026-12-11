using System.Net;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Server;

/// <summary>
/// Configuration for the standalone SmartWeighing.Server host.
/// Enforces HTTPS for all non-loopback bindings and fails fast if an existing
/// production database is missing or uninitialized.
/// </summary>
public sealed class ServerOptions
{
    public const int DefaultHttpPort = 5175;
    public const int DefaultHttpsPort = 5443;
    public const string DefaultCertificatePasswordEnvVar = "SMARTWEIGHING_TLS_PFX_PASSWORD";

    public string ListenHost { get; init; } = "127.0.0.1";
    public int HttpPort { get; init; } = DefaultHttpPort;
    public int HttpsPort { get; init; } = DefaultHttpsPort;
    public bool UseHttps { get; init; }
    public string? CertificatePath { get; init; }
    public string CertificatePasswordEnvVar { get; init; } = DefaultCertificatePasswordEnvVar;
    public string? CertificatePassword { get; init; }
    public string? DatabasePath { get; init; }
    public bool AllowCreateDatabase { get; init; }
    public bool RequireTerminalEnrollment { get; init; }
    public bool RequireVersionOnUpdates { get; init; }
    public IReadOnlyList<string> AllowedHosts { get; init; } = [];
    public IReadOnlyList<string> AllowedOrigins { get; init; } =
    [
        "http://localhost:5173",
        "http://127.0.0.1:5173",
        "http://[::1]:5173",
    ];

    public DatabaseOptions ToDatabaseOptions() =>
        new(databasePath: string.IsNullOrWhiteSpace(DatabasePath) ? null : DatabasePath);

    public string ResolveCertificatePassword()
    {
        if (!string.IsNullOrEmpty(CertificatePassword))
            return CertificatePassword;

        var envName = string.IsNullOrWhiteSpace(CertificatePasswordEnvVar)
            ? DefaultCertificatePasswordEnvVar
            : CertificatePasswordEnvVar.Trim();

        return Environment.GetEnvironmentVariable(envName) ?? string.Empty;
    }

    public void Validate()
    {
        var host = (ListenHost ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(host))
            throw new InvalidOperationException("INVALID_SERVER_CONFIG:ListenHost is required.");

        var isLoopback = IsLoopbackListenHost(host);
        if (!UseHttps && !isLoopback)
        {
            throw new InvalidOperationException(
                $"HTTPS_REQUIRED:Non-loopback ListenHost '{host}' requires UseHttps=true and a valid PFX certificate. Plain HTTP is permitted only on 127.0.0.1.");
        }

        if (UseHttps)
        {
            if (HttpsPort is <= 0 or > 65535)
                throw new InvalidOperationException("INVALID_SERVER_CONFIG:HttpsPort must be between 1 and 65535.");

            if (string.IsNullOrWhiteSpace(CertificatePath))
                throw new InvalidOperationException("TLS_CERTIFICATE_REQUIRED:CertificatePath (PFX) is required when UseHttps is enabled.");

            if (!File.Exists(CertificatePath.Trim()))
                throw new InvalidOperationException($"TLS_CERTIFICATE_NOT_FOUND:PFX certificate file not found at '{CertificatePath}'.");
        }
        else
        {
            if (HttpPort is <= 0 or > 65535)
                throw new InvalidOperationException("INVALID_SERVER_CONFIG:HttpPort must be between 1 and 65535.");
        }

        if (!isLoopback)
        {
            if (!RequireTerminalEnrollment)
            {
                throw new InvalidOperationException(
                    $"TERMINAL_ENROLLMENT_REQUIRED:Non-loopback ListenHost '{host}' requires RequireTerminalEnrollment=true.");
            }
            if (!RequireVersionOnUpdates)
            {
                throw new InvalidOperationException(
                    $"VERSION_CONCURRENCY_REQUIRED:Non-loopback ListenHost '{host}' requires RequireVersionOnUpdates=true.");
            }
        }

        _ = ToDatabaseOptions();
    }

    public HashSet<string> BuildAllowedHostSet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in AllowedHosts)
        {
            if (!string.IsNullOrWhiteSpace(h))
                set.Add(h.Trim());
        }

        var port = UseHttps ? HttpsPort : HttpPort;
        if (IsLoopbackListenHost(ListenHost))
        {
            set.Add($"127.0.0.1:{port}");
            set.Add($"localhost:{port}");
        }
        else if (!string.IsNullOrWhiteSpace(ListenHost))
        {
            set.Add($"{ListenHost.Trim()}:{port}");
        }

        return set;
    }

    public HashSet<string> BuildAllowedOriginSet()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in AllowedOrigins)
        {
            var norm = NormalizeOrigin(o);
            if (norm is not null)
                set.Add(norm);
        }
        return set;
    }

    public static bool IsLoopbackListenHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var trimmed = host.Trim();
        if (string.Equals(trimmed, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }

    public static string? NormalizeOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        return origin.Trim().TrimEnd('/');
    }
}
