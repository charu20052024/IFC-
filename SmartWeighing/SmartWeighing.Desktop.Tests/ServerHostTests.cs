using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server;
using ServerProgram = SmartWeighing.Server.Program;

namespace SmartWeighing.Desktop.Tests;

public sealed class ServerHostTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public ServerHostTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-server-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-server.db");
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

    private static HttpClient CreateClient(string baseUrl, bool allowSelfSigned = false)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
        };
        if (allowSelfSigned)
        {
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        }
        return new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
    }

    private static StringContent JsonBody(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    public void Server_FailsFast_WhenProductionDatabaseMissingOrInvalid_AndRejectsNonLoopbackPlainHttp()
    {
        var missingDb = Path.Combine(_tempDir, "does-not-exist.db");
        var missingOpts = new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = GetFreeLoopbackPort(),
            UseHttps = false,
            DatabasePath = missingDb,
            AllowCreateDatabase = false,
        };

        var missingThrew = false;
        try
        {
            _ = ServerProgram.BuildServerApp(missingOpts);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("DATABASE_NOT_FOUND", StringComparison.Ordinal))
        {
            missingThrew = true;
        }
        AssertTrue(missingThrew, "Server must fail fast when configured database is missing.");
        AssertTrue(!File.Exists(missingDb), "Server must never create an empty replacement database file.");

        // Create an empty/invalid SQLite file with no schema_migrations.
        var emptyDb = Path.Combine(_tempDir, "empty-invalid.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = emptyDb, Pooling = false }.ToString()))
        {
            conn.Open();
        }

        var invalidOpts = new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = GetFreeLoopbackPort(),
            UseHttps = false,
            DatabasePath = emptyDb,
            AllowCreateDatabase = false,
        };

        var invalidThrew = false;
        try
        {
            _ = ServerProgram.BuildServerApp(invalidOpts);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("DATABASE_SCHEMA_INVALID", StringComparison.Ordinal))
        {
            invalidThrew = true;
        }
        AssertTrue(invalidThrew, "Server must fail fast when database lacks expected schema.");

        // Non-loopback binding without HTTPS must fail validation.
        var nonLoopbackOpts = new ServerOptions
        {
            ListenHost = "0.0.0.0",
            HttpPort = 5175,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = true,
        };
        var httpsRequiredThrew = false;
        try
        {
            nonLoopbackOpts.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTPS_REQUIRED", StringComparison.Ordinal))
        {
            httpsRequiredThrew = true;
        }
        AssertTrue(httpsRequiredThrew, "Non-loopback bindings must require HTTPS.");

        // HTTPS without PFX CertificatePath must fail validation.
        var noCertOpts = new ServerOptions
        {
            ListenHost = "0.0.0.0",
            HttpsPort = ServerOptions.DefaultHttpsPort,
            UseHttps = true,
            CertificatePath = "",
            DatabasePath = _dbPath,
        };
        var certThrew = false;
        try
        {
            noCertOpts.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("TLS_CERTIFICATE_REQUIRED", StringComparison.Ordinal))
        {
            certThrew = true;
        }
        AssertTrue(certThrew, "UseHttps=true must require CertificatePath.");
    }

    public void Server_HealthReportsStandaloneServer_AndPreservesExistingDbOwnerAndSequences()
    {
        string productId;
        using (var seedCtx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath)))
        {
            var prod = seedCtx.Products.Save(new JsonObject
            {
                ["nameEn"] = "Server Tomato",
                ["shortLabel"] = "TOMATO",
                ["category"] = "Vegetables",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["purchaseCost"] = 40.0,
                ["sellingPrice"] = 60.0,
                ["isActive"] = true,
            });
            productId = prod["id"]!.GetValue<string>();

            var boot = seedCtx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner_srv", "Server Owner", "OwnerSrv!2026"));
            var ownerActor = new AuthenticatedActor(
                boot.User.Id, boot.User.Username, boot.User.DisplayName, boot.User.Roles,
                seedCtx.Auth.GetUserPermissions(boot.User.Id), "POS-01");

            seedCtx.Purchases.PostOpeningStock(
                new OpeningStockInput("open-srv-1", productId, PurchaseStore.QtyToMicros(10m), 4000, "Initial"),
                ownerActor);
            var sale1 = seedCtx.Sales.FinalizeSale(
                new FinalizeSaleInput("sale-srv-1", "walk-in", "Walk-in", 0, "cash", 6000,
                    [new PosCheckoutLineInput(productId, PurchaseStore.QtyToMicros(1m))]),
                ownerActor);
            AssertEqual("WP-0001", sale1.Sale.InvoiceNumber, "Initial seeded invoice");
        }

        var port = GetFreeLoopbackPort();
        using var app = ServerProgram.BuildServerApp(new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = false,
        });
        app.StartAsync().GetAwaiter().GetResult();

        try
        {
            using var client = CreateClient($"http://127.0.0.1:{port}");

            var healthRes = client.GetAsync("/api/health").GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, healthRes.StatusCode, "GET /api/health");
            using var healthDoc = JsonDocument.Parse(healthRes.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertEqual("standalone-server", healthDoc.RootElement.GetProperty("mode").GetString(), "/api/health mode");
            AssertEqual(false, healthDoc.RootElement.GetProperty("needsBootstrap").GetBoolean(), "Existing Owner preserved");

            // Bootstrap must reject once an Owner already exists.
            var dupBoot = client.PostAsync("/api/auth/bootstrap-owner", JsonBody(new
            {
                username = "rogue_owner",
                displayName = "Rogue",
                password = "RoguePass!123",
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Conflict, dupBoot.StatusCode, "Duplicate bootstrap rejected");

            // Existing Owner logs in cleanly.
            var loginRes = client.PostAsync("/api/auth/login", JsonBody(new
            {
                username = "owner_srv",
                password = "OwnerSrv!2026",
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, loginRes.StatusCode, "Existing Owner login");
            using var loginDoc = JsonDocument.Parse(loginRes.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var token = loginDoc.RootElement.GetProperty("accessToken").GetString()!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            // Next sale continues invoice sequence seamlessly (WP-0002).
            var saleRes = client.PostAsync("/api/pos/checkout", JsonBody(new
            {
                idempotencyKey = "sale-srv-2",
                customerId = "walk-in",
                customerName = "Walk-in",
                discountPercent = 0,
                paymentMethod = "cash",
                receivedAmount = 60,
                items = new[] { new { productId, quantity = 1 } },
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, saleRes.StatusCode, "Checkout via server");
            using var saleDoc = JsonDocument.Parse(saleRes.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertEqual("WP-0002", saleDoc.RootElement.GetProperty("sale").GetProperty("invoiceNumber").GetString(), "Shared invoice sequence");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
    }

    public void Server_EnforcesHostOriginRecoveryAndNativeWpfRequestsWithoutOrigin()
    {
        string recoveryKey;
        using (var seedCtx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath)))
        {
            var boot = seedCtx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner_sec", "Sec Owner", "OwnerSec!2026"));
            recoveryKey = boot.RecoveryKey;
        }

        var port = GetFreeLoopbackPort();
        using var app = ServerProgram.BuildServerApp(new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = false,
        });
        app.StartAsync().GetAwaiter().GetResult();

        try
        {
            using var client = CreateClient($"http://127.0.0.1:{port}");

            // Native WPF request without Origin header succeeds.
            var nativeHealth = client.GetAsync("/api/health").GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, nativeHealth.StatusCode, "Native request without Origin allowed");

            // Disallowed Origin rejected.
            using (var evilOriginReq = new HttpRequestMessage(HttpMethod.Get, "/api/health"))
            {
                evilOriginReq.Headers.Add("Origin", "https://evil.example");
                var res = client.SendAsync(evilOriginReq).GetAwaiter().GetResult();
                AssertEqual(HttpStatusCode.Forbidden, res.StatusCode, "Disallowed Origin blocked");
            }

            // Allowed localhost Origin receives CORS header.
            using (var okOriginReq = new HttpRequestMessage(HttpMethod.Get, "/api/health"))
            {
                okOriginReq.Headers.Add("Origin", "http://localhost:5173");
                var res = client.SendAsync(okOriginReq).GetAwaiter().GetResult();
                AssertEqual(HttpStatusCode.OK, res.StatusCode, "Allowed Origin succeeds");
                AssertEqual("http://localhost:5173", res.Headers.GetValues("Access-Control-Allow-Origin").First(), "CORS echoes exact Origin");
            }

            // Disallowed Host header rejected.
            using (var badHostReq = new HttpRequestMessage(HttpMethod.Get, "/api/health"))
            {
                badHostReq.Headers.Host = "evil.example:5175";
                var res = client.SendAsync(badHostReq).GetAwaiter().GetResult();
                AssertEqual(HttpStatusCode.Forbidden, res.StatusCode, "Disallowed Host blocked");
            }

            // Missing Bearer token rejected.
            var unauthProducts = client.GetAsync("/api/products").GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, unauthProducts.StatusCode, "Missing Bearer rejected");

            // Login, then verify recovery-key flow preserves security & invalidates old session.
            var loginRes = client.PostAsync("/api/auth/login", JsonBody(new
            {
                username = "owner_sec",
                password = "OwnerSec!2026",
            })).GetAwaiter().GetResult();
            using var loginDoc = JsonDocument.Parse(loginRes.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var oldToken = loginDoc.RootElement.GetProperty("accessToken").GetString()!;

            var badRecovery = client.PostAsync("/api/auth/reset-owner-password", JsonBody(new
            {
                username = "owner_sec",
                recoveryKey = "GWPOS-AAAAA-BBBBB-CCCCC-DDDDD-EEEEE",
                newPassword = "NewPassword!999",
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, badRecovery.StatusCode, "Invalid recovery key rejected");

            var okRecovery = client.PostAsync("/api/auth/reset-owner-password", JsonBody(new
            {
                username = "owner_sec",
                recoveryKey,
                newPassword = "NewPassword!999",
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, okRecovery.StatusCode, "Valid recovery key resets password");

            using var oldSessionReq = new HttpRequestMessage(HttpMethod.Get, "/api/products");
            oldSessionReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oldToken);
            var staleRes = client.SendAsync(oldSessionReq).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, staleRes.StatusCode, "Old token invalidated after recovery reset");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
    }

    public void Server_ProductCrudAndConcurrentCheckout_EnforcePermissionsAndFefoStock()
    {
        var port = GetFreeLoopbackPort();
        using var app = ServerProgram.BuildServerApp(new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = true,
        });
        app.StartAsync().GetAwaiter().GetResult();

        try
        {
            using var ownerClient = CreateClient($"http://127.0.0.1:{port}");
            var bootRes = ownerClient.PostAsync("/api/auth/bootstrap-owner", JsonBody(new
            {
                username = "owner_crud",
                displayName = "CRUD Owner",
                password = "CrudOwner!2026",
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, bootRes.StatusCode, "Bootstrap");
            using var bootDoc = JsonDocument.Parse(bootRes.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var ownerToken = bootDoc.RootElement.GetProperty("accessToken").GetString()!;
            ownerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);

            // Create a cashier account and verify RBAC blocks product.save.
            var createCashier = ownerClient.PostAsync("/api/auth/users", JsonBody(new
            {
                username = "cashier_1",
                displayName = "Cashier 1",
                password = "CashierPass!2026",
                roleCodes = new[] { "cashier" },
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, createCashier.StatusCode, "Create cashier");

            using var cashierClient = CreateClient($"http://127.0.0.1:{port}");
            var cashierLogin = cashierClient.PostAsync("/api/auth/login", JsonBody(new
            {
                username = "cashier_1",
                password = "CashierPass!2026",
            })).GetAwaiter().GetResult();
            using var cashierDoc = JsonDocument.Parse(cashierLogin.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var cashierToken = cashierDoc.RootElement.GetProperty("accessToken").GetString()!;
            cashierClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);

            var cashierDenied = cashierClient.PostAsync("/api/products", JsonBody(new
            {
                nameEn = "Denied Item",
                shortLabel = "DENY",
                category = "Vegetables",
                sellMode = "weight",
                unit = "kg",
                sellingPrice = 50,
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Forbidden, cashierDenied.StatusCode, "Cashier cannot create products");

            // Owner creates, updates, and adds 1 kg opening stock.
            var nextCodes = ownerClient.GetAsync("/api/products/next-codes?category=Fruits").GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, nextCodes.StatusCode, "GET /api/products/next-codes");

            var createdProd = ownerClient.PostAsync("/api/products", JsonBody(new
            {
                nameEn = "Mango",
                shortLabel = "MANGO",
                category = "Fruits",
                sellMode = "weight",
                unit = "kg",
                sellingPrice = 100,
                isActive = true,
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, createdProd.StatusCode, "POST /api/products");
            using var prodDoc = JsonDocument.Parse(createdProd.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var productId = prodDoc.RootElement.GetProperty("product").GetProperty("id").GetString()!;

            var updatedProd = ownerClient.PutAsync($"/api/products/{productId}", JsonBody(new
            {
                id = productId,
                nameEn = "Alphonso Mango",
                shortLabel = "MANGO",
                category = "Fruits",
                sellMode = "weight",
                unit = "kg",
                sellingPrice = 120,
                isActive = true,
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, updatedProd.StatusCode, "PUT /api/products/{id}");

            var openRes = ownerClient.PostAsync("/api/inventory/opening-stock", JsonBody(new
            {
                requestId = "open-conc-1",
                productId,
                quantity = 1,
                unitCost = 80,
                reason = "Opening stock",
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, openRes.StatusCode, "Opening stock 1 kg");

            // Two concurrent terminal checkouts for the last 1 kg: exactly one wins, one gets 409.
            var t1 = ownerClient.PostAsync("/api/pos/checkout", JsonBody(new
            {
                idempotencyKey = "conc-sale-1",
                customerId = "walk-in",
                customerName = "T1",
                discountPercent = 0,
                paymentMethod = "cash",
                receivedAmount = 120,
                items = new[] { new { productId, quantity = 1 } },
            }));
            var t2 = cashierClient.PostAsync("/api/pos/checkout", JsonBody(new
            {
                idempotencyKey = "conc-sale-2",
                customerId = "walk-in",
                customerName = "T2",
                discountPercent = 0,
                paymentMethod = "cash",
                receivedAmount = 120,
                items = new[] { new { productId, quantity = 1 } },
            }));
            Task.WaitAll(t1, t2);
            var codes = new[] { t1.Result.StatusCode, t2.Result.StatusCode };
            AssertTrue(codes.Contains(HttpStatusCode.Created), "One concurrent checkout must succeed (201)");
            AssertTrue(codes.Contains(HttpStatusCode.Conflict), "Second concurrent checkout must fail (409 INSUFFICIENT_STOCK)");

            // Idempotent retry of the winning key succeeds without deducting again.
            var winnerKey = t1.Result.StatusCode == HttpStatusCode.Created ? "conc-sale-1" : "conc-sale-2";
            var winnerName = winnerKey == "conc-sale-1" ? "T1" : "T2";
            var retryRes = ownerClient.PostAsync("/api/pos/checkout", JsonBody(new
            {
                idempotencyKey = winnerKey,
                customerId = "walk-in",
                customerName = winnerName,
                discountPercent = 0,
                paymentMethod = "cash",
                receivedAmount = 120,
                items = new[] { new { productId, quantity = 1 } },
            })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, retryRes.StatusCode, "Idempotent checkout replay returns 200");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
    }

    public void Server_HttpsKestrelBinding_WorksWithPfxCertificateAndEnvPassword()
    {
        var pfxPath = Path.Combine(_tempDir, "test-server.pfx");
        const string envVarName = "SMARTWEIGHING_TEST_PFX_PASSWORD";
        const string pfxPassword = "TestCertPassword!2026";

        using (var rsa = RSA.Create(2048))
        {
            var req = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);
            san.AddDnsName("localhost");
            req.CertificateExtensions.Add(san.Build());
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pkcs12, pfxPassword));
        }

        Environment.SetEnvironmentVariable(envVarName, pfxPassword);
        var httpsPort = GetFreeLoopbackPort();
        try
        {
            using var app = ServerProgram.BuildServerApp(new ServerOptions
            {
                ListenHost = "127.0.0.1",
                HttpsPort = httpsPort,
                UseHttps = true,
                CertificatePath = pfxPath,
                CertificatePasswordEnvVar = envVarName,
                DatabasePath = _dbPath,
                AllowCreateDatabase = true,
            });
            app.StartAsync().GetAwaiter().GetResult();

            try
            {
                using var client = CreateClient($"https://127.0.0.1:{httpsPort}", allowSelfSigned: true);

                var res = client.GetAsync("/api/health").GetAwaiter().GetResult();
                AssertEqual(HttpStatusCode.OK, res.StatusCode, "HTTPS /api/health");
                using var doc = JsonDocument.Parse(res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                AssertEqual("standalone-server", doc.RootElement.GetProperty("mode").GetString(), "HTTPS mode");
            }
            finally
            {
                app.StopAsync().GetAwaiter().GetResult();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVarName, null);
        }
    }
}
