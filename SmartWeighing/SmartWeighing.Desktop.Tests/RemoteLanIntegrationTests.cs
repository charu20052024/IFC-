using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Desktop.Remote;
using SmartWeighing.Desktop.Security;
using SmartWeighing.Server;
using ServerProgram = SmartWeighing.Server.Program;

namespace SmartWeighing.Desktop.Tests;

public sealed class RemoteLanIntegrationTests : IDisposable
{
    private const string OwnerUsername = "lan_owner";
    private const string OwnerPassword = "LanIntegrationOwner!2026";
    private const string CashierUsername = "lan_cashier";
    private const string CashierPassword = "LanIntegrationCashier!2026";
    private const string TestPfxPassword = "LanIntegrationPfx!2026";

    private readonly string _tempDir;
    private readonly string _dbPath;

    public RemoteLanIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-two-terminal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "isolated-integration.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Assertion failed ({message}): expected '{expected}', got '{actual}'.");
        }
    }

    private static JsonElement ToJsonElement(object value)
    {
        if (value is JsonElement element)
            return element.Clone();

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> DispatchAsync(
        RemoteBridgeRouter router,
        string type,
        object payload)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var result = await router.DispatchAsync(type, document.RootElement).ConfigureAwait(false);
        return ToJsonElement(result);
    }

    private static JsonElement Dispatch(RemoteBridgeRouter router, string type, object payload) =>
        DispatchAsync(router, type, payload).GetAwaiter().GetResult();

    private static void AssertDomainError(Action action, string prefix, string message)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith(prefix, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException($"Assertion failed: expected {prefix} ({message}).");
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void CreateServerCertificate(string path)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=127.0.0.1",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
        subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
        subjectAlternativeNames.AddDnsName("localhost");
        request.CertificateExtensions.Add(subjectAlternativeNames.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));

        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(30));
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, TestPfxPassword));
    }

    private WebApplication StartServer(int port, string certificatePath, bool allowCreateDatabase)
    {
        var app = ServerProgram.BuildServerApp(new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpsPort = port,
            UseHttps = true,
            CertificatePath = certificatePath,
            CertificatePassword = TestPfxPassword,
            DatabasePath = _dbPath,
            AllowCreateDatabase = allowCreateDatabase,
            RequireTerminalEnrollment = true,
            RequireVersionOnUpdates = true,
            AllowedOrigins = [],
        });

        try
        {
            app.StartAsync().GetAwaiter().GetResult();
            return app;
        }
        catch
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    private static void StopServer(WebApplication app)
    {
        try
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
        finally
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private RemoteApiClient CreateRemoteClient(
        int port,
        string terminalCode,
        string terminalSecret,
        string pin)
    {
        var secretPath = Path.Combine(_tempDir, terminalCode + "-terminal-secret.dat");
        new DpapiTerminalSecretStore(secretPath).SaveSecret(terminalCode, terminalSecret);

        var configPath = Path.Combine(_tempDir, terminalCode + "-terminal-client.json");
        new RemoteClientConfig
        {
            ServerUrl = $"https://127.0.0.1:{port}",
            TerminalId = terminalCode,
            CertificatePinSha256 = pin,
        }.Save(configPath);

        var config = RemoteClientConfig.LoadRequired(configPath);
        return new RemoteApiClient(config, new DpapiTerminalSecretStore(secretPath));
    }

    private static JsonElement FindProduct(JsonElement response, string productId) =>
        response.GetProperty("products")
            .EnumerateArray()
            .Single(product => product.GetProperty("id").GetString() == productId);

    private static decimal ReadProductStock(JsonElement product) =>
        product.GetProperty("currentStock").GetDecimal();

    private static decimal ReadBalanceTotal(JsonElement response) =>
        response.GetProperty("balances")
            .EnumerateArray()
            .Sum(balance => balance.GetProperty("quantity").GetDecimal());

    private static object CheckoutPayload(string idempotencyKey, string productId) => new
    {
        idempotencyKey,
        customerId = "walk-in",
        customerName = "Integration Test",
        discountPercent = 0m,
        paymentMethod = "cash",
        receivedAmount = 100m,
        items = new[] { new { productId, quantity = 1m } },
    };

    private async Task<(JsonElement? Result, string? Error)> TryCheckoutAsync(
        RemoteBridgeRouter router,
        string idempotencyKey,
        string productId)
    {
        try
        {
            return (await DispatchAsync(router, "pos.checkout", CheckoutPayload(idempotencyKey, productId))
                .ConfigureAwait(false), null);
        }
        catch (InvalidOperationException ex)
        {
            return (null, ex.Message);
        }
    }

    public void RemoteHttps_TwoTerminalsShareDataAndSurviveServerRestart()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var fullDbPath = Path.GetFullPath(_dbPath);
        AssertTrue(
            !string.Equals(
                fullDbPath,
                Path.GetFullPath(DatabaseOptions.GetDefaultDatabasePath()),
                StringComparison.OrdinalIgnoreCase),
            "Integration tests must not use the real per-user database path.");
        var drive = new DriveInfo(Path.GetPathRoot(fullDbPath)!);
        AssertEqual(DriveType.Fixed, drive.DriveType, "Test database must reside on a fixed local drive.");
        AssertEqual("NTFS", drive.DriveFormat, "Test database must reside on local NTFS.");

        var certificatePath = Path.Combine(_tempDir, "integration-server.pfx");
        CreateServerCertificate(certificatePath);
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            certificatePath,
            TestPfxPassword,
            X509KeyStorageFlags.EphemeralKeySet);
        var certificatePin = certificate.GetCertHashString(HashAlgorithmName.SHA256);

        var firstPort = GetFreeLoopbackPort();
        WebApplication? app = null;
        RemoteApiClient? pos01Api = null;
        RemoteApiClient? pos02Api = null;
        RemoteApiClient? restartedPos01Api = null;
        RemoteApiClient? restartedPos02Api = null;

        try
        {
            app = StartServer(firstPort, certificatePath, allowCreateDatabase: true);
            AssertEqual(
                fullDbPath,
                Path.GetFullPath(app.Services.GetRequiredService<ServerOptions>().DatabasePath!),
                "Server must be configured with the isolated integration database.");

            var db = app.Services.GetRequiredService<InitializedDatabaseContext>();
            var owner = db.Auth.BootstrapOwner(new BootstrapOwnerInput(
                OwnerUsername,
                "LAN Integration Owner",
                OwnerPassword));
            var pos01 = db.Terminals.EnrollTerminal("POS-01", "Integration Counter 1", owner.User.Id, owner.User.Username);
            var pos02 = db.Terminals.EnrollTerminal("POS-02", "Integration Counter 2", owner.User.Id, owner.User.Username);

            pos01Api = CreateRemoteClient(firstPort, "POS-01", pos01.Secret, certificatePin);
            pos02Api = CreateRemoteClient(firstPort, "POS-02", pos02.Secret, certificatePin);
            var pos01Router = new RemoteBridgeRouter(pos01Api);
            var pos02Router = new RemoteBridgeRouter(pos02Api);

            Dispatch(pos01Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });
            Dispatch(pos02Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });
            AssertTrue(pos01Api.HasSession && pos02Api.HasSession, "Both independently enrolled terminals must authenticate.");
            AssertTrue(
                !string.Equals(pos01Api.GetCurrentAccessToken(), pos02Api.GetCurrentAccessToken(), StringComparison.Ordinal),
                "Each terminal must receive its own user session.");

            var pos01Status = Dispatch(pos01Router, "auth.status", new { });
            var pos02Status = Dispatch(pos02Router, "auth.status", new { });
            AssertEqual(
                pos01.Terminal.Id,
                pos01Status.GetProperty("user").GetProperty("terminalId").GetString(),
                "POS-01 session remains bound to its terminal.");
            AssertEqual(
                pos02.Terminal.Id,
                pos02Status.GetProperty("user").GetProperty("terminalId").GetString(),
                "POS-02 session remains bound to its terminal.");

            pos02Api.SetAccessToken(pos01Api.GetCurrentAccessToken());
            AssertDomainError(
                () => Dispatch(pos02Router, "product.list", new { }),
                "INVALID_TOKEN:",
                "a session token cannot cross terminal identities");
            Dispatch(pos02Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });

            var sharedProduct = Dispatch(pos01Router, "product.save", new
            {
                product = new
                {
                    nameEn = "Shared Integration Product",
                    shortLabel = "SHARED",
                    category = "Fruits",
                    sellMode = "weight",
                    sku = "LAN001",
                    plu = "9001",
                    unit = "kg",
                    pricingBaseQty = 1m,
                    sellingPrice = 100m,
                    taxRate = 0m,
                    taxInclusive = false,
                    batchTracking = false,
                    expiryTracking = false,
                    isActive = true,
                },
            }).GetProperty("product");
            var sharedProductId = sharedProduct.GetProperty("id").GetString()!;
            var initialVersion = sharedProduct.GetProperty("version").GetInt64();
            AssertEqual(1L, initialVersion, "New shared product starts at version one.");
            AssertEqual(
                "Shared Integration Product",
                FindProduct(Dispatch(pos02Router, "product.list", new { }), sharedProductId)
                    .GetProperty("nameEn").GetString(),
                "Product created on POS-01 is visible on POS-02.");

            var pos02Product = Dispatch(pos02Router, "product.save", new
            {
                product = new
                {
                    nameEn = "Second Terminal Product",
                    shortLabel = "SECOND",
                    category = "Grocery",
                    sellMode = "weight",
                    sku = "LAN002",
                    plu = "9002",
                    unit = "kg",
                    pricingBaseQty = 1m,
                    sellingPrice = 50m,
                    taxRate = 0m,
                    taxInclusive = false,
                    batchTracking = false,
                    expiryTracking = false,
                    isActive = true,
                },
            }).GetProperty("product");
            var pos02ProductId = pos02Product.GetProperty("id").GetString()!;
            AssertEqual(
                "Second Terminal Product",
                FindProduct(Dispatch(pos01Router, "product.list", new { }), pos02ProductId)
                    .GetProperty("nameEn").GetString(),
                "Product created on POS-02 is visible on POS-01.");

            var updatedProduct = Dispatch(pos02Router, "product.save", new
            {
                expectedVersion = initialVersion,
                product = new
                {
                    id = sharedProductId,
                    nameEn = "Shared Integration Product Updated",
                    shortLabel = "SHARED",
                    category = "Fruits",
                    sellMode = "weight",
                    sku = "LAN001",
                    plu = "9001",
                    unit = "kg",
                    pricingBaseQty = 1m,
                    sellingPrice = 100m,
                    taxRate = 0m,
                    taxInclusive = false,
                    batchTracking = false,
                    expiryTracking = false,
                    isActive = true,
                },
            }).GetProperty("product");
            AssertEqual(initialVersion + 1, updatedProduct.GetProperty("version").GetInt64(), "Product update increments its version.");
            AssertEqual(
                "Shared Integration Product Updated",
                FindProduct(Dispatch(pos01Router, "product.list", new { }), sharedProductId)
                    .GetProperty("nameEn").GetString(),
                "Updated product is visible on the other terminal.");
            AssertDomainError(
                () => Dispatch(pos01Router, "product.save", new
                {
                    expectedVersion = initialVersion,
                    product = new
                    {
                        id = sharedProductId,
                        nameEn = "Stale Product Update",
                        shortLabel = "SHARED",
                        category = "Fruits",
                        sellMode = "weight",
                        sku = "LAN001",
                        plu = "9001",
                        unit = "kg",
                        pricingBaseQty = 1m,
                        sellingPrice = 100m,
                        isActive = true,
                    },
                }),
                "CONFLICT_VERSION:",
                "stale product updates must be rejected");

            var supplier = Dispatch(pos01Router, "supplier.save", new
            {
                code = "SUP-LAN01",
                name = "Integration Test Supplier",
                idempotencyKey = "lan-supplier-1",
            }).GetProperty("supplier");
            var supplierId = supplier.GetProperty("id").GetString()!;

            var draft = Dispatch(pos02Router, "purchase.saveDraft", new
            {
                draft = new
                {
                    supplierId,
                    supplierInvoiceNo = "LAN-INV-001",
                    invoiceDate = "2026-12-11",
                    receivedDate = "2026-12-11",
                    taxMode = "exclusive",
                    discount = 0m,
                    idempotencyKey = "lan-purchase-1",
                    items = new[]
                    {
                        new
                        {
                            productId = sharedProductId,
                            orderedQty = 3m,
                            receivedQty = 3m,
                            unitCost = 50m,
                            taxRate = 0m,
                            batchNumber = "LAN-BATCH-1",
                        },
                    },
                },
            }).GetProperty("receipt");
            var purchaseId = draft.GetProperty("id").GetString()!;
            var purchaseVersion = draft.GetProperty("version").GetInt64();
            var confirmedPurchase = Dispatch(pos01Router, "purchase.confirm", new
            {
                id = purchaseId,
                expectedVersion = purchaseVersion,
            }).GetProperty("receipt");
            AssertEqual("received", confirmedPurchase.GetProperty("status").GetString(), "Purchase is confirmed once.");

            var receivedBalances = Dispatch(pos02Router, "inventory.listBalances", new
            {
                productId = sharedProductId,
            });
            AssertEqual(3m, ReadBalanceTotal(receivedBalances), "Purchase inventory is visible from POS-02.");
            AssertEqual(
                3m,
                ReadProductStock(FindProduct(Dispatch(pos01Router, "product.list", new { }), sharedProductId)),
                "Purchase stock is visible on POS-01.");

            var cashier = Dispatch(pos01Router, "auth.createUser", new
            {
                username = CashierUsername,
                displayName = "LAN Test Cashier",
                password = CashierPassword,
                roleCodes = new[] { "cashier" },
            });
            AssertTrue(cashier.GetProperty("user").GetProperty("isActive").GetBoolean(), "Test cashier is active.");
            Dispatch(pos01Router, "auth.login", new { username = CashierUsername, password = CashierPassword });
            Dispatch(pos02Router, "auth.login", new { username = CashierUsername, password = CashierPassword });

            var shift01 = Dispatch(pos01Router, "pos.openShift", new
            {
                idempotencyKey = "lan-shift-open-01",
                openingCash = 100m,
                notes = "POS-01 integration shift",
            }).GetProperty("shift");
            var shift02 = Dispatch(pos02Router, "pos.openShift", new
            {
                idempotencyKey = "lan-shift-open-02",
                openingCash = 200m,
                notes = "POS-02 integration shift",
            }).GetProperty("shift");
            var shift01Id = shift01.GetProperty("id").GetString()!;
            var shift02Id = shift02.GetProperty("id").GetString()!;
            AssertEqual(
                shift01Id,
                Dispatch(pos01Router, "pos.getActiveShift", new { }).GetProperty("shift").GetProperty("id").GetString(),
                "POS-01 sees its own active shift.");
            AssertEqual(
                shift02Id,
                Dispatch(pos02Router, "pos.getActiveShift", new { }).GetProperty("shift").GetProperty("id").GetString(),
                "POS-02 sees its own active shift.");

            AssertDomainError(
                () => Dispatch(pos02Router, "pos.getShift", new { id = shift01Id }),
                "FORBIDDEN_PERMISSION:",
                "a terminal cannot read another terminal's shift");
            AssertDomainError(
                () => Dispatch(pos02Router, "pos.listShifts", new { terminalId = pos01.Terminal.Id }),
                "FORBIDDEN_PERMISSION:",
                "a terminal cannot request another terminal's shift list");
            AssertDomainError(
                () => Dispatch(pos02Router, "pos.recordCashMovement", new
                {
                    shiftId = shift01Id,
                    idempotencyKey = "lan-cross-terminal-movement",
                    movementType = "cash_in",
                    amount = 10m,
                    reason = "Isolation regression test",
                }),
                "FORBIDDEN_PERMISSION:",
                "a terminal cannot record a movement on another terminal's shift");
            AssertDomainError(
                () => Dispatch(pos02Router, "pos.closeShift", new
                {
                    shiftId = shift01Id,
                    idempotencyKey = "lan-cross-terminal-close",
                    countedCash = 100m,
                }),
                "FORBIDDEN_PERMISSION:",
                "a terminal cannot close another terminal's shift");

            Dispatch(pos01Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });
            Dispatch(pos02Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });

            var firstSale = Dispatch(pos01Router, "pos.checkout", CheckoutPayload("lan-sale-01", sharedProductId));
            var firstSaleId = firstSale.GetProperty("sale").GetProperty("id").GetString()!;
            var firstInvoice = firstSale.GetProperty("sale").GetProperty("invoiceNumber").GetString();
            AssertEqual("WP-0001", firstInvoice, "First invoice number is allocated by the shared server.");

            var duplicateSale = Dispatch(pos02Router, "pos.checkout", CheckoutPayload("lan-sale-01", sharedProductId));
            AssertTrue(duplicateSale.GetProperty("alreadyCommitted").GetBoolean(), "Duplicate checkout is idempotent across terminals.");
            AssertEqual(
                firstSale.GetProperty("sale").GetProperty("invoiceNumber").GetString(),
                duplicateSale.GetProperty("sale").GetProperty("invoiceNumber").GetString(),
                "Idempotent replay returns the original invoice.");
            AssertEqual(
                2m,
                ReadBalanceTotal(Dispatch(pos02Router, "inventory.listBalances", new
                {
                    productId = sharedProductId,
                })),
                "Idempotent replay does not deduct stock twice.");

            var secondSale = Dispatch(pos02Router, "pos.checkout", CheckoutPayload("lan-sale-02", sharedProductId));
            AssertEqual(
                "WP-0002",
                secondSale.GetProperty("sale").GetProperty("invoiceNumber").GetString(),
                "Second terminal receives the next shared invoice number.");

            using var ready = new CountdownEvent(2);
            var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<(JsonElement? Result, string? Error)> StartCheckout(RemoteBridgeRouter router, string key) =>
                Task.Run(async () =>
                {
                    ready.Signal();
                    await start.Task.ConfigureAwait(false);
                    return await TryCheckoutAsync(router, key, sharedProductId).ConfigureAwait(false);
                });

            var concurrent01 = StartCheckout(pos01Router, "lan-last-stock-01");
            var concurrent02 = StartCheckout(pos02Router, "lan-last-stock-02");
            ready.Wait();
            start.SetResult(true);
            Task.WaitAll(concurrent01, concurrent02);

            var concurrentResults = new[] { concurrent01.Result, concurrent02.Result };
            AssertEqual(1, concurrentResults.Count(result => result.Result.HasValue), "Exactly one last-stock checkout succeeds.");
            AssertEqual(1, concurrentResults.Count(result => result.Error?.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal) == true),
                "The losing terminal receives INSUFFICIENT_STOCK.");

            AssertEqual(
                0m,
                ReadProductStock(FindProduct(Dispatch(pos02Router, "product.list", new { }), sharedProductId)),
                "The authoritative shared stock is zero after the one successful final sale.");
            AssertEqual(
                3,
                Dispatch(pos01Router, "pos.listSales", new { limit = 20 }).GetProperty("sales").GetArrayLength(),
                "The shared database contains three committed sales, not a duplicate replay.");

            StopServer(app);
            app = null;
            SqliteConnection.ClearAllPools();

            AssertDomainError(
                () => Dispatch(pos01Router, "pos.checkout", CheckoutPayload("lan-offline-sale", sharedProductId)),
                "SERVER_UNAVAILABLE:",
                "checkout fails closed while the server is stopped");
            AssertTrue(pos01Api.HasSession, "A temporary server outage does not invent a local success or clear the in-memory token.");

            var restartedPort = GetFreeLoopbackPort();
            app = StartServer(restartedPort, certificatePath, allowCreateDatabase: false);
            AssertEqual(
                fullDbPath,
                Path.GetFullPath(app.Services.GetRequiredService<ServerOptions>().DatabasePath!),
                "Server restart reopens only the isolated test database.");

            restartedPos01Api = CreateRemoteClient(restartedPort, "POS-01", pos01.Secret, certificatePin);
            restartedPos02Api = CreateRemoteClient(restartedPort, "POS-02", pos02.Secret, certificatePin);
            var restartedPos01Router = new RemoteBridgeRouter(restartedPos01Api);
            var restartedPos02Router = new RemoteBridgeRouter(restartedPos02Api);
            Dispatch(restartedPos01Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });
            Dispatch(restartedPos02Router, "auth.login", new { username = OwnerUsername, password = OwnerPassword });

            AssertEqual(
                "Shared Integration Product Updated",
                FindProduct(Dispatch(restartedPos02Router, "product.list", new { }), sharedProductId)
                    .GetProperty("nameEn").GetString(),
                "Product updates persist across a server restart.");
            AssertEqual(
                0m,
                ReadProductStock(FindProduct(Dispatch(restartedPos01Router, "product.list", new { }), sharedProductId)),
                "Final inventory persists across a server restart.");
            AssertEqual(
                3,
                Dispatch(restartedPos02Router, "pos.listSales", new { limit = 20 }).GetProperty("sales").GetArrayLength(),
                "Sales persist across a server restart.");
            AssertEqual(
                1,
                Dispatch(restartedPos01Router, "purchase.list", new { })
                    .GetProperty("receipts").EnumerateArray()
                    .Count(receipt => receipt.GetProperty("id").GetString() == purchaseId),
                "Confirmed purchase persists across a server restart.");
            AssertEqual(
                shift01Id,
                Dispatch(restartedPos01Router, "pos.getActiveShift", new { }).GetProperty("shift").GetProperty("id").GetString(),
                "POS-01's open shift persists across a server restart.");
            AssertEqual(
                shift02Id,
                Dispatch(restartedPos02Router, "pos.getActiveShift", new { }).GetProperty("shift").GetProperty("id").GetString(),
                "POS-02's open shift persists across a server restart.");

            var replayAfterRestart = Dispatch(
                restartedPos02Router,
                "pos.checkout",
                CheckoutPayload("lan-sale-01", sharedProductId));
            AssertTrue(replayAfterRestart.GetProperty("alreadyCommitted").GetBoolean(), "Sale idempotency persists across server restart.");
            AssertEqual(
                firstSaleId,
                replayAfterRestart.GetProperty("sale").GetProperty("id").GetString(),
                "Restarted server returns the original committed sale.");
        }
        finally
        {
            restartedPos02Api?.Dispose();
            restartedPos01Api?.Dispose();
            pos02Api?.Dispose();
            pos01Api?.Dispose();
            if (app is not null)
                StopServer(app);
        }
    }
}
