using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class SecuritySessionAndAuthTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public SecuritySessionAndAuthTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-sec312-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-sec312.db");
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
            // Ignore transient Windows file lock on cleanup.
        }
    }

    public void SessionCreation_AndLifecycle_EnforcesCredentialsInactiveExpiryLogoutAndInvalidation()
    {
        var clock = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

        using var db = new SqliteDatabase(_dbPath);
        var auth = new AuthStore(db, () => clock, maxFailedAttempts: 3, lockoutDuration: TimeSpan.FromMinutes(15));
        var sessions = new AuthSessionManager(
            auth,
            utcNow: () => clock,
            sessionLifetime: TimeSpan.FromHours(2),
            idleTimeout: TimeSpan.FromMinutes(30));

        var owner = sessions.BootstrapOwnerAndCreateSession(
            new BootstrapOwnerInput("owner_main", "Owner Main", "OwnerSecret!123"),
            clientKind: "test-host");
        AssertTrue(!string.IsNullOrWhiteSpace(owner.AccessToken), "Bootstrap issues high-entropy session token");
        AssertTrue(owner.AccessToken.Length >= 40, "Session token must be unpredictable >= 256-bit");
        AssertTrue(sessions.ValidateToken(owner.AccessToken) is not null, "Fresh bootstrap token validates");

        // Invalid credentials must not create session
        var badPw = sessions.CreateSessionWithPassword("owner_main", "WrongPass!123");
        AssertTrue(!badPw.Succeeded && badPw.AccessToken is null, "Wrong password must not issue token");

        var cashier = auth.CreateUser(
            new CreateUserInput("cashier_a", "Cashier A", "CashierSecret!123", ["cashier"], Pin: "4321"),
            actorUserId: owner.User.Id);
        var badPin = sessions.CreateSessionWithPin("cashier_a", "9999");
        AssertTrue(!badPin.Succeeded && badPin.AccessToken is null, "Wrong PIN must not issue token");

        var cashierPinSession = sessions.CreateSessionWithPin("cashier_a", "4321", "desktop-webview");
        AssertTrue(cashierPinSession.Succeeded && cashierPinSession.AccessToken is not null, "Valid PIN creates session");

        // Idle timeout slides while active, then expires cleanly when idle window passes.
        clock = clock.AddMinutes(20);
        AssertTrue(sessions.ValidateToken(cashierPinSession.AccessToken) is not null, "Token remains valid before idle expiry and refreshes idle window");
        clock = clock.AddMinutes(31);
        AssertTrue(sessions.ValidateToken(cashierPinSession.AccessToken) is null, "Expired idle session must be rejected");

        // Fresh login, then deactivate user -> active sessions immediately fail validation.
        var reLogin = sessions.CreateSessionWithPassword("cashier_a", "CashierSecret!123");
        AssertTrue(reLogin.Succeeded && reLogin.AccessToken is not null);
        sessions.SetUserActiveAuthorized(owner.Actor, cashier.Id, isActive: false);
        AssertTrue(sessions.ValidateToken(reLogin.AccessToken) is null, "Deactivating user must invalidate active session");
        var blockedInactive = sessions.CreateSessionWithPassword("cashier_a", "CashierSecret!123");
        AssertTrue(!blockedInactive.Succeeded && blockedInactive.Code == "USER_INACTIVE", "Inactive user cannot create new session");

        // Fresh owner login after clock advance, then logout revokes active session immediately.
        var ownerFresh = sessions.CreateSessionWithPassword("owner_main", "OwnerSecret!123", "test-host");
        AssertTrue(ownerFresh.Succeeded && ownerFresh.AccessToken is not null, "Owner can log in cleanly");
        var revoked = sessions.RevokeToken(ownerFresh.AccessToken, "manual_test_logout");
        AssertTrue(revoked, "Logout revokes active session");
        AssertTrue(sessions.ValidateToken(ownerFresh.AccessToken) is null, "Revoked token cannot validate after logout");
    }

    public void WebViewBridge_EnforcesPermissionsLeastPrivilegeAndBlocksPrivilegeEscalation()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db);
        var auth = new AuthStore(db);
        var sessions = new AuthSessionManager(auth);
        var router = new DesktopBridgeRouter(products, purchases, sales, auth, sessions);

        var prodId = CreateActiveProduct(products, "Organic Basmati", price: 120m);
        purchases.PostOpeningStock(new OpeningStockInput("seed-open-1", prodId, 20_000_000L, 8_000L, "Seed"));

        // Unauthenticated status reports needsBootstrap=true, zero user info; protected commands rejected.
        var initStatus = ToNode(Dispatch(router, "auth.status", new { }));
        AssertTrue(initStatus["needsBootstrap"]!.GetValue<bool>(), "Initial status needs bootstrap");
        AssertTrue(!initStatus["authenticated"]!.GetValue<bool>(), "Initial status is unauthenticated");

        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "product.list", new { }),
            "Unauthenticated product.list must fail",
            "AUTH_REQUIRED");
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.checkout", new { checkout = new { idempotencyKey = "unauth-1", items = Array.Empty<object>() } }),
            "Unauthenticated pos.checkout must fail",
            "AUTH_REQUIRED");
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.listUsers", new { }),
            "Unauthenticated auth.listUsers must fail",
            "AUTH_REQUIRED");

        // Bootstrap Owner through bridge once; second bootstrap fails.
        var boot = ToNode(Dispatch(router, "auth.bootstrapOwner", new
        {
            username = "root_owner",
            displayName = "Root Owner",
            password = "RootOwnerPass!123",
        }));
        AssertTrue(boot["authenticated"]!.GetValue<bool>(), "Bootstrap signs in owner natively");
        AssertTrue(boot["accessToken"] is null, "WebView bridge must NOT expose bearer/session token to JS storage");
        AssertTrue(boot["recoveryKey"]!.GetValue<string>().StartsWith("GWPOS-", StringComparison.Ordinal));
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.bootstrapOwner", new { username = "evil", displayName = "Evil", password = "EvilPass!123" }),
            "Second bootstrap must be rejected",
            "BOOTSTRAP_ALREADY_COMPLETED");

        // Create least-privilege users as Owner (and confirm safe DTO omits all hashes).
        var managerRes = ToNode(Dispatch(router, "auth.createUser", new
        {
            username = "mgr1",
            displayName = "Store Manager",
            password = "ManagerPass!123",
            roleCodes = new[] { "manager" },
        }));
        AssertTrue(managerRes["user"]!["passwordHash"] is null && managerRes["user"]!["recoveryKeyHash"] is null);

        var mgrId = managerRes["user"]!["id"]!.GetValue<string>();
        var ownerId = boot["user"]!["id"]!.GetValue<string>();

        Dispatch(router, "auth.createUser", new
        {
            username = "cashier1",
            displayName = "Cashier One",
            password = "CashierPass!123",
            roleCodes = new[] { "cashier" },
        });
        Dispatch(router, "auth.createUser", new
        {
            username = "weigh1",
            displayName = "Weigh Op",
            password = "WeighPass!123",
            roleCodes = new[] { "weighing_operator" },
        });
        Dispatch(router, "auth.createUser", new
        {
            username = "clerk1",
            displayName = "Inv Clerk",
            password = "ClerkPass!123",
            roleCodes = new[] { "inventory_clerk" },
        });
        Dispatch(router, "auth.createUser", new
        {
            username = "auditor1",
            displayName = "Store Auditor",
            password = "AuditorPass!123",
            roleCodes = new[] { "auditor" },
        });

        // Switch to Cashier -> can sell 0% discount, DENIED on discount override, return approve, product save, purchases, users.
        Dispatch(router, "auth.login", new { username = "cashier1", password = "CashierPass!123" });
        var cashSale = ToNode(Dispatch(router, "pos.checkout", new
        {
            checkout = new
            {
                idempotencyKey = "cashier-sale-1",
                paymentMethod = "cash",
                receivedAmount = 200m,
                items = new[] { new { productId = prodId, quantity = 1.0m } },
            },
        }));
        var saleId = cashSale["sale"]!["id"]!.GetValue<string>();
        var saleLineId = cashSale["sale"]!["lines"]![0]!["id"]!.GetValue<string>();

        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.checkout", new
            {
                checkout = new
                {
                    idempotencyKey = "cashier-disc-blocked",
                    paymentMethod = "cash",
                    discountPercent = 10m,
                    receivedAmount = 200m,
                    items = new[] { new { productId = prodId, quantity = 1.0m } },
                },
            }),
            "Cashier cannot apply discount override without pos.discount_override",
            "FORBIDDEN_PERMISSION");

        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.postReturn", new
            {
                saleReturn = new
                {
                    idempotencyKey = "cashier-ret-blocked",
                    saleId,
                    refundMethod = "cash",
                    lines = new[] { new { saleLineId, quantity = 0.5m, condition = "resellable", reason = "test" } },
                },
            }),
            "Cashier cannot commit return without pos.return_approve",
            "FORBIDDEN_PERMISSION");

        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "product.save", new { product = new { nameEn = "Blocked" } }),
            "Cashier cannot modify product catalog",
            "FORBIDDEN_PERMISSION");

        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.listUsers", new { }),
            "Cashier cannot list users",
            "FORBIDDEN_PERMISSION");

        // Switch to Weighing operator -> blocked from POS checkout & inventory adjustments.
        Dispatch(router, "auth.login", new { username = "weigh1", password = "WeighPass!123" });
        AssertTrue(ToNode(Dispatch(router, "product.list", new { }))["products"]!.AsArray().Count == 1, "Weighing operator can read catalog");
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.checkout", new
            {
                checkout = new
                {
                    idempotencyKey = "weigh-blocked",
                    paymentMethod = "cash",
                    receivedAmount = 200m,
                    items = new[] { new { productId = prodId, quantity = 1.0m } },
                },
            }),
            "Weighing operator cannot perform POS checkout",
            "FORBIDDEN_PERMISSION");

        // Switch to Inventory clerk -> can post opening stock & save supplier/purchase draft, blocked from POS checkout & product pricing write.
        Dispatch(router, "auth.login", new { username = "clerk1", password = "ClerkPass!123" });
        Dispatch(router, "inventory.postOpeningStock", new
        {
            openingStock = new
            {
                requestId = "clerk-open-1",
                productId = prodId,
                quantity = 2.0m,
                unitCost = 85.0m,
                reason = "Shelf topup",
            },
        });
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.checkout", new
            {
                checkout = new
                {
                    idempotencyKey = "clerk-checkout-blocked",
                    paymentMethod = "cash",
                    receivedAmount = 200m,
                    items = new[] { new { productId = prodId, quantity = 1.0m } },
                },
            }),
            "Inventory clerk cannot run POS checkout",
            "FORBIDDEN_PERMISSION");

        // Switch to Auditor -> read-only reports + audit events allowed; mutations denied.
        Dispatch(router, "auth.login", new { username = "auditor1", password = "AuditorPass!123" });
        AssertTrue(ToNode(Dispatch(router, "auth.listAuditEvents", new { limit = 50 }))["events"]!.AsArray().Count >= 4);
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "inventory.postOpeningStock", new
            {
                openingStock = new { requestId = "auditor-blocked", productId = prodId, quantity = 1m, unitCost = 10m, reason = "x" },
            }),
            "Auditor cannot mutate stock",
            "FORBIDDEN_PERMISSION");

        // Switch to Manager -> can create cashier & approve returns, CANNOT create/promote/deactivate/reset Owner!
        Dispatch(router, "auth.login", new { username = "mgr1", password = "ManagerPass!123" });
        Dispatch(router, "pos.postReturn", new
        {
            saleReturn = new
            {
                idempotencyKey = "mgr-ret-ok-1",
                saleId,
                refundMethod = "cash",
                lines = new[] { new { saleLineId, quantity = 0.5m, condition = "resellable", reason = "Customer changed mind" } },
            },
        });
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.createUser", new
            {
                username = "rogue_owner",
                displayName = "Rogue",
                password = "RoguePass!123",
                roleCodes = new[] { "owner" },
            }),
            "Manager cannot escalate by creating an Owner account",
            "OWNER_ROLE_REQUIRED");
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.setUserRoles", new { userId = mgrId, roleCodes = new[] { "owner" } }),
            "Manager cannot promote self to Owner",
            "OWNER_ROLE_REQUIRED");
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.setUserActive", new { userId = ownerId, isActive = false }),
            "Manager cannot deactivate Owner",
            "OWNER_ROLE_REQUIRED");
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "auth.resetPassword", new { userId = ownerId, newPassword = "HijackPassword!123" }),
            "Manager cannot reset Owner password",
            "OWNER_ROLE_REQUIRED");
    }

    public void HttpApi_EnforcesBearerTokensExpiryLogoutCorsAndRolesWithoutLeakingSecrets()
    {
        var clock = new DateTimeOffset(2026, 12, 10, 11, 0, 0, TimeSpan.Zero);

        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db);
        var auth = new AuthStore(db, () => clock);
        var sessions = new AuthSessionManager(
            auth,
            utcNow: () => clock,
            sessionLifetime: TimeSpan.FromHours(1),
            idleTimeout: TimeSpan.FromMinutes(15));
        using var server = new LocalPurchaseApiServer(
            listProducts: () => db.Read(_ => products.List()),
            getPurchases: () => purchases,
            getAuth: () => auth,
            getSessions: () => sessions,
            getSales: () => sales);

        var prodId = CreateActiveProduct(products, "Raw Honey", price: 450m);
        purchases.PostOpeningStock(new OpeningStockInput("http-seed-1", prodId, 10_000_000L, 30_000L, "Seed"));

        // Health & auth status work unauthenticated cleanly.
        var health = server.HandleRequest(MakeHttpReq("GET", "/api/health"));
        AssertEqual(200, health.StatusCode, "GET /api/health returns 200");
        AssertTrue(health.Body.Contains("\"authRequired\":true", StringComparison.Ordinal));

        var statusBefore = server.HandleRequest(MakeHttpReq("GET", "/api/auth/status"));
        AssertEqual(200, statusBefore.StatusCode, "GET /api/auth/status returns 200");
        AssertTrue(statusBefore.Body.Contains("\"needsBootstrap\":true", StringComparison.Ordinal));

        // Protected routes reject missing, malformed, and random bearer tokens -> 401.
        AssertEqual(401, server.HandleRequest(MakeHttpReq("GET", "/api/products")).StatusCode, "Missing Bearer rejected with 401");
        AssertEqual(401, server.HandleRequest(MakeHttpReq("GET", "/api/purchases", authHeader: "Basic dXNlcjpwYXNz")).StatusCode, "Non-Bearer scheme rejected");
        AssertEqual(401, server.HandleRequest(MakeHttpReq("POST", "/api/pos/checkout", body: "{}", authHeader: "Bearer forged-token-xyz")).StatusCode, "Unknown Bearer token rejected");

        // CORS preflight allows Authorization header without wildcard.
        var preflight = server.HandleRequest(MakeHttpReq("OPTIONS", "/api/purchases", origin: "http://localhost:5173"));
        AssertEqual(204, preflight.StatusCode, "Preflight returns 204");
        AssertTrue(preflight.Headers["Access-Control-Allow-Headers"].Contains("Authorization", StringComparison.Ordinal), "CORS preflight permits Authorization header");
        AssertTrue(preflight.Headers["Access-Control-Allow-Origin"] != "*", "CORS origin must not be wildcard");

        // Bootstrap Owner over HTTP -> 201, subsequent bootstrap -> 409.
        var bootRes = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/auth/bootstrap-owner",
            body: JsonSerializer.Serialize(new { username = "http_owner", displayName = "HTTP Owner", password = "HttpOwnerPass!123" })));
        AssertEqual(201, bootRes.StatusCode, "First HTTP bootstrap succeeds");
        var ownerToken = JsonDocument.Parse(bootRes.Body).RootElement.GetProperty("accessToken").GetString()!;

        var secondBootRes = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/auth/bootstrap-owner",
            body: JsonSerializer.Serialize(new { username = "second", displayName = "Second", password = "SecondPass!123" })));
        AssertEqual(409, secondBootRes.StatusCode, "Second HTTP bootstrap rejected 409");

        // Disallowed Origin/Host STILL returns 403 even with a valid Owner bearer token!
        var badOriginWithToken = server.HandleRequest(MakeHttpReq(
            "GET",
            "/api/products",
            origin: "https://evil.example",
            authHeader: $"Bearer {ownerToken}"));
        AssertEqual(403, badOriginWithToken.StatusCode, "Host/Origin guard stays enforced even with Bearer token");

        // Create cashier over HTTP and log in as cashier.
        var createCashierRes = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/auth/users",
            body: JsonSerializer.Serialize(new
            {
                username = "http_cashier",
                displayName = "HTTP Cashier",
                password = "HttpCashierPass!123",
                roleCodes = new[] { "cashier" },
            }),
            authHeader: $"Bearer {ownerToken}"));
        AssertEqual(201, createCashierRes.StatusCode, "Owner creates cashier over HTTP");

        var loginCashierRes = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/auth/login",
            body: JsonSerializer.Serialize(new { username = "http_cashier", password = "HttpCashierPass!123" })));
        AssertEqual(200, loginCashierRes.StatusCode, "Cashier HTTP login succeeds");
        var cashierToken = JsonDocument.Parse(loginCashierRes.Body).RootElement.GetProperty("accessToken").GetString()!;

        // Cashier can checkout 0% discount -> 201, DENIED -> 403 on return approval and inventory adjustment.
        var saleRes = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/pos/checkout",
            body: JsonSerializer.Serialize(new
            {
                checkout = new
                {
                    idempotencyKey = "http-sale-1",
                    paymentMethod = "cash",
                    receivedAmount = 500m,
                    items = new[] { new { productId = prodId, quantity = 1.0m } },
                },
            }),
            authHeader: $"Bearer {cashierToken}"));
        AssertEqual(201, saleRes.StatusCode, "Cashier HTTP checkout succeeds");

        var blockedAdjustRes = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/inventory/opening-stock",
            body: JsonSerializer.Serialize(new
            {
                openingStock = new { requestId = "http-open-blocked", productId = prodId, quantity = 1m, unitCost = 100m, reason = "test" },
            }),
            authHeader: $"Bearer {cashierToken}"));
        AssertEqual(403, blockedAdjustRes.StatusCode, "Cashier HTTP opening-stock rejected with 403");

        // Idle timeout expiry causes HTTP 401.
        clock = clock.AddMinutes(16);
        var expiredRes = server.HandleRequest(MakeHttpReq("GET", "/api/products", authHeader: $"Bearer {cashierToken}"));
        AssertEqual(401, expiredRes.StatusCode, "Expired HTTP bearer token rejected with 401");

        // Fresh owner login over HTTP, then logout revokes token -> subsequent call fails with 401.
        var freshOwnerLogin = server.HandleRequest(MakeHttpReq(
            "POST",
            "/api/auth/login",
            body: JsonSerializer.Serialize(new { username = "http_owner", password = "HttpOwnerPass!123" })));
        AssertEqual(200, freshOwnerLogin.StatusCode, "Fresh owner HTTP login succeeds");
        var freshOwnerToken = JsonDocument.Parse(freshOwnerLogin.Body).RootElement.GetProperty("accessToken").GetString()!;

        var logoutRes = server.HandleRequest(MakeHttpReq("POST", "/api/auth/logout", body: "{}", authHeader: $"Bearer {freshOwnerToken}"));
        AssertEqual(200, logoutRes.StatusCode, "HTTP logout succeeds");
        var afterLogoutRes = server.HandleRequest(MakeHttpReq("GET", "/api/auth/users", authHeader: $"Bearer {freshOwnerToken}"));
        AssertEqual(401, afterLogoutRes.StatusCode, "Logged-out Bearer token fails with 401");

        // Audit logs must never contain raw password or bearer token strings.
        var auditRows = auth.ListAuditEvents(limit: 200);
        foreach (var ev in auditRows)
        {
            AssertTrue(!ev.DetailsJson.Contains(ownerToken, StringComparison.Ordinal), "Audit log must never leak owner bearer token");
            AssertTrue(!ev.DetailsJson.Contains(freshOwnerToken, StringComparison.Ordinal), "Audit log must never leak refreshed owner bearer token");
            AssertTrue(!ev.DetailsJson.Contains(cashierToken, StringComparison.Ordinal), "Audit log must never leak cashier bearer token");
            AssertTrue(!ev.DetailsJson.Contains("HttpOwnerPass!123", StringComparison.Ordinal), "Audit log must never leak plaintext password");
            AssertTrue(!ev.DetailsJson.Contains("HttpCashierPass!123", StringComparison.Ordinal), "Audit log must never leak plaintext cashier password");
        }
    }

    public void SpoofingProtection_AndActorAttribution_PopulatesNativeActorOnSalesReturnsShiftsCashAndPurchases()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db);
        var auth = new AuthStore(db);
        var sessions = new AuthSessionManager(auth, terminalId: "POS-TERM-01");
        var router = new DesktopBridgeRouter(products, purchases, sales, auth, sessions);

        var owner = sessions.BootstrapOwnerAndCreateSession(
            new BootstrapOwnerInput("owner_attr", "Owner Attr", "OwnerAttr!123"));
        var manager = auth.CreateUser(
            new CreateUserInput("mgr_attr", "Manager Attr", "MgrAttr!123", ["manager"]),
            owner.User.Id);
        var cashier = auth.CreateUser(
            new CreateUserInput("cashier_attr", "Cashier Attr", "CashAttr!123", ["cashier"]),
            owner.User.Id);

        var prodId = CreateActiveProduct(products, "Turmeric Powder", price: 240m);

        // Log in as Manager -> seed opening stock + confirm a purchase draft (with spoofed client fields ignored).
        Dispatch(router, "auth.login", new { username = "mgr_attr", password = "MgrAttr!123" });
        var sup = ToNode(Dispatch(router, "supplier.save", new
        {
            supplier = new { code = "SUP-A", name = "Spice House" },
        }))["supplier"]!;
        var draft = ToNode(Dispatch(router, "purchase.saveDraft", new
        {
            draft = new
            {
                actorUserId = owner.User.Id,
                approvedByUserId = owner.User.Id,
                supplierId = sup["id"]!.GetValue<string>(),
                supplierInvoiceNo = "INV-ATTR-1",
                invoiceDate = "2026-12-10",
                receivedDate = "2026-12-10",
                taxMode = "exclusive",
                discount = 0m,
                items = new[]
                {
                    new { productId = prodId, orderedQty = 5m, receivedQty = 5m, unitCost = 120m, taxRate = 0m },
                },
            },
        }))["receipt"]!;
        var draftId = draft["id"]!.GetValue<string>();
        Dispatch(router, "purchase.confirm", new { id = draftId, actorUserId = "spoofed", approvedByUserId = owner.User.Id });

        // Switch session natively to Cashier -> spoofed userId/openedBy/approvedBy in payload MUST be ignored.
        Dispatch(router, "auth.login", new { username = "cashier_attr", password = "CashAttr!123" });
        var openShiftRes = ToNode(Dispatch(router, "pos.openShift", new
        {
            shift = new
            {
                idempotencyKey = "attr-open-shf-1",
                openingCash = 500m,
                openedBy = "Spoofed Fake Boss",
                openedByUserId = owner.User.Id,
                openingNote = "Start",
            },
        }))["shift"]!;
        var shiftId = openShiftRes["id"]!.GetValue<string>();
        AssertEqual("Cashier Attr (cashier_attr)", openShiftRes["openedBy"]!.GetValue<string>(), "Shift openedBy must reflect native session, not spoofed client label");

        Dispatch(router, "pos.recordCashMovement", new
        {
            movement = new
            {
                idempotencyKey = "attr-cmov-1",
                shiftId,
                movementType = "cash_in",
                amount = 100m,
                reason = "Coins",
                actorUserId = owner.User.Id,
            },
        });

        var holdRes = ToNode(Dispatch(router, "pos.holdBill", new
        {
            heldBill = new
            {
                idempotencyKey = "attr-hold-1",
                paymentMethod = "cash",
                actorUserId = owner.User.Id,
                lines = new[] { new { productId = prodId, quantity = 1m } },
            },
        }))["heldBill"]!;
        var holdId = holdRes["id"]!.GetValue<string>();

        var saleRes = ToNode(Dispatch(router, "pos.checkout", new
        {
            checkout = new
            {
                idempotencyKey = "attr-sale-1",
                paymentMethod = "cash",
                receivedAmount = 300m,
                actorUserId = owner.User.Id,
                approvedByUserId = owner.User.Id,
                role = "owner",
                items = new[] { new { productId = prodId, quantity = 1m } },
            },
        }))["sale"]!;
        var saleId = saleRes["id"]!.GetValue<string>();
        var saleLineId = saleRes["lines"]![0]!["id"]!.GetValue<string>();

        Dispatch(router, "pos.closeShift", new
        {
            close = new
            {
                idempotencyKey = "attr-close-shf-1",
                shiftId,
                countedCash = 840m,
                closedByUserId = owner.User.Id,
                varianceApprovedByUserId = owner.User.Id,
            },
        });

        // Switch to Manager -> post return (with spoofed approver/actor fields ignored -> approved_by_user_id must stay NULL).
        Dispatch(router, "auth.login", new { username = "mgr_attr", password = "MgrAttr!123" });
        var retRes = ToNode(Dispatch(router, "pos.postReturn", new
        {
            saleReturn = new
            {
                idempotencyKey = "attr-ret-1",
                saleId,
                refundMethod = "cash",
                actorUserId = cashier.Id,
                approvedByUserId = owner.User.Id,
                lines = new[] { new { saleLineId, quantity = 0.5m, condition = "resellable", reason = "Returned" } },
            },
        }))["returnRecord"]!;
        var returnId = retRes["id"]!.GetValue<string>();

        // Verify persisted attribution columns directly in SQLite.
        db.Read(conn =>
        {
            AssertRowAttribution(conn, "purchases", draftId, manager.Id, expectedApprover: null);
            AssertRowAttribution(conn, "carts", holdId, cashier.Id, expectedApprover: null, checkApprover: false);
            AssertRowAttribution(conn, "sales", saleId, cashier.Id, expectedApprover: null, expectedTerminal: "POS-TERM-01");
            AssertRowAttribution(conn, "returns", returnId, manager.Id, expectedApprover: null, expectedTerminal: "POS-TERM-01");

            using (var cmCmd = conn.CreateCommand())
            {
                cmCmd.CommandText = "SELECT actor_user_id FROM cash_movements WHERE shift_id = $sid";
                cmCmd.Parameters.AddWithValue("$sid", shiftId);
                AssertEqual(cashier.Id, cmCmd.ExecuteScalar() as string, "cash_movements.actor_user_id attributed natively");
            }

            using (var shfCmd = conn.CreateCommand())
            {
                shfCmd.CommandText = "SELECT opened_by_user_id, closed_by_user_id, variance_approved_by_user_id FROM shifts WHERE id = $sid";
                shfCmd.Parameters.AddWithValue("$sid", shiftId);
                using var r = shfCmd.ExecuteReader();
                AssertTrue(r.Read(), "Shift row must exist");
                AssertEqual(cashier.Id, r.GetString(0), "shifts.opened_by_user_id matches cashier");
                AssertEqual(cashier.Id, r.GetString(1), "shifts.closed_by_user_id matches cashier");
                AssertTrue(r.IsDBNull(2), "shifts.variance_approved_by_user_id must stay NULL (no spoofed client approval)");
            }

            using (var smCmd = conn.CreateCommand())
            {
                smCmd.CommandText = "SELECT actor_user_id FROM stock_movements WHERE source_type = 'pos_sale' AND source_document_id = $sid";
                smCmd.Parameters.AddWithValue("$sid", saleId);
                AssertEqual(cashier.Id, smCmd.ExecuteScalar() as string, "POS sale stock movement attributed to cashier");
            }

            using (var rmCmd = conn.CreateCommand())
            {
                rmCmd.CommandText = "SELECT actor_user_id FROM stock_movements WHERE source_type = 'pos_return' AND source_document_id = $rid";
                rmCmd.Parameters.AddWithValue("$rid", returnId);
                AssertEqual(manager.Id, rmCmd.ExecuteScalar() as string, "POS return stock movement attributed to manager");
            }

            return true;
        });
    }

    public void AuditTrail_RecordsDeniedSensitiveOperationsWithoutLeakingSecretsOrTokens()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db);
        var auth = new AuthStore(db);
        var sessions = new AuthSessionManager(auth);
        var router = new DesktopBridgeRouter(products, purchases, sales, auth, sessions);
        using var server = new LocalPurchaseApiServer(
            listProducts: () => db.Read(_ => products.List()),
            getPurchases: () => purchases,
            getAuth: () => auth,
            getSessions: () => sessions,
            getSales: () => sales);

        var owner = sessions.BootstrapOwnerAndCreateSession(
            new BootstrapOwnerInput("audit_owner", "Audit Owner", "AuditOwnerPass!123"));
        var cashier = auth.CreateUser(
            new CreateUserInput("audit_cashier", "Audit Cashier", "AuditCashPass!123", ["cashier"], Pin: "8899"),
            owner.User.Id);
        var mgr = auth.CreateUser(
            new CreateUserInput("audit_mgr", "Audit Mgr", "AuditMgrPass!123", ["manager"]),
            owner.User.Id);

        // 1. Unauthorized bridge call without session
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.postReturn", new { saleReturn = new { } }),
            "Unauthenticated return fails",
            "AUTH_REQUIRED");

        // 2. Unauthorized HTTP call with forged token
        var badHttp = server.HandleRequest(MakeHttpReq("POST", "/api/inventory/opening-stock", body: "{}", authHeader: "Bearer leaked-forged-token-999"));
        AssertEqual(401, badHttp.StatusCode, "Forged HTTP bearer token fails");

        // 3. Cashier permission denial over bridge (pos.return_approve)
        Dispatch(router, "auth.login", new { username = "audit_cashier", password = "AuditCashPass!123" });
        AssertThrows<InvalidOperationException>(
            () => Dispatch(router, "pos.postReturn", new { saleReturn = new { } }),
            "Cashier return fails",
            "FORBIDDEN_PERMISSION");

        // 4. Manager owner-escalation denial over HTTP
        var mgrLogin = sessions.CreateSessionWithPassword("audit_mgr", "AuditMgrPass!123", "http-api");
        AssertTrue(mgrLogin.Succeeded && mgrLogin.AccessToken is not null);
        var escRes = server.HandleRequest(MakeHttpReq(
            "PUT",
            $"/api/auth/users/{owner.User.Id}/roles",
            body: JsonSerializer.Serialize(new { roleCodes = new[] { "cashier" } }),
            authHeader: $"Bearer {mgrLogin.AccessToken}"));
        AssertEqual(403, escRes.StatusCode, "Manager cannot demote Owner");

        var deniedEvents = auth.ListAuditEvents(limit: 100)
            .Where(e => e.Outcome == "denied")
            .ToList();

        AssertTrue(deniedEvents.Any(e => e.EventType == "auth.unauthorized_access" && e.TargetId == "pos.postReturn"),
            "Unauthorized bridge attempt audited");
        AssertTrue(deniedEvents.Any(e => e.EventType == "auth.unauthorized_access" && e.TargetId == "/api/inventory/opening-stock"),
            "Unauthorized HTTP attempt audited");
        AssertTrue(deniedEvents.Any(e =>
                e.EventType == "auth.permission_denied" &&
                e.ActorUserId == cashier.Id &&
                e.DetailsJson.Contains("pos.return_approve", StringComparison.Ordinal)),
            "Cashier permission denial audited with actor and missing permission");
        AssertTrue(deniedEvents.Any(e =>
                e.EventType == "user.roles_denied" &&
                e.ActorUserId == mgr.Id &&
                e.TargetId == owner.User.Id),
            "Manager owner-escalation attempt audited");

        var allEvents = auth.ListAuditEvents(limit: 200);
        foreach (var ev in allEvents)
        {
            AssertTrue(!ev.DetailsJson.Contains("AuditOwnerPass!123", StringComparison.Ordinal), "No owner password in audit details");
            AssertTrue(!ev.DetailsJson.Contains("AuditCashPass!123", StringComparison.Ordinal), "No cashier password in audit details");
            AssertTrue(!ev.DetailsJson.Contains("AuditMgrPass!123", StringComparison.Ordinal), "No manager password in audit details");
            AssertTrue(!ev.DetailsJson.Contains("8899", StringComparison.Ordinal), "No PIN in audit details");
            AssertTrue(!ev.DetailsJson.Contains("leaked-forged-token-999", StringComparison.Ordinal), "No forged bearer token in audit details");
            AssertTrue(!ev.DetailsJson.Contains(mgrLogin.AccessToken!, StringComparison.Ordinal), "No valid bearer token in audit details");
        }
    }

    private static object Dispatch(DesktopBridgeRouter router, string type, object payloadObj)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payloadObj));
        return router.Dispatch(type, doc.RootElement);
    }

    private static JsonObject ToNode(object dto) =>
        JsonNode.Parse(JsonSerializer.Serialize(dto))!.AsObject();

    private static LocalApiRequest MakeHttpReq(
        string method,
        string path,
        string? body = null,
        string? origin = "http://localhost:5173",
        string? host = "127.0.0.1:5174",
        string? authHeader = null) =>
        new(
            Method: method,
            Path: path,
            Query: new Dictionary<string, string>(),
            Host: host,
            Origin: origin,
            ContentType: "application/json",
            Body: body ?? string.Empty,
            Authorization: authHeader);

    private static string CreateActiveProduct(ProductStore products, string name, decimal price)
    {
        var saved = products.Save(new JsonObject
        {
            ["nameEn"] = name,
            ["shortLabel"] = name.ToUpperInvariant(),
            ["category"] = "Spices",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["pricingBaseQty"] = 1.0,
            ["sellingPrice"] = price,
            ["isActive"] = true,
            ["batchTracking"] = false,
            ["expiryTracking"] = false,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        return saved["id"]!.GetValue<string>();
    }

    private static void AssertRowAttribution(
        Microsoft.Data.Sqlite.SqliteConnection conn,
        string table,
        string rowId,
        string expectedActorId,
        string? expectedApprover,
        bool checkApprover = true,
        string? expectedTerminal = null)
    {
        using var cmd = conn.CreateCommand();
        var sql = checkApprover
            ? expectedTerminal is not null
                ? $"SELECT actor_user_id, approved_by_user_id, terminal_id FROM {table} WHERE id = $id"
                : $"SELECT actor_user_id, approved_by_user_id FROM {table} WHERE id = $id"
            : $"SELECT actor_user_id FROM {table} WHERE id = $id";
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", rowId);
        using var r = cmd.ExecuteReader();
        AssertTrue(r.Read(), $"Expected row in {table} ({rowId})");
        AssertEqual(expectedActorId, r.IsDBNull(0) ? null : r.GetString(0), $"{table}.actor_user_id");
        if (checkApprover)
        {
            AssertEqual(expectedApprover, r.IsDBNull(1) ? null : r.GetString(1), $"{table}.approved_by_user_id");
            if (expectedTerminal is not null)
                AssertEqual(expectedTerminal, r.IsDBNull(2) ? null : r.GetString(2), $"{table}.terminal_id");
        }
    }

    private static void AssertTrue(bool condition, string message = "Assertion failed")
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message}: expected '{expected}', actual '{actual}'.");
    }

    private static void AssertThrows<TException>(Action action, string message, string? expectedPrefix = null)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            if (expectedPrefix is not null &&
                !ex.Message.StartsWith(expectedPrefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{message}: expected error prefix '{expectedPrefix}', got '{ex.Message}'.");
            }
            return;
        }

        throw new InvalidOperationException($"{message} (no {typeof(TException).Name} thrown).");
    }

    public void AuthStatus_AndOptionalPin_TracksBootstrapLoginAndPinAvailabilitySafely()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db);
        var auth = new AuthStore(db);
        var sessions = new AuthSessionManager(auth);
        var router = new DesktopBridgeRouter(products, purchases, sales, auth, sessions);
        using var server = new LocalPurchaseApiServer(
            listProducts: () => db.Read(_ => products.List()),
            getPurchases: () => purchases,
            getAuth: () => auth,
            getSessions: () => sessions,
            getSales: () => sales);

        // 1. Simulate exact stringified WebView2 message from webview.ts before bootstrap
        var rawWebMsg = JsonSerializer.Serialize(new
        {
            type = "auth.status",
            payload = new { requestId = "req-init-1" },
        });
        var parsedOk = WebViewMessageParser.TryParse(
            JsonSerializer.Serialize(rawWebMsg),
            out var parsedMsg,
            out var reqId,
            out var parseErr);
        AssertTrue(parsedOk && parsedMsg is not null && parsedMsg.Type == "auth.status", $"Bridge parser must accept auth.status ({parseErr})");
        AssertEqual("req-init-1", reqId, "Request ID extracted");

        var preStatusBridge = ToNode(router.Dispatch(parsedMsg!.Type, parsedMsg.Payload));
        AssertTrue(preStatusBridge["needsBootstrap"]!.GetValue<bool>(), "Before bootstrap: needsBootstrap=true");
        AssertTrue(!preStatusBridge["authenticated"]!.GetValue<bool>(), "Before bootstrap: authenticated=false");
        AssertTrue(!preStatusBridge["hasPin"]!.GetValue<bool>(), "Before bootstrap: hasPin=false");
        AssertTrue(!preStatusBridge["pinLoginAvailable"]!.GetValue<bool>(), "Before bootstrap: pinLoginAvailable=false");

        var preStatusHttp = ToNode(JsonSerializer.Deserialize<object>(
            server.HandleRequest(MakeHttpReq("GET", "/api/auth/status")).Body)!);
        AssertTrue(preStatusHttp["needsBootstrap"]!.GetValue<bool>(), "HTTP status matches bridge before bootstrap");
        AssertTrue(!preStatusHttp["pinLoginAvailable"]!.GetValue<bool>(), "HTTP pinLoginAvailable=false before bootstrap");

        // 2. Bootstrap Owner without PIN -> no automatic default PIN created, hasPin=false, pinLoginAvailable=false
        Dispatch(router, "auth.bootstrapOwner", new
        {
            username = "pin_test_owner",
            displayName = "Owner NoPin",
            password = "OwnerPassword!99",
        });

        var postBootStatus = ToNode(Dispatch(router, "auth.status", new { }));
        AssertTrue(!postBootStatus["needsBootstrap"]!.GetValue<bool>(), "After bootstrap: needsBootstrap=false");
        AssertTrue(postBootStatus["authenticated"]!.GetValue<bool>(), "After bootstrap: authenticated=true");
        AssertTrue(!postBootStatus["hasPin"]!.GetValue<bool>(), "Owner has no PIN by default");
        AssertTrue(!postBootStatus["user"]!["hasPin"]!.GetValue<bool>(), "user.hasPin is false when no PIN configured");
        AssertTrue(!postBootStatus["pinLoginAvailable"]!.GetValue<bool>(), "pinLoginAvailable stays false when Owner has no PIN");

        // 3. Logout -> unauthenticated status shows authenticated=false & pinLoginAvailable=false
        Dispatch(router, "auth.logout", new { });
        var loggedOutStatus = ToNode(Dispatch(router, "auth.status", new { }));
        AssertTrue(!loggedOutStatus["needsBootstrap"]!.GetValue<bool>());
        AssertTrue(!loggedOutStatus["authenticated"]!.GetValue<bool>());
        AssertTrue(!loggedOutStatus["pinLoginAvailable"]!.GetValue<bool>());

        // 4. Login as Owner -> still hasPin=false, pinLoginAvailable=false
        Dispatch(router, "auth.login", new { username = "pin_test_owner", password = "OwnerPassword!99" });
        var afterOwnerLogin = ToNode(Dispatch(router, "auth.status", new { }));
        AssertTrue(afterOwnerLogin["authenticated"]!.GetValue<bool>());
        AssertTrue(!afterOwnerLogin["hasPin"]!.GetValue<bool>());
        AssertTrue(!afterOwnerLogin["pinLoginAvailable"]!.GetValue<bool>());

        // 5. Create cashier WITH explicit PIN -> pinLoginAvailable becomes true, Owner still has hasPin=false, Cashier has hasPin=true
        Dispatch(router, "auth.createUser", new
        {
            username = "pin_cashier",
            displayName = "Cashier With Pin",
            password = "CashierPassword!99",
            pin = "5678",
            roleCodes = new[] { "cashier" },
        });
        var ownerSeesPinAvail = ToNode(Dispatch(router, "auth.status", new { }));
        AssertTrue(!ownerSeesPinAvail["hasPin"]!.GetValue<bool>(), "Owner's own hasPin stays false");
        AssertTrue(ownerSeesPinAvail["pinLoginAvailable"]!.GetValue<bool>(), "Terminal pinLoginAvailable becomes true when active user has PIN");

        var cashierLogin = ToNode(Dispatch(router, "auth.verifyPin", new { username = "pin_cashier", pin = "5678" }));
        AssertTrue(cashierLogin["user"]!["hasPin"]!.GetValue<bool>(), "Cashier actor DTO exposes hasPin=true");
        var cashierStatus = ToNode(Dispatch(router, "auth.status", new { }));
        AssertTrue(cashierStatus["hasPin"]!.GetValue<bool>(), "Authenticated Cashier status exposes hasPin=true");
        AssertTrue(!cashierStatus.ToJsonString().Contains("5678", StringComparison.Ordinal), "PIN must never be leaked");
        AssertTrue(cashierStatus["pinHash"] is null, "PIN hash must never be exposed");
    }
}
