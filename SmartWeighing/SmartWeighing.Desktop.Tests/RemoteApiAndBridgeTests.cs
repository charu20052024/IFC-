using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Desktop.Remote;
using SmartWeighing.Desktop.Security;
using SmartWeighing.Server;
using ServerProgram = SmartWeighing.Server.Program;

namespace SmartWeighing.Desktop.Tests;

public sealed class RemoteApiAndBridgeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public RemoteApiAndBridgeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-remote-4-2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "remote-bridge-test.db");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks on Windows.
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static JsonElement ToJsonElement(object obj)
    {
        var json = JsonSerializer.Serialize(obj);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static async Task<JsonElement> Dispatch(IBridgeRouter router, string type, object? payload = null)
    {
        var el = ToJsonElement(payload ?? new { });
        var result = await router.DispatchAsync(type, el).ConfigureAwait(false);
        return ToJsonElement(result);
    }

    private static X509Certificate2 CreateTestCertificate(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=remote-client-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(notBefore, notAfter);
    }

    private RemoteApiClient CreateTestApi(HttpMessageHandler handler)
    {
        var secretPath = Path.Combine(_tempDir, "remote-client-test-secret.dat");
        var secretStore = new DpapiTerminalSecretStore(secretPath);
        secretStore.SaveSecret("POS-01", "test-terminal-secret");
        return new RemoteApiClient(
            new RemoteClientConfig { ServerUrl = "http://127.0.0.1:5000", TerminalId = "POS-01" },
            secretStore,
            customHandler: handler);
    }

    public void RemoteApiClient_RejectsPinnedCertificateWithHostnameMismatch()
    {
        using var certificate = CreateTestCertificate(
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var accepted = RemoteApiClient.ValidateServerCertificate(
            certificate,
            SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors,
            pin,
            now);

        AssertTrue(!accepted, "A matching pin must not override a TLS hostname mismatch.");
    }

    public void RemoteApiClient_RejectsPinnedExpiredCertificate()
    {
        using var certificate = CreateTestCertificate(
            new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var accepted = RemoteApiClient.ValidateServerCertificate(
            certificate,
            SslPolicyErrors.RemoteCertificateChainErrors,
            pin,
            now);

        AssertTrue(!accepted, "A matching pin must not override an expired certificate.");
    }

    public void RemoteApiClient_RejectsPinnedNotYetValidCertificate()
    {
        using var certificate = CreateTestCertificate(
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var accepted = RemoteApiClient.ValidateServerCertificate(
            certificate,
            SslPolicyErrors.RemoteCertificateChainErrors,
            pin,
            now);

        AssertTrue(!accepted, "A matching pin must not override a not-yet-valid certificate.");
    }

    public void RemoteApiClient_SystemCaModeRejectsUntrustedSelfSignedCertificate()
    {
        using var certificate = CreateTestCertificate(
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var accepted = RemoteApiClient.ValidateServerCertificate(
            certificate,
            SslPolicyErrors.RemoteCertificateChainErrors,
            expectedPinSha256: null,
            now);

        AssertTrue(!accepted, "System CA mode must reject an untrusted self-signed certificate.");
    }

    public void RemoteApiClient_StaleUnauthorizedResponseCannotClearNewerToken()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var requestToken = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var responseGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new CallbackHandler((request, _) =>
        {
            requestToken.TrySetResult(request.Headers.Authorization?.Parameter);
            return responseGate.Task;
        });
        using var api = CreateTestApi(handler);
        api.SetAccessToken("old-session-token");

        var requestTask = api.GetAsync("/api/protected");
        AssertEqual("old-session-token", requestToken.Task.GetAwaiter().GetResult(), "Request captures the old Bearer token.");
        api.SetAccessToken("new-login-token");
        responseGate.SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("{\"error\":\"TOKEN_EXPIRED:Session expired.\"}"),
        });

        try
        {
            requestTask.GetAwaiter().GetResult();
            throw new InvalidOperationException("Expected stale request to return 401.");
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TOKEN_EXPIRED:", StringComparison.Ordinal))
        {
        }

        AssertEqual("new-login-token", api.GetCurrentAccessToken(), "A delayed 401 must not clear a newer login token.");
    }

    public void RemoteBridgeRouter_AuthStatusUnauthenticatedClearsStaleToken()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var handler = new CallbackHandler((request, _) =>
        {
            AssertEqual("stale-session-token", request.Headers.Authorization?.Parameter, "auth.status sends the current token.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"authenticated\":false,\"needsBootstrap\":false}"),
            });
        });
        using var api = CreateTestApi(handler);
        api.SetAccessToken("stale-session-token");
        var router = new RemoteBridgeRouter(api);

        var result = Dispatch(router, "auth.status").GetAwaiter().GetResult();

        AssertTrue(!result.GetProperty("authenticated").GetBoolean(), "auth.status response remains unchanged.");
        AssertTrue(!api.HasSession, "Successful unauthenticated status clears the stored token.");
    }

    public void RemoteBridgeRouter_AuthStatusTemporaryFailurePreservesToken()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using (var handler = new CallbackHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("{\"error\":\"SERVER_ERROR:Temporary outage.\"}"),
            })))
        using (var api = CreateTestApi(handler))
        {
            api.SetAccessToken("valid-session-token");
            var router = new RemoteBridgeRouter(api);
            var failed = false;
            try
            {
                Dispatch(router, "auth.status").GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("SERVER_ERROR:", StringComparison.Ordinal))
            {
                failed = true;
            }

            AssertTrue(failed, "Temporary server failure is returned to the caller.");
            AssertEqual("valid-session-token", api.GetCurrentAccessToken(), "Temporary server failure preserves the token.");
        }

        using (var handler = new CallbackHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("Temporary network failure."))))
        using (var api = CreateTestApi(handler))
        {
            api.SetAccessToken("valid-session-token");
            var router = new RemoteBridgeRouter(api);
            var failed = false;
            try
            {
                Dispatch(router, "auth.status").GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("SERVER_UNAVAILABLE:", StringComparison.Ordinal))
            {
                failed = true;
            }

            AssertTrue(failed, "Temporary network failure is returned to the caller.");
            AssertEqual("valid-session-token", api.GetCurrentAccessToken(), "Temporary network failure preserves the token.");
        }
    }

    public void RemoteApiClient_EnforcesTlsPin_DisplayCodeHeaders_SessionClearing_AndUnavailableTimeout()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // Seed temp DB
        using (var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath)))
        {
            var owner = ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner", "Store Owner", "OwnerPass!123"));
            _ = ctx.Auth.CreateUser(
                new CreateUserInput("cashier1", "Cashier One", "CashierPass!1", new[] { "cashier" }),
                owner.User.Id);
            var pos01 = ctx.Terminals.EnrollTerminal("POS-01", "Front Counter", owner.User.Id, owner.User.Username);

            var secretPath = Path.Combine(_tempDir, "pos01-secret.dat");
            new DpapiTerminalSecretStore(secretPath).SaveSecret("POS-01", pos01.Secret);

            // Create self-signed PFX for HTTPS test
            var pfxPath = Path.Combine(_tempDir, "remote-test.pfx");
            string certPin;
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
                certPin = cert.GetCertHashString(HashAlgorithmName.SHA256);
                File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pkcs12, "PfxPass!1"));
            }

            var httpsPort = GetFreeLoopbackPort();
            using var app = ServerProgram.BuildServerApp(new ServerOptions
            {
                ListenHost = "127.0.0.1",
                HttpsPort = httpsPort,
                UseHttps = true,
                CertificatePath = pfxPath,
                CertificatePassword = "PfxPass!1",
                DatabasePath = _dbPath,
                AllowCreateDatabase = false,
                RequireTerminalEnrollment = true,
                RequireVersionOnUpdates = true,
            });
            app.StartAsync().GetAwaiter().GetResult();

            try
            {
                var secretStore = new DpapiTerminalSecretStore(secretPath);

                // 1. Wrong certificate pin must fail TLS validation
                var badPinCfg = new RemoteClientConfig
                {
                    ServerUrl = $"https://127.0.0.1:{httpsPort}",
                    TerminalId = "POS-01",
                    CertificatePinSha256 = new string('0', 64),
                };
                using (var badPinClient = new RemoteApiClient(badPinCfg, secretStore))
                {
                    var tlsFailed = false;
                    try
                    {
                        badPinClient.GetAsync("/api/auth/status", includeBearer: false).GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException ex) when (ex.Message.StartsWith("SERVER_UNAVAILABLE:", StringComparison.Ordinal))
                    {
                        tlsFailed = true;
                    }
                    AssertTrue(tlsFailed, "Mismatched TLS certificate pin must reject connection.");
                }

                // 2. Valid pinned HTTPS + display code "POS-01" works
                var goodCfg = new RemoteClientConfig
                {
                    ServerUrl = $"https://127.0.0.1:{httpsPort}",
                    TerminalId = "POS-01",
                    CertificatePinSha256 = certPin,
                };
                using (var api = new RemoteApiClient(goodCfg, secretStore))
                {
                    var router = new RemoteBridgeRouter(api);

                    // Login as Cashier -> token stays in memory, NOT returned in bridge DTO
                    var loginRes = Dispatch(router, "auth.login", new { username = "cashier1", password = "CashierPass!1" })
                        .GetAwaiter().GetResult();
                    AssertTrue(loginRes.GetProperty("authenticated").GetBoolean(), "Cashier login succeeded");
                    AssertTrue(!loginRes.TryGetProperty("accessToken", out _), "Bridge login response must never expose accessToken");
                    AssertTrue(api.HasSession, "RemoteApiClient must hold session token in memory");

                    // 403 FORBIDDEN_PERMISSION keeps Cashier session alive
                    var forbiddenThrew = false;
                    try
                    {
                        Dispatch(router, "product.save", new { product = new { name = "Blocked", category = "Seeds", unit = "kg", sellPrice = 10m } })
                            .GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException ex) when (ex.Message.StartsWith("FORBIDDEN_PERMISSION:", StringComparison.Ordinal))
                    {
                        forbiddenThrew = true;
                    }
                    AssertTrue(forbiddenThrew, "Cashier product.save must throw FORBIDDEN_PERMISSION");
                    AssertTrue(api.HasSession, "403 FORBIDDEN_PERMISSION must not clear valid Cashier session");

                    // Revoke POS-01 on server -> next request returns 403 TERMINAL_REVOKED and clears session
                    ctx.Terminals.SetTerminalActive("POS-01", false, owner.User.Id, owner.User.Username);
                    var revokedThrew = false;
                    try
                    {
                        Dispatch(router, "auth.status").GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException ex) when (ex.Message.StartsWith("TERMINAL_REVOKED:", StringComparison.Ordinal))
                    {
                        revokedThrew = true;
                    }
                    AssertTrue(revokedThrew, "Revoked terminal must throw TERMINAL_REVOKED");
                    AssertTrue(!api.HasSession, "403 TERMINAL_REVOKED must clear in-memory session token");
                }

                // 3. Invalid terminal secret throws INVALID_TERMINAL_CREDENTIALS without leaking secret
                ctx.Terminals.SetTerminalActive("POS-01", true, owner.User.Id, owner.User.Username);
                var wrongSecretPath = Path.Combine(_tempDir, "wrong-secret.dat");
                const string wrongSecret = "gwt_wrong_secret_never_leak";
                new DpapiTerminalSecretStore(wrongSecretPath).SaveSecret("POS-01", wrongSecret);
                using (var wrongClient = new RemoteApiClient(goodCfg, new DpapiTerminalSecretStore(wrongSecretPath)))
                {
                    var badTermThrew = false;
                    try
                    {
                        wrongClient.PostAsync("/api/auth/login", new { username = "owner", password = "OwnerPass!123" }, includeBearer: false)
                            .GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_TERMINAL_CREDENTIALS:", StringComparison.Ordinal))
                    {
                        AssertTrue(!ex.Message.Contains(wrongSecret, StringComparison.Ordinal), "Error must not leak secret");
                        badTermThrew = true;
                    }
                    AssertTrue(badTermThrew, "Wrong terminal secret must throw INVALID_TERMINAL_CREDENTIALS");
                }
            }
            finally
            {
                app.StopAsync().GetAwaiter().GetResult();
            }

            // 4. Server stopped -> SERVER_UNAVAILABLE
            var closedCfg = new RemoteClientConfig
            {
                ServerUrl = $"https://127.0.0.1:{httpsPort}",
                TerminalId = "POS-01",
                CertificatePinSha256 = certPin,
            };
            using (var downClient = new RemoteApiClient(closedCfg, new DpapiTerminalSecretStore(secretPath)))
            {
                var downThrew = false;
                try
                {
                    downClient.GetAsync("/api/auth/status", includeBearer: false).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException ex) when (ex.Message.StartsWith("SERVER_UNAVAILABLE:", StringComparison.Ordinal))
                {
                    downThrew = true;
                }
                AssertTrue(downThrew, "Unreachable server must throw SERVER_UNAVAILABLE");
            }

            // 5. Timeout handling -> SERVER_TIMEOUT
            using var slowClient = new RemoteApiClient(
                new RemoteClientConfig { ServerUrl = $"http://127.0.0.1:{httpsPort}", TerminalId = "POS-01" },
                new DpapiTerminalSecretStore(secretPath),
                timeout: TimeSpan.FromMilliseconds(25),
                customHandler: new SlowFakeHandler());
            var timeoutThrew = false;
            try
            {
                slowClient.GetAsync("/api/auth/status", includeBearer: false).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("SERVER_TIMEOUT:", StringComparison.Ordinal))
            {
                timeoutThrew = true;
            }
            AssertTrue(timeoutThrew, "Slow server must throw SERVER_TIMEOUT");
        }
    }

    public void RemoteBridgeRouter_MapsAllDomains_EnforcesVersioning_Idempotency_AndPreservesBridgeShapes()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var port = GetFreeLoopbackPort();
        var secretPath = Path.Combine(_tempDir, "all-domains-secret.dat");

        // Start server with AllowCreateDatabase=true for bootstrapOwner test first
        using var app = ServerProgram.BuildServerApp(new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = true,
            RequireTerminalEnrollment = false,
            RequireVersionOnUpdates = true,
        });
        app.StartAsync().GetAwaiter().GetResult();
        try
        {
            // Bootstrap owner via RemoteBridgeRouter (unenrolled initial setup)
            var bootSecretStore = new DpapiTerminalSecretStore(secretPath);
            bootSecretStore.SaveSecret("POS-01", "gwt_bootstrap_placeholder");
            using var bootApi = new RemoteApiClient(
                new RemoteClientConfig { ServerUrl = $"http://127.0.0.1:{port}", TerminalId = "POS-01" },
                bootSecretStore);
            var bootRouter = new RemoteBridgeRouter(bootApi);

            var statusBefore = Dispatch(bootRouter, "auth.status").GetAwaiter().GetResult();
            AssertTrue(statusBefore.GetProperty("needsBootstrap").GetBoolean(), "needsBootstrap true before setup");

            var bootRes = Dispatch(bootRouter, "auth.bootstrapOwner", new
            {
                username = "owner",
                displayName = "Owner Name",
                password = "OwnerPass!123",
            }).GetAwaiter().GetResult();
            AssertTrue(bootRes.GetProperty("authenticated").GetBoolean(), "Bootstrap authenticates owner");
            AssertTrue(!bootRes.TryGetProperty("accessToken", out _), "Bootstrap bridge DTO must not expose accessToken");
            var recoveryKey = bootRes.GetProperty("recoveryKey").GetString()!;

            // Enroll POS-01 & POS-02 via terminal.* bridge commands
            var pos01Enroll = Dispatch(bootRouter, "terminal.enroll", new { code = "POS-01", name = "Main POS" })
                .GetAwaiter().GetResult();
            var pos01Secret = pos01Enroll.GetProperty("secret").GetString()!;
            bootSecretStore.SaveSecret("POS-01", pos01Secret);

            var pos02Enroll = Dispatch(bootRouter, "terminal.enroll", new { code = "POS-02", name = "Second POS" })
                .GetAwaiter().GetResult();
            var pos02Id = pos02Enroll.GetProperty("terminal").GetProperty("id").GetString()!;
            _ = Dispatch(bootRouter, "terminal.setActive", new { id = pos02Id, isActive = false }).GetAwaiter().GetResult();
            _ = Dispatch(bootRouter, "terminal.rotateSecret", new { id = pos02Id }).GetAwaiter().GetResult();
            var termList = Dispatch(bootRouter, "terminal.list").GetAwaiter().GetResult();
            AssertTrue(termList.GetProperty("terminals").GetArrayLength() >= 2, "terminal.list returns enrolled terminals");

            // Test resetOwnerPassword + logout
            var resetRes = Dispatch(bootRouter, "auth.resetOwnerPassword", new
            {
                username = "owner",
                recoveryKey,
                newPassword = "OwnerPass!456",
            }).GetAwaiter().GetResult();
            AssertTrue(resetRes.GetProperty("ok").GetBoolean(), "auth.resetOwnerPassword succeeds");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }

        // Restart server with RequireTerminalEnrollment = true & RequireVersionOnUpdates = true
        var port2 = GetFreeLoopbackPort();
        using var app2 = ServerProgram.BuildServerApp(new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port2,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = false,
            RequireTerminalEnrollment = true,
            RequireVersionOnUpdates = true,
        });
        app2.StartAsync().GetAwaiter().GetResult();
        try
        {
            var secretStore = new DpapiTerminalSecretStore(secretPath);
            using var api = new RemoteApiClient(
                new RemoteClientConfig { ServerUrl = $"http://127.0.0.1:{port2}", TerminalId = "POS-01" },
                secretStore);
            var router = new RemoteBridgeRouter(api);

            // auth.login -> auth.listRoles -> auth.createUser (with PIN) -> auth.setUserActive -> auth.setUserRoles -> auth.resetPassword -> auth.listUsers -> auth.verifyPin -> auth.listAuditEvents
            _ = Dispatch(router, "auth.login", new { username = "owner", password = "OwnerPass!456" }).GetAwaiter().GetResult();
            var roles = Dispatch(router, "auth.listRoles").GetAwaiter().GetResult();
            AssertTrue(roles.GetProperty("roles").GetArrayLength() >= 6, "auth.listRoles");

            var createdUser = Dispatch(router, "auth.createUser", new
            {
                username = "mgr1",
                displayName = "Manager 1",
                password = "MgrPass!123",
                pin = "4321",
                roleCodes = new[] { "manager" },
            }).GetAwaiter().GetResult();
            var mgrId = createdUser.GetProperty("user").GetProperty("id").GetString()!;
            _ = Dispatch(router, "auth.setUserActive", new { userId = mgrId, isActive = true }).GetAwaiter().GetResult();
            _ = Dispatch(router, "auth.setUserRoles", new { userId = mgrId, roleCodes = new[] { "manager" } }).GetAwaiter().GetResult();
            _ = Dispatch(router, "auth.resetPassword", new { userId = mgrId, newPassword = "MgrPass!456" }).GetAwaiter().GetResult();
            _ = Dispatch(router, "auth.listUsers").GetAwaiter().GetResult();
            _ = Dispatch(router, "auth.listAuditEvents", new { limit = 10 }).GetAwaiter().GetResult();

            var pinRes = Dispatch(router, "auth.verifyPin", new { username = "mgr1", pin = "4321" }).GetAwaiter().GetResult();
            AssertTrue(pinRes.GetProperty("authenticated").GetBoolean(), "auth.verifyPin succeeds");
            AssertTrue(!pinRes.TryGetProperty("accessToken", out _), "auth.verifyPin DTO must not expose accessToken");

            // Switch back to Owner for full domain coverage
            _ = Dispatch(router, "auth.login", new { username = "owner", password = "OwnerPass!456" }).GetAwaiter().GetResult();

            // product.*
            _ = Dispatch(router, "product.nextCodes", new { category = "Fruits" }).GetAwaiter().GetResult();
            var prodCreate = Dispatch(router, "product.save", new
            {
                product = new
                {
                    name = "Bridge Mango",
                    category = "Fruits",
                    sku = "FRU011",
                    plu = "9011",
                    sellPrice = 100m,
                    pricingBaseQty = 1m,
                    unit = "kg",
                    taxRate = 0m,
                    taxInclusive = false,
                    batchTracking = false,
                    expiryTracking = false,
                    isActive = true,
                },
            }).GetAwaiter().GetResult();
            var prodId = prodCreate.GetProperty("product").GetProperty("id").GetString()!;

            // Stale expectedVersion -> 409 CONFLICT_VERSION
            var staleProdThrew = false;
            try
            {
                Dispatch(router, "product.save", new
                {
                    expectedVersion = 99,
                    product = new
                    {
                        id = prodId,
                        name = "Bridge Mango Updated",
                        category = "Fruits",
                        sku = "FRU011",
                        plu = "9011",
                        sellPrice = 110m,
                        pricingBaseQty = 1m,
                        unit = "kg",
                        isActive = true,
                    },
                }).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("CONFLICT_VERSION:", StringComparison.Ordinal))
            {
                staleProdThrew = true;
            }
            AssertTrue(staleProdThrew, "Stale product.save must throw CONFLICT_VERSION");

            _ = Dispatch(router, "product.save", new
            {
                expectedVersion = 1,
                product = new
                {
                    id = prodId,
                    name = "Bridge Mango Updated",
                    category = "Fruits",
                    sku = "FRU011",
                    plu = "9011",
                    sellPrice = 110m,
                    pricingBaseQty = 1m,
                    unit = "kg",
                    taxRate = 0m,
                    taxInclusive = false,
                    batchTracking = false,
                    expiryTracking = false,
                    isActive = true,
                },
            }).GetAwaiter().GetResult();
            _ = Dispatch(router, "product.checkConflicts", new { sku = "FRU011", plu = "9011", excludeId = prodId }).GetAwaiter().GetResult();
            _ = Dispatch(router, "product.list", new { status = "active" }).GetAwaiter().GetResult();

            // Create & delete a disposable product
            var tempProd = Dispatch(router, "product.save", new
            {
                product = new { name = "Temp Item", category = "Fruits", sku = "FRU012", plu = "9012", sellPrice = 20m, pricingBaseQty = 1m, unit = "kg", isActive = true },
            }).GetAwaiter().GetResult();
            var tempProdId = tempProd.GetProperty("product").GetProperty("id").GetString()!;
            _ = Dispatch(router, "product.delete", new { id = tempProdId, expectedVersion = 1 }).GetAwaiter().GetResult();

            // supplier.* & purchase.*
            var sup = Dispatch(router, "supplier.save", new
            {
                code = "SUP-RB1",
                name = "Remote Bridge Supplier",
                idempotencyKey = "rb-sup-1",
            }).GetAwaiter().GetResult();
            var supId = sup.GetProperty("supplier").GetProperty("id").GetString()!;
            _ = Dispatch(router, "supplier.list").GetAwaiter().GetResult();

            var draft1 = Dispatch(router, "purchase.saveDraft", new
            {
                draft = new
                {
                    supplierId = supId,
                    supplierInvoiceNo = "INV-RB-1",
                    invoiceDate = "2026-05-01",
                    receivedDate = "2026-05-01",
                    taxMode = "exclusive",
                    discount = 0m,
                    idempotencyKey = "rb-draft-1",
                    items = new[] { new { productId = prodId, orderedQty = 5m, receivedQty = 5m, unitCost = 60m, taxRate = 0m } },
                },
            }).GetAwaiter().GetResult();
            var draft1Id = draft1.GetProperty("receipt").GetProperty("id").GetString()!;

            // Idempotent replay of same draft
            var draft1Replay = Dispatch(router, "purchase.saveDraft", new
            {
                draft = new
                {
                    supplierId = supId,
                    supplierInvoiceNo = "INV-RB-1",
                    invoiceDate = "2026-05-01",
                    receivedDate = "2026-05-01",
                    taxMode = "exclusive",
                    discount = 0m,
                    idempotencyKey = "rb-draft-1",
                    items = new[] { new { productId = prodId, orderedQty = 5m, receivedQty = 5m, unitCost = 60m, taxRate = 0m } },
                },
            }).GetAwaiter().GetResult();
            AssertEqual(draft1Id, draft1Replay.GetProperty("receipt").GetProperty("id").GetString()!, "Idempotent draft replay");

            _ = Dispatch(router, "purchase.saveDraft", new
            {
                draft = new
                {
                    id = draft1Id,
                    expectedVersion = 1,
                    supplierId = supId,
                    supplierInvoiceNo = "INV-RB-1",
                    invoiceDate = "2026-05-01",
                    receivedDate = "2026-05-01",
                    taxMode = "exclusive",
                    discount = 0m,
                    notes = "Updated",
                    items = new[] { new { productId = prodId, orderedQty = 5m, receivedQty = 5m, unitCost = 60m, taxRate = 0m } },
                },
            }).GetAwaiter().GetResult();
            _ = Dispatch(router, "purchase.confirm", new { id = draft1Id, expectedVersion = 2 }).GetAwaiter().GetResult();
            _ = Dispatch(router, "purchase.list").GetAwaiter().GetResult();
            var missingRec = Dispatch(router, "purchase.get", new { id = "grn-missing" }).GetAwaiter().GetResult();
            AssertEqual(JsonValueKind.Null, missingRec.GetProperty("receipt").ValueKind, "Missing purchase.get returns null receipt");

            var draft2 = Dispatch(router, "purchase.saveDraft", new
            {
                draft = new
                {
                    supplierId = supId,
                    supplierInvoiceNo = "INV-RB-2",
                    invoiceDate = "2026-05-01",
                    receivedDate = "2026-05-01",
                    taxMode = "exclusive",
                    discount = 0m,
                    items = new[] { new { productId = prodId, orderedQty = 1m, receivedQty = 1m, unitCost = 60m, taxRate = 0m } },
                },
            }).GetAwaiter().GetResult();
            var draft2Id = draft2.GetProperty("receipt").GetProperty("id").GetString()!;
            _ = Dispatch(router, "purchase.cancelDraft", new { id = draft2Id, expectedVersion = 1 }).GetAwaiter().GetResult();

            // inventory.*
            _ = Dispatch(router, "inventory.postOpeningStock", new
            {
                requestId = "rb-open-1",
                productId = prodId,
                quantity = 5m,
                unitCost = 60m,
                reason = "Opening",
            }).GetAwaiter().GetResult();
            _ = Dispatch(router, "inventory.listOpeningMovements", new { productId = prodId, limit = 10 }).GetAwaiter().GetResult();
            _ = Dispatch(router, "inventory.listBalances", new { productId = prodId }).GetAwaiter().GetResult();
            _ = Dispatch(router, "inventory.listMovements", new { productId = prodId, limit = 10 }).GetAwaiter().GetResult();
            _ = Dispatch(router, "inventory.postAdjustment", new
            {
                requestId = "rb-adj-1",
                productId = prodId,
                movementType = "adjustment",
                quantity = -1m,
                reason = "Count check",
            }).GetAwaiter().GetResult();

            // pos.*
            var shiftOpen = Dispatch(router, "pos.openShift", new
            {
                idempotencyKey = "rb-shf-1",
                openingCash = 500m,
                notes = "Start",
            }).GetAwaiter().GetResult();
            var shiftId = shiftOpen.GetProperty("shift").GetProperty("id").GetString()!;
            _ = Dispatch(router, "pos.getActiveShift").GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.recordCashMovement", new
            {
                shiftId,
                idempotencyKey = "rb-cmov-1",
                movementType = "cash_in",
                amount = 50m,
                reason = "Float",
            }).GetAwaiter().GetResult();

            var held = Dispatch(router, "pos.holdBill", new
            {
                heldBill = new
                {
                    idempotencyKey = "rb-hb-1",
                    paymentMethod = "cash",
                    lines = new[] { new { productId = prodId, quantity = 1m } },
                },
            }).GetAwaiter().GetResult();
            var heldId = held.GetProperty("heldBill").GetProperty("id").GetString()!;
            _ = Dispatch(router, "pos.listHeldBills").GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.getHeldBill", new { id = heldId }).GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.discardHeldBill", new { id = heldId, expectedVersion = 1 }).GetAwaiter().GetResult();

            var sale = Dispatch(router, "pos.checkout", new
            {
                idempotencyKey = "rb-sale-1",
                customerId = "walk-in",
                customerName = "Walk-in",
                discountPercent = 0,
                paymentMethod = "cash",
                receivedAmount = 200m,
                items = new[] { new { productId = prodId, quantity = 1m } },
            }).GetAwaiter().GetResult();
            var saleObj = sale.GetProperty("sale");
            var saleId = saleObj.GetProperty("id").GetString()!;
            var saleLineId = saleObj.GetProperty("lines")[0].GetProperty("id").GetString()!;

            _ = Dispatch(router, "pos.listSales", new { limit = 10 }).GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.getSale", new { id = saleId }).GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.postReturn", new
            {
                idempotencyKey = "rb-ret-1",
                saleId,
                refundMethod = "cash",
                lines = new[] { new { saleLineId, quantity = 0.5m, condition = "resellable", reason = "Returned" } },
            }).GetAwaiter().GetResult();

            _ = Dispatch(router, "pos.closeShift", new
            {
                shiftId,
                idempotencyKey = "rb-shf-close-1",
                countedCash = 605m,
            }).GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.listShifts", new { limit = 10 }).GetAwaiter().GetResult();
            _ = Dispatch(router, "pos.getShift", new { id = shiftId }).GetAwaiter().GetResult();

            var logoutRes = Dispatch(router, "auth.logout").GetAwaiter().GetResult();
            AssertTrue(!logoutRes.GetProperty("authenticated").GetBoolean(), "auth.logout clears session");
            AssertTrue(!api.HasSession, "RemoteApiClient clears token after logout");
        }
        finally
        {
            app2.StopAsync().GetAwaiter().GetResult();
        }
    }

    private sealed class SlowFakeHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class CallbackHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

        public CallbackHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            _send = send;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            _send(request, cancellationToken);
    }
}
