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
    private string? _activeBearerToken;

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
        var sales = new SaleStore(db);
        var auth = new AuthStore(db);
        var sessions = new AuthSessionManager(auth);
        var dashboard = new DashboardStore(db, products);
        var reports = new ReportsStore(db);
        var bootstrapped = sessions.BootstrapOwnerAndCreateSession(
            new BootstrapOwnerInput("test_owner", "Test Owner", "TestOwnerPass!99"),
            clientKind: "test-http");
        _activeBearerToken = bootstrapped.AccessToken;

        var server = new LocalPurchaseApiServer(
            listProducts: () => db.Read(_ => products.List()),
            getPurchases: () => purchases,
            getAuth: () => auth,
            getSessions: () => sessions,
            port: port,
            getSales: () => sales,
            getDashboard: () => dashboard,
            getReports: () => reports);
        return (db, products, purchases, server);
    }

    private (SqliteDatabase Db, ProductStore Products, PurchaseStore Purchases, SaleStore Sales, LocalPurchaseApiServer Server)
        CreatePosFixture(DateOnly fixedToday)
    {
        var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db, todayProvider: () => fixedToday);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db, todayProvider: () => fixedToday);
        var auth = new AuthStore(db);
        var sessions = new AuthSessionManager(auth);
        var dashboard = new DashboardStore(db, products, () => fixedToday);
        var reports = new ReportsStore(db, () => fixedToday);
        var bootstrapped = sessions.BootstrapOwnerAndCreateSession(
            new BootstrapOwnerInput("test_owner", "Test Owner", "TestOwnerPass!99"),
            clientKind: "test-http");
        _activeBearerToken = bootstrapped.AccessToken;

        var server = new LocalPurchaseApiServer(
            listProducts: () => db.Read(_ => products.List()),
            getPurchases: () => purchases,
            getAuth: () => auth,
            getSessions: () => sessions,
            getSales: () => sales,
            getDashboard: () => dashboard,
            getReports: () => reports);
        return (db, products, purchases, sales, server);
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

    private LocalApiRequest MakeReq(
        string method,
        string path,
        string? body = null,
        string? origin = "http://localhost:5173",
        string? host = "127.0.0.1:5174",
        string? contentType = "application/json",
        Dictionary<string, string>? query = null,
        string? authorization = null) =>
        new(
            Method: method,
            Path: path,
            Query: query ?? new Dictionary<string, string>(),
            Host: host,
            Origin: origin,
            ContentType: contentType,
            Body: body ?? string.Empty,
            Authorization: authorization ?? (_activeBearerToken is null ? null : $"Bearer {_activeBearerToken}"));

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

            var secondAuth = new AuthStore(db);
            var secondSessions = new AuthSessionManager(secondAuth);
            using var second = new LocalPurchaseApiServer(
                () => db.Read(_ => products.List()),
                () => purchases,
                () => secondAuth,
                () => secondSessions,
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

            using (var unauthMsg = new HttpRequestMessage(HttpMethod.Get, $"{server.BaseUrl}/api/purchases"))
            {
                unauthMsg.Headers.Add("Origin", "http://localhost:5173");
                var unauthRes = client.Send(unauthMsg);
                AssertEqual(HttpStatusCode.Unauthorized, unauthRes.StatusCode, "Live HTTP GET /api/purchases without bearer token returns 401");
            }

            using var msg = new HttpRequestMessage(HttpMethod.Get, $"{server.BaseUrl}/api/purchases");
            msg.Headers.Add("Origin", "http://localhost:5173");
            msg.Headers.Add("Authorization", $"Bearer {_activeBearerToken}");
            var httpRes = client.Send(msg);
            var payload = httpRes.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, httpRes.StatusCode, $"Live HTTP GET /api/purchases returns 200 (body: {payload})");
            AssertTrue(payload.Contains("INV-LIVE", StringComparison.Ordinal), "Live response contains desktop SQLite receipt");

            server.Stop();
            AssertTrue(!server.IsRunning, "Server stops cleanly");
        }
    }

    public void HttpApi_PostsOpeningStockListMovementsAndUpdatesProductsStock()
    {
        var (db, products, purchases, server) = CreateFixture();
        using (db)
        using (server)
        {
            var yogurt = products.Save(new JsonObject
            {
                ["nameEn"] = "Yogurt",
                ["shortLabel"] = "YOGURT",
                ["category"] = "Dairy",
                ["sellMode"] = "weight",
                ["unit"] = "litre",
                ["purchaseCost"] = 45.0,
                ["sellingPrice"] = 70.0,
                ["isActive"] = true,
                ["batchTracking"] = true,
                ["expiryTracking"] = true,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
            });
            var yogurtId = yogurt["id"]!.GetValue<string>();
            var tomatoId = SaveSampleProductId(products, "Tomato", active: true);

            // Check /api/products exposes purchaseCost, currentStock, batchTracking, expiryTracking
            var initialProds = server.HandleRequest(MakeReq(
                "GET",
                "/api/products",
                query: new Dictionary<string, string> { ["status"] = "active" }));
            AssertEqual(200, initialProds.StatusCode, "Active products query succeeds");
            using (var doc = JsonDocument.Parse(initialProds.Body))
            {
                var arr = doc.RootElement.GetProperty("products");
                var yItem = arr.EnumerateArray().First(p => p.GetProperty("id").GetString() == yogurtId);
                AssertEqual(45m, yItem.GetProperty("purchaseCost").GetDecimal(), "purchaseCost exposed");
                AssertEqual(0m, yItem.GetProperty("currentStock").GetDecimal(), "Initial stock is 0");
                AssertTrue(yItem.GetProperty("batchTracking").GetBoolean(), "batchTracking exposed");
                AssertTrue(yItem.GetProperty("expiryTracking").GetBoolean(), "expiryTracking exposed");
            }

            // Confirm an inbound purchase on Tomato to prove opening-movements endpoint excludes 'inbound'.
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));
            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-INB", "2026-12-09", "2026-12-09", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 1_000_000, 1_000_000, 3_000, 0)]));
            purchases.Confirm(draft.Id);

            // Successful opening stock post via localhost HTTP endpoint
            var postBody = JsonSerializer.Serialize(new
            {
                openingStock = new
                {
                    requestId = "http-open-1",
                    productId = yogurtId,
                    quantity = 2.5m,
                    unitCost = 45.5m,
                    reason = "Opening cold room count",
                    batchNumber = "LOT-Y1",
                    expiryDate = "2020-01-15",
                    sourceDocumentId = "COUNT-HTTP-1",
                },
            });
            var postRes = server.HandleRequest(MakeReq("POST", "/api/inventory/opening-stock", body: postBody));
            AssertEqual(201, postRes.StatusCode, "First HTTP opening stock post returns 201");
            using (var postDoc = JsonDocument.Parse(postRes.Body))
            {
                AssertTrue(!postDoc.RootElement.GetProperty("alreadyPosted").GetBoolean(), "alreadyPosted false on first post");
                AssertEqual(2.5m, postDoc.RootElement.GetProperty("productCurrentStock").GetDecimal(), "Result reflects 2.5 physical stock");
                AssertEqual(2.5m, postDoc.RootElement.GetProperty("balance").GetProperty("quantity").GetDecimal(), "Lot balance quantity matches");
            }

            // Verify Products stock display (both ProductStore.Get and HTTP GET /api/products) reflects ledger balance
            AssertEqual(2.5m, products.Get(yogurtId)!["currentStock"]!.GetValue<decimal>(), "ProductStore currentStock reflects HTTP opening post");
            var afterProds = server.HandleRequest(MakeReq(
                "GET",
                "/api/products",
                query: new Dictionary<string, string> { ["status"] = "active" }));
            using (var afterDoc = JsonDocument.Parse(afterProds.Body))
            {
                var yItem = afterDoc.RootElement.GetProperty("products").EnumerateArray()
                    .First(p => p.GetProperty("id").GetString() == yogurtId);
                AssertEqual(2.5m, yItem.GetProperty("currentStock").GetDecimal(), "HTTP /api/products reflects committed ledger balance");
            }

            // Duplicate / repeated identical requestId -> idempotent 200 without double-crediting
            var retryRes = server.HandleRequest(MakeReq("POST", "/api/inventory/opening-stock", body: postBody));
            AssertEqual(200, retryRes.StatusCode, "Repeated identical requestId returns 200");
            using (var retryDoc = JsonDocument.Parse(retryRes.Body))
            {
                AssertTrue(retryDoc.RootElement.GetProperty("alreadyPosted").GetBoolean(), "Retry marks alreadyPosted=true");
                AssertEqual(2.5m, retryDoc.RootElement.GetProperty("productCurrentStock").GetDecimal(), "Retry does not double-credit");
            }

            // Same requestId with mismatched payload -> 409 CONFLICT_REQUEST_ID
            var conflictBody = JsonSerializer.Serialize(new
            {
                openingStock = new
                {
                    requestId = "http-open-1",
                    productId = yogurtId,
                    quantity = 9.0m,
                    unitCost = 45.5m,
                    reason = "Opening cold room count",
                    batchNumber = "LOT-Y1",
                    expiryDate = "2020-01-15",
                    sourceDocumentId = "COUNT-HTTP-1",
                },
            });
            var conflictRes = server.HandleRequest(MakeReq("POST", "/api/inventory/opening-stock", body: conflictBody));
            AssertEqual(409, conflictRes.StatusCode, "Mismatched requestId reuse returns 409");
            AssertTrue(conflictRes.Body.Contains("CONFLICT_REQUEST_ID:", StringComparison.Ordinal), "Conflict error code surfaced");

            // Invalid inputs -> 400 / 404 / 403 / 405 without mutating SQLite
            var badBatchBody = JsonSerializer.Serialize(new
            {
                openingStock = new
                {
                    requestId = "http-open-bad-batch",
                    productId = yogurtId,
                    quantity = 1m,
                    unitCost = 45m,
                    reason = "Test",
                    batchNumber = "",
                    expiryDate = "2027-01-01",
                },
            });
            AssertEqual(400, server.HandleRequest(MakeReq("POST", "/api/inventory/opening-stock", body: badBatchBody)).StatusCode, "Missing batch returns 400");

            var missingProdBody = JsonSerializer.Serialize(new
            {
                openingStock = new
                {
                    requestId = "http-open-missing-prod",
                    productId = "missing-id",
                    quantity = 1m,
                    unitCost = 45m,
                    reason = "Test",
                },
            });
            AssertEqual(400, server.HandleRequest(MakeReq("POST", "/api/inventory/opening-stock", body: missingProdBody)).StatusCode, "Missing product returns 400");

            var badOriginRes = server.HandleRequest(MakeReq("POST", "/api/inventory/opening-stock", body: postBody, origin: "https://evil.example"));
            AssertEqual(403, badOriginRes.StatusCode, "Disallowed origin blocked on opening-stock");

            AssertEqual(405, server.HandleRequest(MakeReq("GET", "/api/inventory/opening-stock")).StatusCode, "GET /api/inventory/opening-stock returns 405");
            AssertEqual(405, server.HandleRequest(MakeReq("POST", "/api/inventory/opening-movements", body: "{}")).StatusCode, "POST /api/inventory/opening-movements returns 405");

            // List opening movements -> returns only 'opening' (excludes Tomato 'inbound')
            var movsRes = server.HandleRequest(MakeReq("GET", "/api/inventory/opening-movements"));
            AssertEqual(200, movsRes.StatusCode, "GET /api/inventory/opening-movements returns 200");
            using (var movsDoc = JsonDocument.Parse(movsRes.Body))
            {
                var movs = movsDoc.RootElement.GetProperty("movements");
                AssertEqual(1, movs.GetArrayLength(), "Only opening movement returned");
                AssertEqual("opening", movs[0].GetProperty("movementType").GetString(), "Movement type is opening");
                AssertEqual("COUNT-HTTP-1", movs[0].GetProperty("sourceDocumentId").GetString(), "Source doc preserved");
            }
            AssertEqual(2.5m, products.Get(yogurtId)!["currentStock"]!.GetValue<decimal>(), "Yogurt stock unaffected by conflicts/errors");
        }
    }

    public void HttpApi_ConfirmsPurchaseReceiptUpdatesLedgerStockAndHandlesErrors()
    {
        var (db, products, purchases, server) = CreateFixture();
        using (db)
        using (server)
        {
            var tomatoId = SaveSampleProductId(products, "Tomato");
            var trackedSaved = products.Save(new JsonObject
            {
                ["nameEn"] = "Fresh Paneer",
                ["shortLabel"] = "PANEER",
                ["category"] = "Dairy",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["sellingPrice"] = 320.0,
                ["isActive"] = true,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
                ["expiryTracking"] = true,
            });
            var trackedId = trackedSaved["id"]!.GetValue<string>();
            var sup = purchases.SaveSupplier(new SupplierInput(null, "SUP-CFM", "Farm Fresh Supply"));

            var draftBody = JsonSerializer.Serialize(new
            {
                supplierId = sup.Id,
                supplierInvoiceNo = "INV-HTTP-CFM-1",
                invoiceDate = "2026-12-09",
                receivedDate = "2026-12-09",
                purchaseOrderRef = "PO-CFM-1",
                notes = "Confirm via HTTP",
                taxMode = "exclusive",
                discount = 0,
                items = new[]
                {
                    new
                    {
                        productId = tomatoId,
                        orderedQty = 4.0,
                        receivedQty = 3.5,
                        unitCost = 40.0,
                        taxRate = 5.0,
                        batchNumber = "B-TOM-1",
                        expiryDate = "",
                    },
                },
            });
            var createRes = server.HandleRequest(MakeReq("POST", "/api/purchases/drafts", body: draftBody));
            AssertEqual(201, createRes.StatusCode, "Draft created via HTTP API");
            string receiptId;
            using (var createDoc = JsonDocument.Parse(createRes.Body))
            {
                receiptId = createDoc.RootElement.GetProperty("receipt").GetProperty("id").GetString()!;
                AssertEqual("draft", createDoc.RootElement.GetProperty("receipt").GetProperty("status").GetString(), "Initial status is draft");
            }
            AssertEqual(0m, products.Get(tomatoId)!["currentStock"]!.GetValue<decimal>(), "Draft receipt does not alter ledger stock");

            // Disallowed Origin & wrong HTTP method are rejected safely
            var badOriginRes = server.HandleRequest(MakeReq(
                "POST",
                $"/api/purchases/{receiptId}/confirm",
                origin: "http://evil.example:5173"));
            AssertEqual(403, badOriginRes.StatusCode, "Disallowed origin cannot confirm purchase");

            var badMethodRes = server.HandleRequest(MakeReq("GET", $"/api/purchases/{receiptId}/confirm"));
            AssertEqual(405, badMethodRes.StatusCode, "GET on confirm endpoint returns 405");

            // Confirm via HTTP API -> 200 received + inbound ledger movement + ProductStore/HTTP products stock updated
            var confirmRes = server.HandleRequest(MakeReq("POST", $"/api/purchases/{receiptId}/confirm"));
            AssertEqual(200, confirmRes.StatusCode, "POST /api/purchases/{id}/confirm returns 200");
            using (var confirmDoc = JsonDocument.Parse(confirmRes.Body))
            {
                var r = confirmDoc.RootElement.GetProperty("receipt");
                AssertEqual("received", r.GetProperty("status").GetString(), "Confirmed status is received");
                AssertEqual("INV-HTTP-CFM-1", r.GetProperty("supplierInvoiceNo").GetString(), "Invoice preserved");
            }

            AssertEqual(3.5m, products.Get(tomatoId)!["currentStock"]!.GetValue<decimal>(), "ProductStore currentStock updated to 3.5");
            var prodsRes = server.HandleRequest(MakeReq(
                "GET",
                "/api/products",
                query: new Dictionary<string, string> { ["status"] = "active" }));
            AssertEqual(200, prodsRes.StatusCode, "GET /api/products returns 200");
            using (var prodsDoc = JsonDocument.Parse(prodsRes.Body))
            {
                var tomatoJson = prodsDoc.RootElement.GetProperty("products").EnumerateArray()
                    .First(p => p.GetProperty("id").GetString() == tomatoId);
                AssertEqual(3.5m, tomatoJson.GetProperty("currentStock").GetDecimal(), "HTTP /api/products reflects confirmed stock");
            }

            // Repeated confirmation -> 409 INVALID_STATUS without duplicate stock or movement
            var repeatRes = server.HandleRequest(MakeReq("POST", $"/api/purchases/{receiptId}/confirm"));
            AssertEqual(409, repeatRes.StatusCode, "Duplicate confirm returns 409");
            AssertTrue(repeatRes.Body.Contains("INVALID_STATUS:", StringComparison.Ordinal), "Duplicate confirm returns INVALID_STATUS");
            AssertEqual(3.5m, products.Get(tomatoId)!["currentStock"]!.GetValue<decimal>(), "Duplicate confirm does not double-credit stock");

            // Missing receipt -> 404 RECEIPT_NOT_FOUND
            var missingRes = server.HandleRequest(MakeReq("POST", "/api/purchases/missing-receipt/confirm"));
            AssertEqual(404, missingRes.StatusCode, "Missing confirm target returns 404");
            AssertTrue(missingRes.Body.Contains("RECEIPT_NOT_FOUND", StringComparison.Ordinal), "Missing confirm error surfaced");

            // Invalid draft (missing expiry for expiryTracking product) -> 400 without partial mutation
            var invalidDraft = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-NO-EXP", "2026-12-09", "2026-12-09", "", "", "exclusive", 0,
                [new PurchaseLineInput(trackedId, 2_000_000, 2_000_000, 32_000, 500, "LOT-1", "")]));
            var invalidRes = server.HandleRequest(MakeReq("POST", $"/api/purchases/{invalidDraft.Id}/confirm"));
            AssertEqual(400, invalidRes.StatusCode, "Invalid confirmation draft returns 400");
            AssertTrue(invalidRes.Body.Contains("INVALID_EXPIRY_DATE:", StringComparison.Ordinal), "Expiry validation surfaced");
            AssertEqual("draft", purchases.Get(invalidDraft.Id)!.Status, "Failed confirm leaves status as draft");
            AssertEqual(0m, products.Get(trackedId)!["currentStock"]!.GetValue<decimal>(), "Failed confirm leaves stock unchanged at 0");
        }
    }

    public void HttpApi_PosCheckoutValidatesStockAppliesFefoHandlesRetryAndUpdatesProductsStock()
    {
        var today = new DateOnly(2026, 12, 9);
        var (db, products, purchases, _, server) = CreatePosFixture(today);
        using (db)
        using (server)
        {
            var milk = products.Save(new JsonObject
            {
                ["nameEn"] = "Fresh Milk",
                ["shortLabel"] = "MILK",
                ["category"] = "Dairy",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["pricingBaseQty"] = 1.0,
                ["sellingPrice"] = 60.0,
                ["batchTracking"] = true,
                ["expiryTracking"] = true,
                ["isActive"] = true,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
            });
            var milkId = milk["id"]!.GetValue<string>();

            purchases.PostOpeningStock(new OpeningStockInput("exp-1", milkId, 4_000_000, 4_000, "Expired", "LOT-EXP", "2026-12-01"));
            purchases.PostOpeningStock(new OpeningStockInput("ok-1", milkId, 1_000_000, 4_200, "Lot 1", "LOT-1", "2026-12-10"));
            purchases.PostOpeningStock(new OpeningStockInput("ok-2", milkId, 2_000_000, 4_500, "Lot 2", "LOT-2", "2026-12-20"));

            // GET /api/products?status=active exposes POS pricing + sellableStock/expiredStock
            var prodsRes = server.HandleRequest(MakeReq("GET", "/api/products", query: new Dictionary<string, string> { ["status"] = "active" }));
            AssertEqual(200, prodsRes.StatusCode, "GET /api/products returns 200");
            using (var pDoc = JsonDocument.Parse(prodsRes.Body))
            {
                var item = pDoc.RootElement.GetProperty("products").EnumerateArray().First(p => p.GetProperty("id").GetString() == milkId);
                AssertEqual(60m, item.GetProperty("sellingPrice").GetDecimal(), "sellingPrice exposed");
                AssertEqual(7m, item.GetProperty("currentStock").GetDecimal(), "physical currentStock is 7");
                AssertEqual(3m, item.GetProperty("sellableStock").GetDecimal(), "sellableStock excludes expired");
                AssertEqual(4m, item.GetProperty("expiredStock").GetDecimal(), "expiredStock isolated");
            }

            // Disallowed Origin / GET method checks
            AssertEqual(403, server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: "{}", origin: "http://evil.example:5173")).StatusCode, "Disallowed origin blocked");
            AssertEqual(405, server.HandleRequest(MakeReq("GET", "/api/pos/checkout")).StatusCode, "GET /api/pos/checkout returns 405");

            // Request exceeding sellable (3.5 > 3.0 even though physical is 7.0) -> 409 INSUFFICIENT_STOCK
            var tooMuchBody = JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "http-sale-too-much",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 0,
                    paymentMethod = "upi",
                    receivedAmount = 0,
                    items = new[] { new { productId = milkId, quantity = 3.5m } },
                },
            });
            var tooMuchRes = server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: tooMuchBody));
            AssertEqual(409, tooMuchRes.StatusCode, "Insufficient sellable stock returns 409");
            AssertTrue(tooMuchRes.Body.Contains("INSUFFICIENT_STOCK:", StringComparison.Ordinal), "INSUFFICIENT_STOCK code surfaced");
            AssertEqual(3m, products.Get(milkId)!["sellableStock"]!.GetValue<decimal>(), "Rejected checkout leaves stock intact");

            // Valid FEFO checkout (1.5 kg -> exhausts LOT-1 1.0 + takes 0.5 from LOT-2)
            var validBody = JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "http-sale-1",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 10m, // 10% of 90 = 9 -> 81
                    paymentMethod = "cash",
                    receivedAmount = 100m,
                    items = new[] { new { productId = milkId, quantity = 1.5m } },
                },
            });
            var okRes = server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: validBody));
            AssertEqual(201, okRes.StatusCode, "First HTTP checkout returns 201");
            using (var okDoc = JsonDocument.Parse(okRes.Body))
            {
                AssertTrue(!okDoc.RootElement.GetProperty("alreadyCommitted").GetBoolean(), "alreadyCommitted false on first post");
                var saleEl = okDoc.RootElement.GetProperty("sale");
                AssertEqual("WP-0001", saleEl.GetProperty("invoiceNumber").GetString(), "Invoice WP-0001 assigned");
                AssertEqual(81m, saleEl.GetProperty("grandTotal").GetDecimal(), "Grand total reconciled");
                AssertEqual(19m, saleEl.GetProperty("changeAmount").GetDecimal(), "Change computed");
                var allocs = saleEl.GetProperty("allocations");
                AssertEqual(2, allocs.GetArrayLength(), "2 FEFO lot allocations");
                AssertEqual("LOT-1", allocs[0].GetProperty("batchNumber").GetString(), "LOT-1 selected first");
                AssertEqual("LOT-2", allocs[1].GetProperty("batchNumber").GetString(), "LOT-2 selected second");
                AssertEqual(1.5m, okDoc.RootElement.GetProperty("updatedStocks")[0].GetProperty("sellableStock").GetDecimal(), "Updated sellable stock returned");
            }
            AssertEqual(1.5m, products.Get(milkId)!["sellableStock"]!.GetValue<decimal>(), "ProductStore reflects 1.5 sellable after sale");

            // Idempotent retry -> 200 without double deduction
            var retryRes = server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: validBody));
            AssertEqual(200, retryRes.StatusCode, "Retry returns 200");
            using (var retryDoc = JsonDocument.Parse(retryRes.Body))
            {
                AssertTrue(retryDoc.RootElement.GetProperty("alreadyCommitted").GetBoolean(), "alreadyCommitted true on retry");
                AssertEqual("WP-0001", retryDoc.RootElement.GetProperty("sale").GetProperty("invoiceNumber").GetString(), "Retry returns original invoice");
            }
            AssertEqual(1.5m, products.Get(milkId)!["sellableStock"]!.GetValue<decimal>(), "Retry does not double-deduct stock");

            // Conflicting key reuse -> 409 CONFLICT_REQUEST_ID
            var conflictBody = JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "http-sale-1",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 0,
                    paymentMethod = "upi",
                    receivedAmount = 0,
                    items = new[] { new { productId = milkId, quantity = 0.5m } },
                },
            });
            var conflictRes = server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: conflictBody));
            AssertEqual(409, conflictRes.StatusCode, "Mismatched idempotency key returns 409");
            AssertTrue(conflictRes.Body.Contains("CONFLICT_REQUEST_ID:", StringComparison.Ordinal), "Conflict error surfaced");
            AssertEqual(1.5m, products.Get(milkId)!["sellableStock"]!.GetValue<decimal>(), "Conflict leaves stock untouched");
        }
    }

    public void HttpApi_InventoryBalancesWastageAndAdjustmentsUpdateStocksSafely()
    {
        var today = new DateOnly(2026, 12, 9);
        var (db, products, purchases, _, server) = CreatePosFixture(today);
        using (db)
        using (server)
        {
            var milk = products.Save(new JsonObject
            {
                ["nameEn"] = "Curd",
                ["shortLabel"] = "CURD",
                ["category"] = "Dairy",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["sellingPrice"] = 80.0,
                ["batchTracking"] = true,
                ["expiryTracking"] = true,
                ["isActive"] = true,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
            });
            var curdId = milk["id"]!.GetValue<string>();

            purchases.PostOpeningStock(new OpeningStockInput("exp-lot", curdId, 3_000_000, 4_000, "Expired", "LOT-EXP", "2020-01-01"));
            purchases.PostOpeningStock(new OpeningStockInput("fresh-lot", curdId, 2_000_000, 4_500, "Fresh", "LOT-OK", "2099-12-31"));

            // GET /api/inventory/balances returns lot expiry metadata
            var balRes = server.HandleRequest(MakeReq(
                "GET",
                "/api/inventory/balances",
                query: new Dictionary<string, string> { ["productId"] = curdId }));
            AssertEqual(200, balRes.StatusCode, "GET /api/inventory/balances returns 200");
            using (var balDoc = JsonDocument.Parse(balRes.Body))
            {
                var arr = balDoc.RootElement.GetProperty("balances");
                AssertEqual(2, arr.GetArrayLength(), "2 positive lots returned");
                AssertTrue(arr.EnumerateArray().Any(l => l.GetProperty("batchNumber").GetString() == "LOT-EXP" && l.GetProperty("isExpired").GetBoolean()), "Expired lot flagged");
            }

            // POST wastage -> 201, drops expiredStock without touching sellableStock
            var wastBody = JsonSerializer.Serialize(new
            {
                adjustment = new
                {
                    requestId = "http-wast-1",
                    movementType = "wastage",
                    productId = curdId,
                    quantity = -2.0m,
                    unitCost = 0m,
                    reason = "Discarded expired curd",
                    batchNumber = "LOT-EXP",
                    expiryDate = "2020-01-01",
                },
            });
            var wastRes = server.HandleRequest(MakeReq("POST", "/api/inventory/adjustments", body: wastBody));
            AssertEqual(201, wastRes.StatusCode, "First wastage post returns 201");
            using (var wDoc = JsonDocument.Parse(wastRes.Body))
            {
                AssertEqual(3.0m, wDoc.RootElement.GetProperty("productCurrentStock").GetDecimal(), "Total drops to 3");
                AssertEqual(2.0m, wDoc.RootElement.GetProperty("productSellableStock").GetDecimal(), "Sellable stays 2");
                AssertEqual(1.0m, wDoc.RootElement.GetProperty("productExpiredStock").GetDecimal(), "Expired drops to 1");
            }

            // Over-deduction -> 409 INSUFFICIENT_STOCK
            var overBody = JsonSerializer.Serialize(new
            {
                adjustment = new
                {
                    requestId = "http-wast-over",
                    movementType = "wastage",
                    productId = curdId,
                    quantity = -5.0m,
                    unitCost = 0m,
                    reason = "Too much",
                    batchNumber = "LOT-EXP",
                    expiryDate = "2020-01-01",
                },
            });
            var overRes = server.HandleRequest(MakeReq("POST", "/api/inventory/adjustments", body: overBody));
            AssertEqual(409, overRes.StatusCode, "Negative balance adjustment returns 409");
            AssertTrue(overRes.Body.Contains("INSUFFICIENT_STOCK:", StringComparison.Ordinal), "INSUFFICIENT_STOCK surfaced");

            // Invalid movementType -> 400
            var badTypeBody = JsonSerializer.Serialize(new
            {
                adjustment = new
                {
                    requestId = "http-bad-type",
                    movementType = "sale",
                    productId = curdId,
                    quantity = -0.5m,
                    unitCost = 0m,
                    reason = "Bad type",
                    batchNumber = "LOT-OK",
                    expiryDate = "2099-12-31",
                },
            });
            AssertEqual(400, server.HandleRequest(MakeReq("POST", "/api/inventory/adjustments", body: badTypeBody)).StatusCode, "Disallowed movementType returns 400");

            // GET /api/inventory/movements?type=wastage,adjustment returns posted movement
            var movRes = server.HandleRequest(MakeReq(
                "GET",
                "/api/inventory/movements",
                query: new Dictionary<string, string> { ["type"] = "wastage,adjustment" }));
            AssertEqual(200, movRes.StatusCode, "GET /api/inventory/movements returns 200");
            using (var mDoc = JsonDocument.Parse(movRes.Body))
            {
                AssertEqual(1, mDoc.RootElement.GetProperty("movements").GetArrayLength(), "1 wastage movement returned");
                AssertEqual("wastage", mDoc.RootElement.GetProperty("movements")[0].GetProperty("movementType").GetString(), "Type matches");
            }

            // Dispatcher unit check for inventory.postAdjustment + inventory.listBalances
            using var dispDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                requestId = "disp-1",
                adjustment = new
                {
                    requestId = "disp-adj-1",
                    movementType = "adjustment",
                    productId = curdId,
                    quantity = -0.5m,
                    unitCost = 0m,
                    reason = "Damage shrinkage",
                    batchNumber = "LOT-OK",
                    expiryDate = "2099-12-31",
                },
            }));
            var dispJson = JsonSerializer.Serialize(
                InventoryBridgeDispatcher.Dispatch("inventory.postAdjustment", dispDoc.RootElement, products, purchases));
            using var dispOut = JsonDocument.Parse(dispJson);
            AssertEqual(1.5m, dispOut.RootElement.GetProperty("productSellableStock").GetDecimal(), "Dispatcher adjustment updates sellable stock to 1.5");
        }
    }

    public void HttpApi_PosSalesReturnsListContextPostRetryConflictAndErrors()
    {
        var fixedToday = new DateOnly(2026, 12, 9);
        var (db, products, purchases, sales, server) = CreatePosFixture(fixedToday);
        using (db)
        using (server)
        {
            var beanId = SaveSampleProductId(products, "French Beans", active: true);
            purchases.PostOpeningStock(new OpeningStockInput(
                RequestId: "open-bean-1",
                ProductId: beanId,
                QuantityMicros: 3_000_000L,
                UnitCostPaise: 3000L,
                Reason: "Opening beans",
                BatchNumber: "",
                ExpiryDate: ""));

            var sale = sales.FinalizeSale(new FinalizeSaleInput(
                "http-sale-ret-1",
                "cust-1",
                "Meera Nair",
                0,
                "upi",
                0,
                [new PosCheckoutLineInput(beanId, 2_000_000L)])).Sale;

            // GET /api/pos/sales
            var listRes = server.HandleRequest(MakeReq(
                "GET",
                "/api/pos/sales",
                query: new Dictionary<string, string> { ["search"] = "Meera" }));
            AssertEqual(200, listRes.StatusCode, "GET /api/pos/sales returns 200");
            using (var listDoc = JsonDocument.Parse(listRes.Body))
            {
                AssertEqual(1, listDoc.RootElement.GetProperty("sales").GetArrayLength(), "One matching sale listed");
                AssertEqual(sale.InvoiceNumber, listDoc.RootElement.GetProperty("sales")[0].GetProperty("invoiceNumber").GetString(), "Invoice matches");
            }

            // GET /api/pos/sales/{id} -> 200 and 404 for unknown
            var getRes = server.HandleRequest(MakeReq("GET", $"/api/pos/sales/{sale.Id}"));
            AssertEqual(200, getRes.StatusCode, "GET /api/pos/sales/{id} returns 200");
            AssertEqual(404, server.HandleRequest(MakeReq("GET", "/api/pos/sales/missing-id")).StatusCode, "Unknown sale returns 404");

            // POST /api/pos/returns -> 201, retry -> 200, conflict -> 409, over-return -> 409
            var retBody = JsonSerializer.Serialize(new
            {
                saleReturn = new
                {
                    idempotencyKey = "http-ret-key-1",
                    saleId = sale.Id,
                    refundMethod = "original",
                    lines = new[]
                    {
                        new
                        {
                            saleLineId = sale.Lines[0].Id,
                            quantity = 0.5m,
                            condition = "resellable",
                            reason = "Extra bag",
                        },
                    },
                },
            });

            var postRes = server.HandleRequest(MakeReq("POST", "/api/pos/returns", body: retBody));
            AssertEqual(201, postRes.StatusCode, "First POST /api/pos/returns returns 201");
            using (var rDoc = JsonDocument.Parse(postRes.Body))
            {
                AssertTrue(!rDoc.RootElement.GetProperty("alreadyCommitted").GetBoolean(), "Not alreadyCommitted on first call");
                AssertEqual("RET-0001", rDoc.RootElement.GetProperty("returnRecord").GetProperty("returnNumber").GetString(), "RET-0001 returned");
                AssertEqual(1.5m, rDoc.RootElement.GetProperty("updatedStocks")[0].GetProperty("sellableStock").GetDecimal(), "Updated sellableStock = 1.5 returned");
            }

            var retryRes = server.HandleRequest(MakeReq("POST", "/api/pos/returns", body: retBody));
            AssertEqual(200, retryRes.StatusCode, "Retry POST /api/pos/returns returns 200");
            using (var retryDoc = JsonDocument.Parse(retryRes.Body))
            {
                AssertTrue(retryDoc.RootElement.GetProperty("alreadyCommitted").GetBoolean(), "Retry flags alreadyCommitted=true");
            }

            var conflictBody = JsonSerializer.Serialize(new
            {
                saleReturn = new
                {
                    idempotencyKey = "http-ret-key-1",
                    saleId = sale.Id,
                    refundMethod = "cash",
                    lines = new[]
                    {
                        new
                        {
                            saleLineId = sale.Lines[0].Id,
                            quantity = 0.5m,
                            condition = "resellable",
                            reason = "Extra bag",
                        },
                    },
                },
            });
            var conflictRes = server.HandleRequest(MakeReq("POST", "/api/pos/returns", body: conflictBody));
            AssertEqual(409, conflictRes.StatusCode, "Mismatched idempotencyKey returns 409");

            var overBody = JsonSerializer.Serialize(new
            {
                saleReturn = new
                {
                    idempotencyKey = "http-ret-over",
                    saleId = sale.Id,
                    refundMethod = "cash",
                    lines = new[]
                    {
                        new
                        {
                            saleLineId = sale.Lines[0].Id,
                            quantity = 2.0m,
                            condition = "damaged",
                            reason = "Too many",
                        },
                    },
                },
            });
            var overRes = server.HandleRequest(MakeReq("POST", "/api/pos/returns", body: overBody));
            AssertEqual(409, overRes.StatusCode, "Over-return returns 409");

            // Dispatcher pos.listSales / pos.getSale / pos.postReturn parity
            using var dListReq = JsonDocument.Parse("{\"requestId\":\"d1\",\"search\":\"WP-0001\"}");
            var dListJson = JsonSerializer.Serialize(PosBridgeDispatcher.Dispatch("pos.listSales", dListReq.RootElement, products, sales));
            using var dListDoc = JsonDocument.Parse(dListJson);
            AssertEqual(1, dListDoc.RootElement.GetProperty("sales").GetArrayLength(), "Bridge pos.listSales returns sale");

            using var dGetReq = JsonDocument.Parse(JsonSerializer.Serialize(new { requestId = "d2", id = sale.InvoiceNumber }));
            var dGetJson = JsonSerializer.Serialize(PosBridgeDispatcher.Dispatch("pos.getSale", dGetReq.RootElement, products, sales));
            using var dGetDoc = JsonDocument.Parse(dGetJson);
            AssertEqual(1.5m, dGetDoc.RootElement.GetProperty("context").GetProperty("lineStates")[0].GetProperty("returnableQty").GetDecimal(), "Remaining returnableQty = 1.5");
        }
    }

    public void HttpApi_OrdersFiltersStatusDetailAndBridgeParity_DoNotMutateStock()
    {
        var day1 = new DateOnly(2026, 12, 8);
        var (db, products, purchases, salesDay1, server) = CreatePosFixture(day1);
        using (db)
        using (server)
        {
            var okraObj = products.Save(new JsonObject
            {
                ["nameEn"] = "Okra",
                ["shortLabel"] = "OKRA",
                ["category"] = "Vegetables",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["sellingPrice"] = 60.0,
                ["isActive"] = true,
                ["batchTracking"] = true,
                ["expiryTracking"] = true,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
            });
            var okraId = okraObj["id"]!.GetValue<string>();
            purchases.PostOpeningStock(new OpeningStockInput(
                "open-okra", okraId, 4_000_000L, 3000L, "Opening", "OKR-1", "2026-12-30"));

            var s1 = salesDay1.FinalizeSale(new FinalizeSaleInput(
                "api-ord-1", "c1", "Karthik", 0, "upi", 0,
                [new PosCheckoutLineInput(okraId, 1_000_000L)])).Sale;

            var salesDay2 = new SaleStore(db, todayProvider: () => new DateOnly(2026, 12, 9));
            var s2 = salesDay2.FinalizeSale(new FinalizeSaleInput(
                "api-ord-2", "c2", "Divya", 0, "cash", 10000L,
                [new PosCheckoutLineInput(okraId, 1_500_000L)])).Sale;

            var movBefore = db.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM stock_movements;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            });

            var filteredRes = server.HandleRequest(MakeReq(
                "GET",
                "/api/pos/sales",
                query: new Dictionary<string, string>
                {
                    ["search"] = "Divya",
                    ["businessDate"] = "2026-12-09",
                    ["paymentMethod"] = "cash",
                }));
            AssertEqual(200, filteredRes.StatusCode, "Filtered GET /api/pos/sales returns 200");
            using (var doc = JsonDocument.Parse(filteredRes.Body))
            {
                var arr = doc.RootElement.GetProperty("sales");
                AssertEqual(1, arr.GetArrayLength(), "Combined HTTP filters return matching sale");
                var row = arr[0];
                AssertEqual(s2.InvoiceNumber, row.GetProperty("invoiceNumber").GetString(), "Invoice matches");
                AssertEqual("completed", row.GetProperty("status").GetString(), "Summary status exposed");
                AssertEqual(90m, row.GetProperty("netCollected").GetDecimal(), "Net collected exposed");
            }

            var detailRes = server.HandleRequest(MakeReq("GET", $"/api/pos/sales/{s2.Id}"));
            AssertEqual(200, detailRes.StatusCode, "GET /api/pos/sales/{id} returns 200");
            using (var detDoc = JsonDocument.Parse(detailRes.Body))
            {
                var saleNode = detDoc.RootElement.GetProperty("context").GetProperty("sale");
                AssertEqual("recorded", saleNode.GetProperty("payment").GetProperty("status").GetString(), "Payment detail included");
                AssertEqual(100m, saleNode.GetProperty("payment").GetProperty("receivedAmount").GetDecimal(), "Tender received amount included");
                AssertEqual("OKR-1", saleNode.GetProperty("allocations")[0].GetProperty("batchNumber").GetString(), "FEFO lot allocation included");
            }

            using var bridgeReq = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                requestId = "ord-bridge-1",
                search = "Karthik",
                businessDate = "2026-12-08",
                paymentMethod = "upi",
            }));
            var bridgeJson = JsonSerializer.Serialize(
                PosBridgeDispatcher.Dispatch("pos.listSales", bridgeReq.RootElement, products, salesDay2));
            using (var brDoc = JsonDocument.Parse(bridgeJson))
            {
                AssertEqual(s1.Id, brDoc.RootElement.GetProperty("sales")[0].GetProperty("id").GetString(), "Bridge pos.listSales forwards businessDate & paymentMethod");
            }

            var movAfter = db.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM stock_movements;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            });
            AssertEqual(movBefore, movAfter, "HTTP/bridge invoice reads never mutate stock");
        }
    }

    public void HttpApi_HeldBillsCrudRepriceConcurrencyAndAtomicCheckout()
    {
        var fixedToday = new DateOnly(2026, 12, 9);
        var (db, products, purchases, sales, server) = CreatePosFixture(fixedToday);
        using (db)
        using (server)
        {
            var mangoObj = products.Save(new JsonObject
            {
                ["nameEn"] = "Mango",
                ["shortLabel"] = "MANGO",
                ["category"] = "Fruits",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["sellingPrice"] = 100.0,
                ["isActive"] = true,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
            });
            var mangoId = mangoObj["id"]!.GetValue<string>();
            purchases.PostOpeningStock(new OpeningStockInput(
                "open-mango", mangoId, 4_000_000L, 5000L, "Opening", "", ""));

            // POST /api/pos/held-bills -> 201
            var createBody = JsonSerializer.Serialize(new
            {
                heldBill = new
                {
                    idempotencyKey = "api-hold-1",
                    customerId = "c1",
                    customerName = "Meera Nair",
                    discountPercent = 0,
                    paymentMethod = "upi",
                    note = "Lane 2",
                    lines = new[] { new { productId = mangoId, quantity = 1.5m } },
                },
            });
            var postRes = server.HandleRequest(MakeReq("POST", "/api/pos/held-bills", body: createBody));
            AssertEqual(201, postRes.StatusCode, "POST /api/pos/held-bills returns 201");
            string billId;
            string lineId;
            using (var cDoc = JsonDocument.Parse(postRes.Body))
            {
                var hb = cDoc.RootElement.GetProperty("heldBill");
                billId = hb.GetProperty("id").GetString()!;
                lineId = hb.GetProperty("lines")[0].GetProperty("id").GetString()!;
                AssertEqual("HLD-0001", hb.GetProperty("holdNumber").GetString(), "Hold number HLD-0001 returned");
                AssertEqual(1L, hb.GetProperty("version").GetInt64(), "Version 1 returned");
            }

            // Change Mango catalogue price to Rs 120 -> GET reports priceChanged = true, snapshot still Rs 100.
            mangoObj["sellingPrice"] = 120.0;
            mangoObj["sellingPricePaise"] = 12000L;
            products.Save(mangoObj);

            var listRes = server.HandleRequest(MakeReq("GET", "/api/pos/held-bills"));
            AssertEqual(200, listRes.StatusCode, "GET /api/pos/held-bills returns 200");
            using (var lDoc = JsonDocument.Parse(listRes.Body))
            {
                var hb = lDoc.RootElement.GetProperty("heldBills")[0];
                AssertTrue(hb.GetProperty("hasPriceChanges").GetBoolean(), "List exposes hasPriceChanges=true");
                AssertEqual(100m, hb.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal(), "Snapshot stays Rs 100");
                AssertEqual(120m, hb.GetProperty("lines")[0].GetProperty("currentUnitPrice").GetDecimal(), "Live catalogue Rs 120 surfaced");
            }

            // PUT reprice with stale version -> 409; valid version -> 200 v2 Rs 120.
            var stalePutBody = JsonSerializer.Serialize(new
            {
                heldBill = new
                {
                    id = billId,
                    expectedVersion = 99,
                    idempotencyKey = "api-hold-reprice-stale",
                    customerId = "c1",
                    customerName = "Meera Nair",
                    discountPercent = 0,
                    paymentMethod = "upi",
                    note = "Lane 2",
                    repriceToCurrent = true,
                    lines = new[] { new { productId = mangoId, quantity = 1.5m, sourceCartLineId = lineId } },
                },
            });
            AssertEqual(409, server.HandleRequest(MakeReq("PUT", $"/api/pos/held-bills/{billId}", body: stalePutBody)).StatusCode, "Stale version PUT returns 409");

            var repriceBody = JsonSerializer.Serialize(new
            {
                heldBill = new
                {
                    id = billId,
                    expectedVersion = 1,
                    idempotencyKey = "api-hold-reprice-ok",
                    customerId = "c1",
                    customerName = "Meera Nair",
                    discountPercent = 0,
                    paymentMethod = "upi",
                    note = "Repriced",
                    repriceToCurrent = true,
                    lines = new[] { new { productId = mangoId, quantity = 1.5m, sourceCartLineId = lineId } },
                },
            });
            var putRes = server.HandleRequest(MakeReq("PUT", $"/api/pos/held-bills/{billId}", body: repriceBody));
            AssertEqual(200, putRes.StatusCode, "Valid reprice PUT returns 200");
            using (var pDoc = JsonDocument.Parse(putRes.Body))
            {
                var hb = pDoc.RootElement.GetProperty("heldBill");
                AssertEqual(2L, hb.GetProperty("version").GetInt64(), "Version bumped to 2");
                AssertEqual(120m, hb.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal(), "Repriced unitPrice updated to 120");
                lineId = hb.GetProperty("lines")[0].GetProperty("id").GetString()!;
            }

            // Atomic checkout via POST /api/pos/checkout with heldBillId + expectedHeldBillVersion=2
            var checkoutBody = JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "api-sale-from-hold",
                    customerId = "c1",
                    customerName = "Meera Nair",
                    discountPercent = 0,
                    paymentMethod = "upi",
                    receivedAmount = 0,
                    heldBillId = billId,
                    expectedHeldBillVersion = 2,
                    items = new[] { new { productId = mangoId, quantity = 1.5m, sourceCartLineId = lineId } },
                },
            });
            var coRes = server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: checkoutBody));
            AssertEqual(201, coRes.StatusCode, "Checkout completing held bill returns 201");
            using (var coDoc = JsonDocument.Parse(coRes.Body))
            {
                AssertEqual(180m, coDoc.RootElement.GetProperty("sale").GetProperty("grandTotal").GetDecimal(), "Repriced Rs 120 * 1.5 = Rs 180");
            }

            // Double checkout & discard on completed bill must return 409 HELD_BILL_NOT_ACTIVE; missing -> 404
            AssertEqual(409, server.HandleRequest(MakeReq("POST", $"/api/pos/held-bills/{billId}/discard", body: "{}")).StatusCode, "Discard after completion returns 409");
            AssertEqual(404, server.HandleRequest(MakeReq("GET", "/api/pos/held-bills/missing-hold")).StatusCode, "Missing held bill returns 404");

            // Dispatcher bridge parity check
            using var dHoldReq = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                requestId = "dh-1",
                heldBill = new
                {
                    idempotencyKey = "disp-hold-1",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 0,
                    paymentMethod = "cash",
                    note = "Dispatcher bill",
                    lines = new[] { new { productId = mangoId, quantity = 0.5m } },
                },
            }));
            var dHoldJson = JsonSerializer.Serialize(PosBridgeDispatcher.Dispatch("pos.holdBill", dHoldReq.RootElement, products, sales));
            using var dHoldDoc = JsonDocument.Parse(dHoldJson);
            var dId = dHoldDoc.RootElement.GetProperty("heldBill").GetProperty("id").GetString()!;

            using var dListReq = JsonDocument.Parse("{\"requestId\":\"dh-2\"}");
            var dListJson = JsonSerializer.Serialize(PosBridgeDispatcher.Dispatch("pos.listHeldBills", dListReq.RootElement, products, sales));
            using var dListDoc = JsonDocument.Parse(dListJson);
            AssertEqual(1, dListDoc.RootElement.GetProperty("heldBills").GetArrayLength(), "Bridge pos.listHeldBills returns active held bill");

            using var dDiscReq = JsonDocument.Parse(JsonSerializer.Serialize(new { requestId = "dh-3", id = dId, expectedVersion = 1 }));
            var dDiscJson = JsonSerializer.Serialize(PosBridgeDispatcher.Dispatch("pos.discardHeldBill", dDiscReq.RootElement, products, sales));
            using var dDiscDoc = JsonDocument.Parse(dDiscJson);
            AssertEqual("discarded", dDiscDoc.RootElement.GetProperty("heldBill").GetProperty("status").GetString(), "Bridge pos.discardHeldBill discards held bill");
        }
    }

    public void HttpApi_ShiftsOpenMovementsCashVsCardTrackingCloseAndBridgeParity()
    {
        var fixedToday = new DateOnly(2026, 12, 10);
        var (db, products, purchases, sales, server) = CreatePosFixture(fixedToday);
        using (db)
        using (server)
        {
            var beanId = SaveSampleProductId(products, "French Beans", active: true);
            purchases.PostOpeningStock(new OpeningStockInput("open-beans", beanId, 5_000_000L, 4000L, "Opening", "", ""));

            // GET /api/pos/shifts/active initially null -> 200
            var initialActive = server.HandleRequest(MakeReq("GET", "/api/pos/shifts/active"));
            AssertEqual(200, initialActive.StatusCode, "GET /api/pos/shifts/active succeeds");
            AssertTrue(JsonDocument.Parse(initialActive.Body).RootElement.GetProperty("shift").ValueKind == JsonValueKind.Null, "No active shift initially");

            // POST /api/pos/shifts/open -> 201 (Rs 300 float)
            var openBody = JsonSerializer.Serialize(new
            {
                shift = new
                {
                    idempotencyKey = "api-shf-open-1",
                    openingCash = 300.0m,
                    openedBy = "Counter 01",
                    openingNote = "Start",
                },
            });
            var openRes = server.HandleRequest(MakeReq("POST", "/api/pos/shifts/open", body: openBody));
            AssertEqual(201, openRes.StatusCode, "POST /api/pos/shifts/open returns 201");
            string shiftId;
            using (var oDoc = JsonDocument.Parse(openRes.Body))
            {
                shiftId = oDoc.RootElement.GetProperty("shift").GetProperty("id").GetString()!;
                AssertEqual("SHF-0001", oDoc.RootElement.GetProperty("shift").GetProperty("shiftNumber").GetString(), "SHF-0001 opened");
            }

            // Second open rejected -> 409
            var dupOpenRes = server.HandleRequest(MakeReq("POST", "/api/pos/shifts/open", body: JsonSerializer.Serialize(new
            {
                shift = new { idempotencyKey = "api-shf-open-2", openingCash = 100.0m },
            })));
            AssertEqual(409, dupOpenRes.StatusCode, "Duplicate open shift returns 409");

            // Record cash sale (Rs 120) and card sale (Rs 60) through HTTP checkout.
            server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "api-shf-s1",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 0,
                    paymentMethod = "cash",
                    receivedAmount = 200m,
                    items = new[] { new { productId = beanId, quantity = 2.0m } },
                },
            })));
            server.HandleRequest(MakeReq("POST", "/api/pos/checkout", body: JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "api-shf-s2",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 0,
                    paymentMethod = "card",
                    receivedAmount = 0m,
                    items = new[] { new { productId = beanId, quantity = 1.0m } },
                },
            })));

            // Cash movement: cash_in Rs 50 -> 201
            var movRes = server.HandleRequest(MakeReq("POST", $"/api/pos/shifts/{shiftId}/cash-movements", body: JsonSerializer.Serialize(new
            {
                movement = new
                {
                    idempotencyKey = "api-cmov-1",
                    shiftId,
                    movementType = "cash_in",
                    amount = 50.0m,
                    reason = "Change coins",
                },
            })));
            AssertEqual(201, movRes.StatusCode, "POST cash movement returns 201");
            var movVersion = JsonDocument.Parse(movRes.Body).RootElement.GetProperty("shift").GetProperty("version").GetInt64();

            // Close shift with counted cash Rs 480 (expected = 300 + 120 + 50 = 470, discrepancy = +10) -> 200
            var closeRes = server.HandleRequest(MakeReq("POST", $"/api/pos/shifts/{shiftId}/close", body: JsonSerializer.Serialize(new
            {
                close = new
                {
                    idempotencyKey = "api-shf-close-1",
                    shiftId,
                    expectedVersion = movVersion,
                    countedCash = 480.0m,
                    closingNote = "Counted drawer",
                },
            })));
            AssertEqual(200, closeRes.StatusCode, "POST /api/pos/shifts/{id}/close returns 200");
            using (var clDoc = JsonDocument.Parse(closeRes.Body))
            {
                var sh = clDoc.RootElement.GetProperty("shift");
                AssertEqual(470m, sh.GetProperty("expectedCash").GetDecimal(), "Expected cash = Rs 470 (card sale excluded)");
                AssertEqual(60m, sh.GetProperty("cardSales").GetDecimal(), "Card sale tracked separately as Rs 60");
                AssertEqual(10m, sh.GetProperty("discrepancy").GetDecimal(), "Discrepancy = +Rs 10");
            }

            // Double close -> 409, unknown shift -> 404
            AssertEqual(409, server.HandleRequest(MakeReq("POST", $"/api/pos/shifts/{shiftId}/close", body: JsonSerializer.Serialize(new
            {
                close = new { idempotencyKey = "api-shf-close-2", shiftId, expectedVersion = 1, countedCash = 480m },
            }))).StatusCode, "Double close returns 409");
            AssertEqual(404, server.HandleRequest(MakeReq("GET", "/api/pos/shifts/missing-shift")).StatusCode, "Missing shift returns 404");

            // Bridge dispatcher list & get check
            using var bListReq = JsonDocument.Parse("{\"requestId\":\"bs-1\"}");
            var bListJson = JsonSerializer.Serialize(PosBridgeDispatcher.Dispatch("pos.listShifts", bListReq.RootElement, products, sales));
            AssertEqual(1, JsonDocument.Parse(bListJson).RootElement.GetProperty("shifts").GetArrayLength(), "Bridge pos.listShifts returns 1 closed shift");
        }
    }

    public void HttpApi_DashboardReturnsAuthenticatedSummaryAndRejectsMissingBearer()
    {
        var (db, _, _, server) = CreateFixture();
        using (db)
        using (server)
        {
            var res = server.HandleRequest(MakeReq("GET", "/api/dashboard"));
            AssertEqual(200, res.StatusCode, "GET /api/dashboard succeeds for an authenticated actor");

            using var doc = JsonDocument.Parse(res.Body);
            var root = doc.RootElement;
            AssertTrue(!string.IsNullOrWhiteSpace(root.GetProperty("businessDate").GetString()),
                "Dashboard includes a business date");
            AssertEqual(0, root.GetProperty("sales").GetProperty("count").GetInt32(),
                "Empty database has no sales");
            AssertEqual(0L, root.GetProperty("sales").GetProperty("netPaise").GetInt64(),
                "Empty database has zero net paise");
            AssertTrue(!root.GetProperty("grossMargin").GetProperty("available").GetBoolean(),
                "Gross margin is unavailable without sales");
            AssertEqual(0, root.GetProperty("recentActivity").GetArrayLength(),
                "Empty database has no recent activity");

            var unauthorized = server.HandleRequest(MakeReq("GET", "/api/dashboard", authorization: ""));
            AssertEqual(401, unauthorized.StatusCode, "Missing bearer token is rejected");
        }
    }

    public void HttpApi_ReportsReturnsAuthenticatedStockReportAndRejectsMissingBearer()
    {
        var (db, _, _, server) = CreateFixture();
        using (db)
        using (server)
        {
            var res = server.HandleRequest(MakeReq(
                "GET",
                "/api/reports",
                query: new Dictionary<string, string> { ["type"] = "stock" }));
            AssertEqual(200, res.StatusCode, "GET /api/reports succeeds for an authenticated actor");

            using var doc = JsonDocument.Parse(res.Body);
            var root = doc.RootElement;
            AssertEqual("stock", root.GetProperty("type").GetString(),
                "Reports endpoint returns the requested report type");
            AssertTrue(root.GetProperty("columns").GetArrayLength() > 0,
                "Stock report includes column metadata");
            AssertEqual(0, root.GetProperty("rows").GetArrayLength(),
                "Empty database has no stock rows");
            AssertTrue(root.GetProperty("metrics").GetArrayLength() > 0,
                "Stock report includes totals");

            var unauthorized = server.HandleRequest(
                MakeReq(
                    "GET",
                    "/api/reports",
                    query: new Dictionary<string, string> { ["type"] = "stock" },
                    authorization: ""));
            AssertEqual(401, unauthorized.StatusCode, "Missing bearer token is rejected");
        }
    }
}
