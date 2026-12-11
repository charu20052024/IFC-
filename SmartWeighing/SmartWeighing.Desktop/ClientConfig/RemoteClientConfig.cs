using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartWeighing.Desktop.ClientConfig;

/// <summary>
/// Non-secret remote client configuration stored in %LOCALAPPDATA%\SmartWeighing\terminal-client.json.
/// Terminal secrets are never stored in this file (see DpapiTerminalSecretStore).
/// </summary>
public sealed class RemoteClientConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public string ServerUrl { get; init; } = string.Empty;
    public string TerminalId { get; init; } = string.Empty;
    public string? CertificatePinSha256 { get; init; }
    public bool AllowSystemCaTrust { get; init; }

    public static string GetDefaultFilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "SmartWeighing", "terminal-client.json");
    }

    public static RemoteClientConfig LoadRequired(string? filePath = null)
    {
        var resolved = string.IsNullOrWhiteSpace(filePath)
            ? GetDefaultFilePath()
            : Path.GetFullPath(filePath.Trim());

        if (!File.Exists(resolved))
            throw new InvalidOperationException($"REMOTE_CONFIG_MISSING:Remote client configuration was not found at '{resolved}'.");

        RemoteClientConfig? config;
        try
        {
            var json = File.ReadAllText(resolved, Encoding.UTF8);
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("INVALID_REMOTE_CONFIG:Configuration root must be a JSON object.");

                if (ContainsSecretProperty(doc.RootElement))
                    throw new InvalidOperationException("INVALID_REMOTE_CONFIG:Terminal secrets must not be stored in terminal-client.json.");
            }

            config = JsonSerializer.Deserialize<RemoteClientConfig>(json, JsonOptions);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("INVALID_REMOTE_CONFIG:Failed to read terminal-client.json.", ex);
        }

        if (config is null)
            throw new InvalidOperationException("INVALID_REMOTE_CONFIG:Configuration cannot be null.");

        config.Validate();
        return config;
    }

    public void Save(string? filePath = null)
    {
        Validate();
        var resolved = string.IsNullOrWhiteSpace(filePath)
            ? GetDefaultFilePath()
            : Path.GetFullPath(filePath.Trim());

        var normalized = new RemoteClientConfig
        {
            ServerUrl = ServerUrl.Trim().TrimEnd('/'),
            TerminalId = TerminalId.Trim(),
            CertificatePinSha256 = NormalizeThumbprint(CertificatePinSha256),
            AllowSystemCaTrust = AllowSystemCaTrust,
        };

        var dir = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = resolved + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, JsonOptions), Encoding.UTF8);
            File.Move(tempPath, resolved, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore temp cleanup */ }
            }
        }
    }

    public void Validate()
    {
        var rawUrl = (ServerUrl ?? string.Empty).Trim();
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("INVALID_SERVER_URL:ServerUrl must be a valid absolute URL.");

        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "INVALID_SERVER_URL:ServerUrl must be a server origin without embedded credentials, path, query, or fragment.");
        }

        var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!isHttp && !isHttps)
            throw new InvalidOperationException("INVALID_SERVER_URL:ServerUrl must use https:// (or http:// on loopback only).");

        var isLoopback = IsLoopbackHost(uri.Host);
        if (isHttp && !isLoopback)
            throw new InvalidOperationException($"HTTPS_REQUIRED:Non-loopback ServerUrl '{rawUrl}' must use https://.");

        if (string.IsNullOrWhiteSpace(TerminalId))
            throw new InvalidOperationException("INVALID_TERMINAL_ID:TerminalId is required in RemoteClientConfig.");

        var normalizedPin = NormalizeThumbprint(CertificatePinSha256);
        if (!string.IsNullOrEmpty(CertificatePinSha256))
        {
            if (normalizedPin is null || normalizedPin.Length != 64 || !IsAllHex(normalizedPin))
            {
                throw new InvalidOperationException(
                    "INVALID_CERTIFICATE_PIN:CertificatePinSha256 must be a 64-character hexadecimal SHA-256 thumbprint.");
            }
        }

        if (isHttps && !isLoopback && string.IsNullOrEmpty(normalizedPin) && !AllowSystemCaTrust)
        {
            throw new InvalidOperationException(
                "TLS_TRUST_REQUIRED:Non-loopback HTTPS ServerUrl requires CertificatePinSha256 or AllowSystemCaTrust=true.");
        }
    }

    [JsonIgnore]
    public string? NormalizedCertificatePinSha256 => NormalizeThumbprint(CertificatePinSha256);

    public static string? NormalizeThumbprint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is ':' or ' ' or '-' or '\t')
                continue;
            sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var trimmed = host.Trim();
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static bool IsAllHex(string value)
    {
        foreach (var ch in value)
        {
            var isHex = ch is (>= '0' and <= '9') or (>= 'A' and <= 'F');
            if (!isHex) return false;
        }
        return true;
    }

    private static bool ContainsSecretProperty(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Any(property =>
                property.Name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
                ContainsSecretProperty(property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Any(ContainsSecretProperty),
            _ => false,
        };
    }
}
