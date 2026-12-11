using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Security;

namespace SmartWeighing.Desktop.Remote;

/// <summary>
/// Typed HTTPS client for communicating with SmartWeighing.Server.
/// Loads terminal credentials from DpapiTerminalSecretStore, keeps user Bearer
/// tokens strictly in memory, enforces TLS pinning / system CA validation, and
/// fails closed without silent retries when the server is unavailable.
/// </summary>
public sealed class RemoteApiClient : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly RemoteClientConfig _config;
    private readonly string _terminalSecret;
    private readonly HttpClient _http;
    private readonly object _tokenLock = new();
    private string? _accessToken;

    public RemoteApiClient(
        RemoteClientConfig config,
        DpapiTerminalSecretStore secretStore,
        TimeSpan? timeout = null,
        HttpMessageHandler? customHandler = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(secretStore);

        config.Validate();
        _config = config;
        _terminalSecret = secretStore.LoadSecret(config.TerminalId);

        var handler = customHandler ?? CreatePinnedHandler(config);
        _http = new HttpClient(handler, disposeHandler: customHandler is null)
        {
            BaseAddress = new Uri(config.ServerUrl.Trim().TrimEnd('/') + "/"),
            Timeout = timeout ?? DefaultTimeout,
        };
    }

    public string TerminalId => _config.TerminalId;

    public bool HasSession
    {
        get
        {
            lock (_tokenLock)
                return !string.IsNullOrEmpty(_accessToken);
        }
    }

    public string? GetCurrentAccessToken()
    {
        lock (_tokenLock)
            return _accessToken;
    }

    public void SetAccessToken(string? token)
    {
        lock (_tokenLock)
        {
            _accessToken = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }
    }

    public void ClearAccessToken()
    {
        lock (_tokenLock)
        {
            _accessToken = null;
        }
    }

    public bool ClearAccessTokenIfMatches(string? expectedToken)
    {
        if (string.IsNullOrEmpty(expectedToken))
            return false;

        lock (_tokenLock)
        {
            if (!string.Equals(_accessToken, expectedToken, StringComparison.Ordinal))
                return false;

            _accessToken = null;
            return true;
        }
    }

    public Task<JsonElement> GetAsync(
        string relativePath,
        bool includeBearer = true,
        CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, relativePath, body: null, includeBearer: includeBearer, cancellationToken: cancellationToken);

    public Task<JsonElement> PostAsync(
        string relativePath,
        object? body = null,
        bool includeBearer = true,
        CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, relativePath, body: body ?? new { }, includeBearer: includeBearer, cancellationToken: cancellationToken);

    public Task<JsonElement> PutAsync(
        string relativePath,
        object body,
        bool includeBearer = true,
        CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, relativePath, body: body, includeBearer: includeBearer, cancellationToken: cancellationToken);

    public Task<JsonElement> DeleteAsync(
        string relativePath,
        object? body = null,
        bool includeBearer = true,
        CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, relativePath, body: body, includeBearer: includeBearer, cancellationToken: cancellationToken);

    public Task<JsonElement> GetAuthStatusAsync(CancellationToken cancellationToken = default) =>
        SendCoreAsync(
            HttpMethod.Get,
            "/api/auth/status",
            body: null,
            includeBearer: true,
            cancellationToken,
            clearTokenWhenUnauthenticated: true);

    public Task<JsonElement> SendAsync(
        HttpMethod method,
        string relativePath,
        object? body = null,
        bool includeBearer = true,
        CancellationToken cancellationToken = default) =>
        SendCoreAsync(method, relativePath, body, includeBearer, cancellationToken, clearTokenWhenUnauthenticated: false);

    private async Task<JsonElement> SendCoreAsync(
        HttpMethod method,
        string relativePath,
        object? body,
        bool includeBearer,
        CancellationToken cancellationToken,
        bool clearTokenWhenUnauthenticated)
    {
        var path = (relativePath ?? string.Empty).TrimStart('/');
        using var req = new HttpRequestMessage(method, path);

        req.Headers.TryAddWithoutValidation("X-Terminal-Id", _config.TerminalId.Trim());
        req.Headers.TryAddWithoutValidation("X-Terminal-Secret", _terminalSecret);

        string? sentToken = null;
        if (includeBearer)
        {
            lock (_tokenLock)
            {
                sentToken = _accessToken;
            }

            if (!string.IsNullOrEmpty(sentToken))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sentToken);
        }

        if (body is not null)
        {
            var json = body is JsonElement je
                ? je.GetRawText()
                : body is string s
                    ? s
                    : JsonSerializer.Serialize(body);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        else if (method == HttpMethod.Post || method == HttpMethod.Put)
        {
            req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            // Never automatically retry requests so non-idempotent writes fail safely.
            response = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("SERVER_TIMEOUT:Central server request timed out.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("SERVER_UNAVAILABLE:Central server is unreachable. Operations are blocked until connection is restored.");
        }

        using (response)
        {
            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                if (string.IsNullOrWhiteSpace(rawBody))
                    return ParseEmptyObject();

                using var doc = JsonDocument.Parse(rawBody);
                var result = doc.RootElement.Clone();
                if (clearTokenWhenUnauthenticated &&
                    sentToken is not null &&
                    result.ValueKind == JsonValueKind.Object &&
                    result.TryGetProperty("authenticated", out var authenticated) &&
                    authenticated.ValueKind == JsonValueKind.False)
                {
                    ClearAccessTokenIfMatches(sentToken);
                }

                return result;
            }

            var domainError = TryExtractDomainError(rawBody, response.StatusCode);

            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                (response.StatusCode == HttpStatusCode.Forbidden &&
                 !domainError.StartsWith("FORBIDDEN_PERMISSION:", StringComparison.Ordinal)))
            {
                ClearAccessTokenIfMatches(sentToken);
            }

            throw new InvalidOperationException(domainError);
        }
    }

    public void Dispose() => _http.Dispose();

    private static HttpClientHandler CreatePinnedHandler(RemoteClientConfig config)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
        };

        var expectedPin = config.NormalizedCertificatePinSha256;
        handler.ServerCertificateCustomValidationCallback = (_, certificate, _, sslPolicyErrors) =>
            ValidateServerCertificate(certificate, sslPolicyErrors, expectedPin);

        return handler;
    }

    internal static bool ValidateServerCertificate(
        X509Certificate? certificate,
        SslPolicyErrors sslPolicyErrors,
        string? expectedPinSha256,
        DateTime? utcNowOverride = null)
    {
        if (certificate is null)
            return false;

        if (!string.IsNullOrEmpty(expectedPinSha256))
        {
            if ((sslPolicyErrors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0 ||
                (sslPolicyErrors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0)
            {
                return false;
            }

            X509Certificate2? ownedCert2 = null;
            try
            {
                var cert2 = certificate as X509Certificate2 ?? (ownedCert2 = new X509Certificate2(certificate));
                var nowUtc = utcNowOverride ?? DateTime.UtcNow;
                if (nowUtc < cert2.NotBefore.ToUniversalTime() || nowUtc > cert2.NotAfter.ToUniversalTime())
                    return false;

                var actualPin = cert2.GetCertHashString(HashAlgorithmName.SHA256);
                var expectedBytes = Encoding.ASCII.GetBytes(expectedPinSha256);
                var actualBytes = Encoding.ASCII.GetBytes(actualPin.ToUpperInvariant());
                return expectedBytes.Length == actualBytes.Length &&
                       CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
            }
            finally
            {
                ownedCert2?.Dispose();
            }
        }

        return sslPolicyErrors == SslPolicyErrors.None;
    }

    private static string TryExtractDomainError(string rawBody, HttpStatusCode statusCode)
    {
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                using var doc = JsonDocument.Parse(rawBody);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out var errEl) &&
                    errEl.ValueKind == JsonValueKind.String)
                {
                    var msg = errEl.GetString();
                    if (!string.IsNullOrWhiteSpace(msg))
                        return msg;
                }
            }
            catch (JsonException)
            {
                // Ignore non-JSON error body and return sanitized status fallback below.
            }
        }

        return (int)statusCode >= 500
            ? $"SERVER_ERROR:Central server returned HTTP {(int)statusCode}."
            : $"HTTP_ERROR:Request failed with HTTP {(int)statusCode}.";
    }

    private static JsonElement ParseEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}
