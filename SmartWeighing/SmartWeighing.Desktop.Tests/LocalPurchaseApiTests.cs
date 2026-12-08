using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class LocalPurchaseApiTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public LocalPurchaseApiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-api-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-api.db");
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

    private (SqliteDatabase Db, ProductStore Products, PurchaseStore Purchases, LocalPurchaseApiServer Server)
        CreateFixture(int port = LocalPurchaseApiServer.DefaultPort)
    {
        var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        var server = new LocalPurchaseApiServer(
            listProducts: () => db.Read(_ => products.List()),
            getPurchases: () => purchases,
            port: port);
        return (db, products, purchases, server);
    }

    private static string SaveSampleProductId(ProductStore products, string name, bool active = true)
    {
        var saved = products.Save(new JsonObject
        {
            ["nameEn"] = name,
            ["shortLabel"] = name.ToUpperInvariant(),
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 60.0,
            ["isActive"] = active,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        return saved["id"]!.GetValue<string>();
    }

    private static LocalApiRequest MakeReq(
        string method,
        string path,
        string? body = null,
        string? origin = "http://localhost:5173",
        string? host = "127.0.0.1:5174",
        string? contentType = "application/json",
        Dictionary<string, string>? query = null) =>
        new(
            Method: method,
            Path: path,
            Query: query ?? new Dictionary<string, string>(),
            Host: host,
            Origin: origin,
            ContentType: contentType,
            Body: body ?? string.Empty);

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    public void HandleRequest_ValidatesHostAndAllowedOriginsWithoutWildcard()
    {
        var (db, _, _, server) = CreateFixture();
        using (db)
        using (server)
        {
            var okRes = server.HandleRequest(MakeReq("GET", "/api/health"));
            AssertEqual(200, okRes.StatusCode, "Health check succeeds");
            AssertEqual("http://localhost:5173", okRes.Headers["Access-Control-Allow-Origin"], "Exact origin header");
            AssertEqual("Origin", okRes.Headers["Vary"], "Vary Origin");
            AssertTrue(okRes.Headers["Access-Control-Allow-Origin"] != "*", "No wildcard CORS");

            var preflight = server.HandleRequest(MakeReq("OPTIONS", "/api/purchases/drafts", origin: "http://127.0.0.1:5173"));
            AssertEqual(204, preflight.StatusCode, "Preflight succeeds for 127.0.0.1:5173");
            AssertEqual("http://127.0.0.1:5173", preflight.Headers["Access-Control-Allow-Origin"], "Echoes allowed 127.0.0.1 origin");

            var evilOrigin = server.HandleRequest(MakeReq("GET", "/api/purchases", origin: "https://evil.example"));
            AssertEqual(403, evilOrigin.StatusCode, "Disallowed origin rejected");
            AssertTrue(!evilOrigin.Headers.ContainsKey("Access-Control-Allow-Origin"), "No CORS header on rejected origin");

            var evilHost = server.HandleRequest(MakeReq("GET", "/api/health", host: "evil.example:5174"));
            AssertEqual(403, evilHost.StatusCode, "Spoofed host rejected");

            var wrongType = server.HandleRequest(MakeReq("POST", "/api/purchases/drafts", body: "{}", contentType: "text/plain"));
            AssertEqual(415, wrongType.StatusCode, "Non-JSON content type rejected");
        }
    }

    public void HttpApi_SharesSqlitePurchasesProductsAndSuppliersWithStores()
    {
        var (db, products, purchases, server) = CreateFixture();
        using (db)
        using (server)
        {
            var activeProductId = SaveSampleProductId(products, "Tomato", active: true);
            _ = SaveSampleProductId(products, "Inactive Bean", active: false);

            var prodRes = server.HandleRequest(MakeReq(
                "GET",
                "/api/products",
                query: new Dictionary<string, string> { ["status"] = "active" }));
            AssertEqual(200, prodRes.StatusCode, "Active products query");
            using var prodDoc = JsonDocument.Parse(prodRes.Body);
            var prodArray = prodDoc.RootElement.GetProperty("products");
            AssertEqual(1, prodArray.GetArrayLength(), "Only active product returned");
            AssertEqual(activeProductId, prodArray[0].GetProperty("id").GetString(), "Product ID matches SQLite");

            var supBody = JsonSerializer.Serialize(new
            {
                code = "GVF",
                name = "Green Valley Farms",
                city = "Erode",
                isActive = true,
            });
            var supRes = server.HandleRequest(MakeReq("POST", "/api/suppliers", body: supBody));
            AssertEqual(200, supRes.StatusCode, "Supplier saved via API");
            using var supDoc = JsonDocument.Parse(supRes.Body);
            var supplierId = supDoc.RootElement.GetProperty("supplier").GetProperty("id").GetString()!;

            // Desktop creates a draft directly in SQLite -> API must see it.
            var desktopDraft = purchases.SaveDraft(new PurchaseDraftInput(
                Id: null,
                SupplierId: supplierId,
                SupplierInvoiceNo: "DESK-001",
                InvoiceDate: "2026-12-08",
                ReceivedDate: "2026-12-08",
                PurchaseOrderRef: "",
                Notes: "Created in desktop",
                TaxMode: "exclusive",
                DiscountPaise: 0,
                Items: [new PurchaseLineInput(activeProductId, 2_000_000, 2_000_000, 5000, 50_000)]));

            var listRes = server.HandleRequest(MakeReq("GET", "/api/purchases"));
            AssertEqual(200, listRes.StatusCode, "API lists desktop receipt");
            using (var listDoc = JsonDocument.Parse(listRes.Body))
            {
                var receipts = listDoc.RootElement.GetProperty("receipts");
                AssertEqual(1, receipts.GetArrayLength(), "One receipt returned");
                AssertEqual(desktopDraft.Id, receipts[0].GetProperty("id").GetString(), "Desktop draft visible over HTTP");
            }

            // Localhost browser creates a draft via HTTP API -> SQLite PurchaseStore must see it.
            var createBody = JsonSerializer.Serialize(new
            {
                supplierId,
                supplierInvoiceNo = "WEB-002",
                invoiceDate = "2026-12-08",
                receivedDate = "2026-12-08",
                purchaseOrderRef = "PO-9",
                notes = "Created in localhost",
                taxMode = "inclusive",
                discount = 5,
                items = new[]
                {
                    new
                    {
                        productId = activeProductId,
                        orderedQty = 3.0,
                        receivedQty = 3.0,
                        unitCost = 40.0,
                        taxRate = 5.0,
                        batchNumber = "B1",
                        expiryDate = "",
                    },
                },
            });
            var createRes = server.HandleRequest(MakeReq("POST", "/api/purchases/drafts", body: createBody));
            AssertEqual(201, createRes.StatusCode, "Draft created via HTTP API");
            using var createDoc = JsonDocument.Parse(createRes.Body);
            var webDraftId = createDoc.RootElement.GetProperty("receipt").GetProperty("id").GetString()!;

            var storedInDb = purchases.Get(webDraftId);
            AssertTrue(storedInDb is not null, "HTTP-created draft exists in SQLite");
            AssertEqual("WEB-002", storedInDb!.SupplierInvoiceNo, "HTTP draft invoice stored");

            // Update via HTTP API and check PurchaseStore sees update.
            var updateBody = JsonSerializer.Serialize(new
            {
                id = webDraftId,
                supplierId,
                supplierInvoiceNo = "WEB-002-REV",
                invoiceDate = "2026-12-08",
                receivedDate = "2026-12-08",
                purchaseOrderRef = "PO-9",
                notes = "Updated in localhost",
                taxMode = "exclusive",
                discount = 0,
                items = new[]
                {
                    new
                    {
                        productId = activeProductId,
                        orderedQty = 4.0,
                        receivedQty = 4.0,
                        unitCost = 40.0,
                        taxRate = 5.0,
                        batchNumber = "B1",
                        expiryDate = "",
                    },
                },
            });
            var updateRes = server.HandleRequest(MakeReq("PUT", $"/api/purchases/drafts/{webDraftId}", body: updateBody));
            AssertEqual(200, updateRes.StatusCode, "Draft updated via HTTP API");
            AssertEqual("WEB-002-REV", purchases.Get(webDraftId)!.SupplierInvoiceNo, "Updated draft reflected in SQLite");

            // Cancel via HTTP API and verify status filter.
            var cancelRes = server.HandleRequest(MakeReq("POST", $"/api/purchases/drafts/{webDraftId}/cancel", body: "{}"));
            AssertEqual(200, cancelRes.StatusCode, "Draft cancelled via HTTP API");
            AssertEqual("cancelled", purchases.Get(webDraftId)!.Status, "Cancelled status reflected in SQLite");

            var draftOnly = server.HandleRequest(MakeReq(
                "GET",
                "/api/purchases",
                query: new Dictionary<string, string> { ["status"] = "draft" }));
            using var filteredDoc = JsonDocument.Parse(draftOnly.Body);
            AssertEqual(1, filteredDoc.RootElement.GetProperty("receipts").GetArrayLength(), "Status filter excludes cancelled draft");
        }
    }

    public void HttpApi_RejectsInvalidRequestsWithoutMutatingDatabase()
    {
        var (db, products, purchases, server) = CreateFixture();
        using (db)
        using (server)
        {
            var prodId = SaveSampleProductId(products, "Onion");
            var sup = purchases.SaveSupplier(new SupplierInput(null, "HSO", "Hillside Orchards"));

            AssertEqual(400, server.HandleRequest(MakeReq("POST", "/api/purchases/drafts", body: "{bad json")).StatusCode, "Malformed JSON");
            AssertEqual(404, server.HandleRequest(MakeReq("GET", "/api/purchases/missing-id")).StatusCode, "Missing receipt");
            AssertEqual(404, server.HandleRequest(MakeReq("GET", "/api/unknown")).StatusCode, "Unknown route");
            AssertEqual(405, server.HandleRequest(MakeReq("DELETE", "/api/purchases")).StatusCode, "Unsupported method");

            var missingProdBody = JsonSerializer.Serialize(new
            {
                supplierId = sup.Id,
                supplierInvoiceNo = "",
                invoiceDate = "2026-12-08",
                receivedDate = "2026-12-08",
                purchaseOrderRef = "",
                notes = "",
                taxMode = "exclusive",
                discount = 0,
                items = new[]
                {
                    new { productId = "missing-prod", orderedQty = 1, receivedQty = 1, unitCost = 10, taxRate = 0, batchNumber = "", expiryDate = "" },
                },
            });
            var missingProdRes = server.HandleRequest(MakeReq("POST", "/api/purchases/drafts", body: missingProdBody));
            AssertEqual(400, missingProdRes.StatusCode, "Unknown product returns 400");

            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(prodId, 1_000_000, 1_000_000, 1000, 0)]));
            purchases.CancelDraft(draft.Id);

            var editCancelledBody = JsonSerializer.Serialize(new
            {
                id = draft.Id,
                supplierId = sup.Id,
                supplierInvoiceNo = "",
                invoiceDate = "2026-12-08",
                receivedDate = "2026-12-08",
                purchaseOrderRef = "",
                notes = "",
                taxMode = "exclusive",
                discount = 0,
                items = new[]
                {
                    new { productId = prodId, orderedQty = 1, receivedQty = 1, unitCost = 10, taxRate = 0, batchNumber = "", expiryDate = "" },
                },
            });
            AssertEqual(409, server.HandleRequest(MakeReq("PUT", $"/api/purchases/drafts/{draft.Id}", body: editCancelledBody)).StatusCode, "Editing cancelled draft returns 409");
            AssertEqual(409, server.HandleRequest(MakeReq("POST", $"/api/purchases/drafts/{draft.Id}/cancel", body: "{}")).StatusCode, "Re-cancelling returns 409");
            AssertEqual(1, purchases.List().Count, "Only the valid draft exists");
        }
    }

    public void HttpListener_RoundTripsAndHandlesPortConflictGracefully()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var (db, products, purchases, server) = CreateFixture(port);
        using (db)
        using (server)
        {
            var prodId = SaveSampleProductId(products, "Carrot");
            var sup = purchases.SaveSupplier(new SupplierInput(null, "RGR", "Royal Grains"));
            purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-LIVE", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(prodId, 1_000_000, 1_000_000, 2000, 0)]));

            server.Start();
            AssertTrue(server.IsRunning, "Server reports running");
            AssertEqual($"http://127.0.0.1:{port}", server.BaseUrl, "Bound strictly to 127.0.0.1");

            using var second = new LocalPurchaseApiServer(
                () => db.Read(_ => products.List()),
                () => purchases,
                port: port);
            var conflictCaught = false;
            try
            {
                second.Start();
            }
            catch (InvalidOperationException ex)
            {
                conflictCaught = ex.Message.Contains(port.ToString(), StringComparison.Ordinal);
            }
            AssertTrue(conflictCaught, "Second server on same port reports useful port conflict error");

            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler);
            using var msg = new HttpRequestMessage(HttpMethod.Get, $"{server.BaseUrl}/api/purchases");
            msg.Headers.Add("Origin", "http://localhost:5173");
            var httpRes = client.Send(msg);
            var payload = httpRes.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, httpRes.StatusCode, $"Live HTTP GET /api/purchases returns 200 (body: {payload})");
            AssertTrue(payload.Contains("INV-LIVE", StringComparison.Ordinal), "Live response contains desktop SQLite receipt");

            server.Stop();
            AssertTrue(!server.IsRunning, "Server stops cleanly");
        }
    }
}
