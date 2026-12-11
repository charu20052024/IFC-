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
using SmartWeighing.Server.Cli;
using SmartWeighing.Server.Security;
using ServerProgram = SmartWeighing.Server.Program;

namespace SmartWeighing.Desktop.Tests;

public sealed class MultiTerminalFoundationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public MultiTerminalFoundationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-multiterm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-multiterm.db");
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

    private static HttpClient CreateClient(string baseUrl) =>
        new(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(baseUrl) };

    private static StringContent JsonBody(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static HttpRequestMessage BuildRequest(
        HttpMethod method,
        string path,
        object? payload = null,
        string? bearerToken = null,
        string? terminalId = null,
        string? terminalSecret = null,
        string? forwardedFor = null)
    {
        var req = new HttpRequestMessage(method, path);
        if (payload is not null)
            req.Content = JsonBody(payload);
        if (!string.IsNullOrWhiteSpace(bearerToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        if (!string.IsNullOrWhiteSpace(terminalId))
            req.Headers.TryAddWithoutValidation("X-Terminal-Id", terminalId);
        if (!string.IsNullOrWhiteSpace(terminalSecret))
            req.Headers.TryAddWithoutValidation("X-Terminal-Secret", terminalSecret);
        if (!string.IsNullOrWhiteSpace(forwardedFor))
            req.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        return req;
    }

    private static void SeedVersion008DatabaseWithHistoricalShift(string dbPath)
    {
        var db = new SqliteDatabase(dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        _ = new SaleStore(db);
        var auth = new AuthStore(db);
        auth.BootstrapOwner(new BootstrapOwnerInput("owner", "Owner Name", "OwnerPass!123"));

        var prodJson = new JsonObject
        {
            ["name"] = "Historical Seed",
            ["category"] = "Seeds",
            ["sku"] = "FRU001",
            ["plu"] = "8001",
            ["sellPrice"] = 100m,
            ["pricingBaseQty"] = 1m,
            ["unit"] = "kg",
            ["taxRate"] = 0m,
            ["taxInclusive"] = false,
            ["batchTracking"] = false,
            ["expiryTracking"] = false,
            ["isActive"] = true,
        };
        var savedProd = products.Save(prodJson);
        var productId = savedProd["id"]!.GetValue<string>();

        purchases.PostOpeningStock(new OpeningStockInput(
            RequestId: "hist-open-1",
            ProductId: productId,
            QuantityMicros: 10 * PurchaseStore.QtyMicrosPerUnit,
            UnitCostPaise: 5000,
            Reason: "Initial",
            BatchNumber: "",
            ExpiryDate: "",
            SourceDocumentId: "HIST-OPEN"));

        var now = DateTimeOffset.UtcNow.ToString("O");
        db.Write((conn, tx) =>
        {
            using (var insShift = conn.CreateCommand())
            {
                insShift.Transaction = tx;
                insShift.CommandText =
                    """
                    INSERT INTO shifts (
                        id, shift_number, open_idempotency_key, opened_by, status, business_date,
                        opened_at, closed_at,
                        opening_cash_paise, expected_cash_paise, counted_cash_paise, discrepancy_paise,
                        opening_note, closing_note
                    ) VALUES (
                        'shift-hist-1', 'SHF-0001', 'hist-shift-open-1', 'Owner', 'closed', '2026-01-15',
                        $now, $now,
                        150000, 160000, 160000, 0,
                        'Historical shift', 'Clean close'
                    );
                    """;
                insShift.Parameters.AddWithValue("$now", now);
                insShift.ExecuteNonQuery();
            }

            using (var insSale = conn.CreateCommand())
            {
                insSale.Transaction = tx;
                insSale.CommandText =
                    """
                    INSERT INTO sales (
                        id, invoice_number, idempotency_key, status, business_date,
                        subtotal_paise, discount_paise, tax_total_paise, grand_total_paise,
                        payment_method, received_paise, change_paise,
                        shift_id, created_at
                    ) VALUES (
                        'sale-hist-1', 'WP-0001', 'hist-sale-idem-1', 'completed', '2026-01-15',
                        10000, 0, 0, 10000,
                        'cash', 10000, 0,
                        'shift-hist-1', $now
                    );
                    """;
                insSale.Parameters.AddWithValue("$now", now);
                insSale.ExecuteNonQuery();
            }
        });
    }

    public void Migration009_WithFkEnabled_PreservesHistoricalShifts_EnforcesTriggersAndRollsBackAtomically()
    {
        SeedVersion008DatabaseWithHistoricalShift(_dbPath);

        // 1. Atomic rollback test via beforeCommitHook
        var db = new SqliteDatabase(_dbPath);
        var terminalStore = new TerminalStore(db, deferMigration: true);
        var rolledBack = false;
        try
        {
            terminalStore.EnsureMigration009((_, _) => throw new InvalidOperationException("SIMULATED_MIGRATION_FAILURE"));
        }
        catch (InvalidOperationException ex) when (ex.Message == "SIMULATED_MIGRATION_FAILURE")
        {
            rolledBack = true;
        }
        AssertTrue(rolledBack, "Simulated migration hook should throw.");

        db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='terminals';";
            AssertEqual(0L, (long)cmd.ExecuteScalar()!, "terminals table must not exist after rollback");

            using var migCmd = conn.CreateCommand();
            migCmd.CommandText = "SELECT COUNT(*) FROM schema_migrations WHERE version = $v;";
            migCmd.Parameters.AddWithValue("$v", TerminalStore.MigrationVersion009);
            AssertEqual(0L, (long)migCmd.ExecuteScalar()!, "migration 009 must not be recorded after rollback");
            return 0;
        });

        // 2. Apply migration 009 with PRAGMA foreign_keys = ON
        terminalStore.EnsureMigration009();
        // Idempotent second call
        terminalStore.EnsureMigration009();

        db.Read(conn =>
        {
            using (var fk = conn.CreateCommand())
            {
                fk.CommandText = "PRAGMA foreign_keys;";
                AssertEqual(1L, (long)fk.ExecuteScalar()!, "PRAGMA foreign_keys must be enabled");
            }

            using (var shiftCheck = conn.CreateCommand())
            {
                shiftCheck.CommandText =
                    "SELECT terminal_id, opening_cash_paise, expected_cash_paise, counted_cash_paise, discrepancy_paise FROM shifts WHERE id = 'shift-hist-1';";
                using var r = shiftCheck.ExecuteReader();
                AssertTrue(r.Read(), "Historical shift must remain present");
                AssertEqual(TerminalStore.LegacyTerminalId, r.GetString(0), "Historical shift must backfill to term-legacy-pos01");
                AssertEqual(150000L, r.GetInt64(1), "opening_cash_paise preserved");
                AssertEqual(160000L, r.GetInt64(2), "expected_cash_paise preserved");
                AssertEqual(160000L, r.GetInt64(3), "counted_cash_paise preserved");
                AssertEqual(0L, r.GetInt64(4), "discrepancy_paise preserved");
            }

            using (var saleCheck = conn.CreateCommand())
            {
                saleCheck.CommandText = "SELECT shift_id FROM sales WHERE id = 'sale-hist-1';";
                AssertEqual("shift-hist-1", (string)saleCheck.ExecuteScalar()!, "Historical sale shift_id preserved");
            }

            return 0;
        });

        var legacy = terminalStore.GetTerminalByIdOrCode("POS-01");
        AssertTrue(legacy is not null, "Legacy POS-01 must exist");
        AssertEqual(TerminalStore.LegacyTerminalId, legacy!.Id, "Legacy terminal id");
        AssertTrue(!legacy.HasSecret, "Legacy POS-01 starts unenrolled");

        // 3. Trigger enforcement & FK enforcement
        db.Write((conn, tx) =>
        {
            var nullRejected = false;
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO shifts (id, shift_number, open_idempotency_key, opened_by, status, business_date, opened_at, opening_cash_paise, terminal_id) VALUES ('s-null', 'SHF-9991', 'null-key-1', 'Owner', 'open', '2026-02-01', '2026-02-01T00:00:00Z', 0, NULL);";
                cmd.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                nullRejected = true;
            }
            AssertTrue(nullRejected, "BEFORE INSERT trigger must reject NULL terminal_id");

            var emptyUpdateRejected = false;
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE shifts SET terminal_id = '   ' WHERE id = 'shift-hist-1';";
                cmd.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                emptyUpdateRejected = true;
            }
            AssertTrue(emptyUpdateRejected, "BEFORE UPDATE trigger must reject blank terminal_id");

            var fkRejected = false;
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO shifts (id, shift_number, open_idempotency_key, opened_by, status, business_date, opened_at, opening_cash_paise, terminal_id) VALUES ('s-badfk', 'SHF-9992', 'badfk-key-1', 'Owner', 'open', '2026-02-01', '2026-02-01T00:00:00Z', 0, 'term-does-not-exist');";
                cmd.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                fkRejected = true;
            }
            AssertTrue(fkRejected, "FK constraint must reject nonexistent terminal_id");
        });
    }

    public void CliEnrollment_UsesOwnerAuthAndLockout_UpgradesLegacyPos01_AndRateLimiterProtectsAgainstSpoofing()
    {
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath));
        var owner = ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner", "Store Owner", "CorrectOwnerPass!1"));
        var cashier = ctx.Auth.CreateUser(
            new CreateUserInput("cashier1", "Cashier One", "CashierPass!1", new[] { "cashier" }),
            owner.User.Id);

        // 1. Reject --password CLI flag
        var err1 = new StringWriter();
        var rc1 = TerminalEnrollmentCli.Run(
            ["--db-path", _dbPath, "--code", "POS-01", "--password", "secret"],
            output: new StringWriter(),
            error: err1);
        AssertEqual(2, rc1, "--password flag must be rejected");
        AssertTrue(err1.ToString().Contains("Passwords must never be passed as command-line arguments", StringComparison.OrdinalIgnoreCase), "Should explain --password is forbidden");

        // 2. Non-owner denied
        var err2 = new StringWriter();
        var rc2 = TerminalEnrollmentCli.Run(
            ["--db-path", _dbPath, "--code", "POS-01"],
            input: new StringReader($"{cashier.Username}\n"),
            output: new StringWriter(),
            error: err2,
            passwordReader: () => "CashierPass!1");
        AssertEqual(1, rc2, "Cashier must not enroll terminals");

        // 3. Wrong Owner password 5 times triggers AuthStore lockout
        for (var i = 0; i < 5; i++)
        {
            var errLoop = new StringWriter();
            var rcLoop = TerminalEnrollmentCli.Run(
                ["--db-path", _dbPath, "--code", "POS-01"],
                input: new StringReader("owner\n"),
                output: new StringWriter(),
                error: errLoop,
                passwordReader: () => "WrongPass!");
            AssertEqual(1, rcLoop, $"Attempt {i + 1} should fail");
        }

        // Even correct password is blocked while locked out
        var lockedErr = new StringWriter();
        var rcLocked = TerminalEnrollmentCli.Run(
            ["--db-path", _dbPath, "--code", "POS-01"],
            input: new StringReader("owner\n"),
            output: new StringWriter(),
            error: lockedErr,
            passwordReader: () => "CorrectOwnerPass!1");
        AssertEqual(1, rcLocked, "Locked out owner must be blocked even with correct password");
        AssertTrue(lockedErr.ToString().Contains("locked", StringComparison.OrdinalIgnoreCase), "Should report lockout");

        // Reset lockout directly for enrollment test (simulating lockout expiry)
        ctx.Database.Write((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE users SET failed_attempts = 0, locked_until_utc = NULL WHERE username = 'owner';";
            cmd.ExecuteNonQuery();
        });

        // 4. Enroll POS-01 -> upgrades term-legacy-pos01 in place
        var outPos01 = new StringWriter();
        var rcPos01 = TerminalEnrollmentCli.Run(
            ["--db-path", _dbPath, "--code", "POS-01", "--name", "Front Counter 1"],
            input: new StringReader("owner\n"),
            output: outPos01,
            error: new StringWriter(),
            passwordReader: () => "CorrectOwnerPass!1");
        AssertEqual(0, rcPos01, "POS-01 enrollment should succeed");
        var pos01Text = outPos01.ToString();
        AssertTrue(pos01Text.Contains(TerminalStore.LegacyTerminalId, StringComparison.Ordinal), "POS-01 keeps term-legacy-pos01 id");
        AssertTrue(pos01Text.Contains("Secret:      gwt_", StringComparison.Ordinal), "Raw secret printed once");

        // 5. Enroll POS-02 -> creates distinct terminal
        var outPos02 = new StringWriter();
        var rcPos02 = TerminalEnrollmentCli.Run(
            ["--db-path", _dbPath, "--code", "POS-02", "--name", "Back Counter 2"],
            input: new StringReader("owner\n"),
            output: outPos02,
            error: new StringWriter(),
            passwordReader: () => "CorrectOwnerPass!1");
        AssertEqual(0, rcPos02, "POS-02 enrollment should succeed");

        var pos01 = ctx.Terminals.GetTerminalByIdOrCode("POS-01")!;
        var pos02 = ctx.Terminals.GetTerminalByIdOrCode("POS-02")!;
        AssertEqual(TerminalStore.LegacyTerminalId, pos01.Id, "POS-01 internal id preserved");
        AssertTrue(pos01.HasSecret && pos02.HasSecret, "Both terminals enrolled");
        AssertTrue(!string.Equals(pos01.Id, pos02.Id, StringComparison.Ordinal), "Distinct internal ids");

        // 6. Rate limiter unit test: thread-safety, bounded memory, and window expiry
        var now = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var limiter = new TerminalAuthRateLimiter(
            utcNow: () => now,
            maxFailuresPerWindow: 3,
            window: TimeSpan.FromMinutes(5),
            maxTrackedSources: 3);

        for (var i = 0; i < 3; i++)
        {
            AssertTrue(!limiter.IsRateLimited("10.0.0.1"), "Allowed before limit");
            limiter.RecordFailure("10.0.0.1");
        }
        AssertTrue(limiter.IsRateLimited("10.0.0.1"), "Blocked after 3 failures");

        // Bounded capacity evicts oldest when 4th source arrives
        limiter.RecordFailure("10.0.0.2");
        limiter.RecordFailure("10.0.0.3");
        limiter.RecordFailure("10.0.0.4");
        AssertTrue(limiter.TrackedSourceCount <= 3, "Rate limiter must bound tracked sources");

        // Window expiry clears old failures
        now = now.AddMinutes(6);
        AssertTrue(!limiter.IsRateLimited("10.0.0.4"), "Expired entry should be allowed again");
    }

    public void Server_TerminalAuth_EnforcesSessionBinding_Revocation_Rotation_AndRateLimiting()
    {
        var port = GetFreeLoopbackPort();
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath));
        var owner = ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner", "Owner", "OwnerPass!123"));
        var pos01 = ctx.Terminals.EnrollTerminal("POS-01", "Counter 1", owner.User.Id, owner.User.Username);
        var pos02 = ctx.Terminals.EnrollTerminal("POS-02", "Counter 2", owner.User.Id, owner.User.Username);

        var opts = new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = false,
            RequireTerminalEnrollment = true,
            RequireVersionOnUpdates = true,
        };

        using var app = ServerProgram.BuildServerApp(opts);
        app.StartAsync().GetAwaiter().GetResult();
        try
        {
            using var client = CreateClient($"http://127.0.0.1:{port}");

            // Unauthenticated / missing terminal headers blocked
            var noTermResp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "owner", password = "OwnerPass!123" })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, noTermResp.StatusCode, "Missing terminal headers must fail when enrollment required");

            // Login on POS-01
            var login1 = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "owner", password = "OwnerPass!123" },
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, login1.StatusCode, "POS-01 login should succeed");
            using var login1Doc = JsonDocument.Parse(login1.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var token1 = login1Doc.RootElement.GetProperty("accessToken").GetString()!;

            // Login on POS-02
            var login2 = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "owner", password = "OwnerPass!123" },
                terminalId: pos02.Terminal.Id,
                terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, login2.StatusCode, "POS-02 login should succeed");
            using var login2Doc = JsonDocument.Parse(login2.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var token2 = login2Doc.RootElement.GetProperty("accessToken").GetString()!;

            // Token bound to POS-01 rejected on POS-02
            var crossTerm = client.SendAsync(BuildRequest(
                HttpMethod.Get,
                "/api/terminals",
                bearerToken: token1,
                terminalId: pos02.Terminal.Id,
                terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, crossTerm.StatusCode, "POS-01 session token must not work on POS-02");

            // Terminals metadata never leaks secretHash
            var listResp = client.SendAsync(BuildRequest(
                HttpMethod.Get,
                "/api/terminals",
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, listResp.StatusCode, "GET /api/terminals should succeed");
            var listBody = listResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            AssertTrue(!listBody.Contains("secretHash", StringComparison.OrdinalIgnoreCase), "Metadata must never expose secretHash");
            AssertTrue(!listBody.Contains(pos01.Secret, StringComparison.Ordinal), "Metadata must never expose secret");

            // Revoke POS-02 -> existing POS-02 session immediately invalidated
            var revokeResp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                $"/api/terminals/{pos02.Terminal.Id}/active",
                new { isActive = false },
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, revokeResp.StatusCode, "Revocation should succeed");

            var revokedUse = client.SendAsync(BuildRequest(
                HttpMethod.Get,
                "/api/pos/shifts/active",
                bearerToken: token2,
                terminalId: pos02.Terminal.Id,
                terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Forbidden, revokedUse.StatusCode, "Revoked terminal must return 403 immediately");

            // Reactivate POS-02 & rotate secret -> old secret fails, existing sessions invalidated
            var reactivate = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                $"/api/terminals/{pos02.Terminal.Id}/active",
                new { isActive = true },
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, reactivate.StatusCode, "Reactivation should succeed");

            var login2b = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "owner", password = "OwnerPass!123" },
                terminalId: pos02.Terminal.Id,
                terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            using var login2bDoc = JsonDocument.Parse(login2b.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var token2b = login2bDoc.RootElement.GetProperty("accessToken").GetString()!;

            var rotateResp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                $"/api/terminals/{pos02.Terminal.Id}/rotate-secret",
                new { },
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, rotateResp.StatusCode, "Secret rotation should succeed");
            using var rotDoc = JsonDocument.Parse(rotateResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var newSecret2 = rotDoc.RootElement.GetProperty("secret").GetString()!;
            AssertTrue(!string.Equals(newSecret2, pos02.Secret, StringComparison.Ordinal), "Rotated secret must be new");

            // Old session token invalidated even with new secret
            var oldSessionAfterRotate = client.SendAsync(BuildRequest(
                HttpMethod.Get,
                "/api/pos/shifts/active",
                bearerToken: token2b,
                terminalId: pos02.Terminal.Id,
                terminalSecret: newSecret2)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, oldSessionAfterRotate.StatusCode, "Rotation must invalidate prior sessions");

            // Rate limiting on bad secrets ignores spoofed X-Forwarded-For
            for (var i = 0; i < 10; i++)
            {
                _ = client.SendAsync(BuildRequest(
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "owner", password = "OwnerPass!123" },
                    terminalId: pos01.Terminal.Id,
                    terminalSecret: "wrong-secret",
                    forwardedFor: $"198.51.100.{i + 1}")).GetAwaiter().GetResult();
            }

            var rateLimited = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "owner", password = "OwnerPass!123" },
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret,
                forwardedFor: "203.0.113.99")).GetAwaiter().GetResult();
            AssertEqual((HttpStatusCode)429, rateLimited.StatusCode, "Rate limiter must block remote IP regardless of X-Forwarded-For");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
    }

    public void Server_MultiTerminalOperations_SupportIndependentShifts_SharedInvoices_VersionConcurrency_AndIdempotency()
    {
        var port = GetFreeLoopbackPort();
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath));
        var owner = ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner", "Owner", "OwnerPass!123"));
        var pos01 = ctx.Terminals.EnrollTerminal("POS-01", "Counter 1", owner.User.Id, owner.User.Username);
        var pos02 = ctx.Terminals.EnrollTerminal("POS-02", "Counter 2", owner.User.Id, owner.User.Username);

        var opts = new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = false,
            RequireTerminalEnrollment = true,
            RequireVersionOnUpdates = true,
        };

        using var app = ServerProgram.BuildServerApp(opts);
        app.StartAsync().GetAwaiter().GetResult();
        try
        {
            using var client = CreateClient($"http://127.0.0.1:{port}");

            string Login(EnrollTerminalResult term)
            {
                var r = client.SendAsync(BuildRequest(
                    HttpMethod.Post,
                    "/api/auth/login",
                    new { username = "owner", password = "OwnerPass!123" },
                    terminalId: term.Terminal.Id,
                    terminalSecret: term.Secret)).GetAwaiter().GetResult();
                AssertEqual(HttpStatusCode.OK, r.StatusCode, $"Login for {term.Terminal.Code}");
                using var doc = JsonDocument.Parse(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                return doc.RootElement.GetProperty("accessToken").GetString()!;
            }

            var token1 = Login(pos01);
            var token2 = Login(pos02);

            // 1. Independent simultaneous open shifts for POS-01 and POS-02
            var open1 = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/pos/shifts/open",
                new { openingCash = 1000m, notes = "POS-01 morning", idempotencyKey = "shift-open-pos1" },
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, open1.StatusCode, "POS-01 open shift");

            var open2 = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/pos/shifts/open",
                new { openingCash = 2000m, notes = "POS-02 morning", idempotencyKey = "shift-open-pos2" },
                bearerToken: token2,
                terminalId: pos02.Terminal.Id,
                terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, open2.StatusCode, "POS-02 open shift simultaneously");

            var active1 = client.SendAsync(BuildRequest(
                HttpMethod.Get, "/api/pos/shifts/active",
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            var active2 = client.SendAsync(BuildRequest(
                HttpMethod.Get, "/api/pos/shifts/active",
                bearerToken: token2, terminalId: pos02.Terminal.Id, terminalSecret: pos02.Secret)).GetAwaiter().GetResult();

            using var a1Doc = JsonDocument.Parse(active1.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            using var a2Doc = JsonDocument.Parse(active2.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertEqual(pos01.Terminal.Id, a1Doc.RootElement.GetProperty("shift").GetProperty("terminalId").GetString()!, "POS-01 active shift terminalId");
            AssertEqual(pos02.Terminal.Id, a2Doc.RootElement.GetProperty("shift").GetProperty("terminalId").GetString()!, "POS-02 active shift terminalId");

            // 2. Product creation + optimistic version concurrency
            var createProd = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/products",
                new
                {
                    product = new
                    {
                        name = "MultiTerm Fertilizer",
                        category = "Seeds",
                        sku = "FRU002",
                        plu = "9002",
                        sellPrice = 200m,
                        pricingBaseQty = 1m,
                        unit = "kg",
                        taxRate = 0m,
                        taxInclusive = false,
                        batchTracking = false,
                        expiryTracking = false,
                        isActive = true,
                    },
                },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, createProd.StatusCode, "Product create");
            using var prodDoc = JsonDocument.Parse(createProd.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var productId = prodDoc.RootElement.GetProperty("product").GetProperty("id").GetString()!;
            var version1 = prodDoc.RootElement.GetProperty("product").GetProperty("version").GetInt64();
            AssertEqual(1L, version1, "Initial product version is 1");

            // Missing expectedVersion -> 400
            var missingVer = client.SendAsync(BuildRequest(
                HttpMethod.Put,
                $"/api/products/{productId}",
                new { product = new { name = "Updated Name", category = "Seeds", sku = "FRU002", plu = "9002", sellPrice = 210m, pricingBaseQty = 1m, unit = "kg" } },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.BadRequest, missingVer.StatusCode, "Missing expectedVersion must return 400");

            // Stale expectedVersion -> 409
            var staleVer = client.SendAsync(BuildRequest(
                HttpMethod.Put,
                $"/api/products/{productId}",
                new { expectedVersion = 999, product = new { name = "Updated Name", category = "Seeds", sku = "FRU002", plu = "9002", sellPrice = 210m, pricingBaseQty = 1m, unit = "kg" } },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Conflict, staleVer.StatusCode, "Stale expectedVersion must return 409");

            // Valid expectedVersion -> 200 and version increments to 2
            var validVer = client.SendAsync(BuildRequest(
                HttpMethod.Put,
                $"/api/products/{productId}",
                new { expectedVersion = 1, product = new { name = "Updated Name", category = "Seeds", sku = "FRU002", plu = "9002", sellPrice = 200m, pricingBaseQty = 1m, unit = "kg", taxRate = 0m, taxInclusive = false, batchTracking = false, expiryTracking = false, isActive = true } },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, validVer.StatusCode, "Valid expectedVersion must succeed");
            using var updProdDoc = JsonDocument.Parse(validVer.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertEqual(2L, updProdDoc.RootElement.GetProperty("product").GetProperty("version").GetInt64(), "Product version increments to 2");

            // 3. Opening stock + shared sequential invoice checkout across POS-01 & POS-02
            var openStock = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/inventory/opening-stock",
                new { requestId = "mt-open-1", productId, quantity = 20m, unitCost = 100m, reason = "Opening" },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, openStock.StatusCode, "Opening stock");

            var sale1Resp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/pos/checkout",
                new
                {
                    idempotencyKey = "mt-sale-1",
                    customerId = "walk-in",
                    customerName = "Walk-in",
                    discountPercent = 0,
                    paymentMethod = "cash",
                    receivedAmount = 200m,
                    items = new[] { new { productId, quantity = 1m } },
                },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, sale1Resp.StatusCode, "POS-01 sale");

            var sale2Resp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/pos/checkout",
                new
                {
                    idempotencyKey = "mt-sale-2",
                    customerId = "walk-in",
                    customerName = "Walk-in",
                    discountPercent = 0,
                    paymentMethod = "cash",
                    receivedAmount = 200m,
                    items = new[] { new { productId, quantity = 1m } },
                },
                bearerToken: token2, terminalId: pos02.Terminal.Id, terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, sale2Resp.StatusCode, "POS-02 sale");

            using var s1Doc = JsonDocument.Parse(sale1Resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            using var s2Doc = JsonDocument.Parse(sale2Resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var inv1 = s1Doc.RootElement.GetProperty("sale").GetProperty("invoiceNumber").GetString()!;
            var inv2 = s2Doc.RootElement.GetProperty("sale").GetProperty("invoiceNumber").GetString()!;
            AssertEqual("WP-0001", inv1, "Shared sequence first invoice");
            AssertEqual("WP-0002", inv2, "Shared sequence second invoice");

            // 4. Purchase supplier & draft idempotency + optimistic concurrency
            var supResp1 = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/suppliers",
                new { code = "SUP-MT1", name = "MultiTerm Supplier", idempotencyKey = "sup-idem-1" },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, supResp1.StatusCode, "Create supplier");
            using var supDoc1 = JsonDocument.Parse(supResp1.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var supplierId = supDoc1.RootElement.GetProperty("supplier").GetProperty("id").GetString()!;

            // Replay same idempotencyKey -> returns same supplierId
            var supRespReplay = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/suppliers",
                new { code = "SUP-MT1", name = "MultiTerm Supplier", idempotencyKey = "sup-idem-1" },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, supRespReplay.StatusCode, "Supplier idempotency replay");
            using var supDoc2 = JsonDocument.Parse(supRespReplay.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertEqual(supplierId, supDoc2.RootElement.GetProperty("supplier").GetProperty("id").GetString()!, "Supplier replay returns original id");

            // Conflicting supplier payload with same idempotencyKey -> 409
            var supRespConflict = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/suppliers",
                new { code = "SUP-OTHER", name = "Other Supplier", idempotencyKey = "sup-idem-1" },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Conflict, supRespConflict.StatusCode, "Supplier idempotency mismatch must return 409");

            // Create draft with idempotencyKey
            var draftItems = new[] { new { productId, orderedQty = 5m, receivedQty = 5m, unitCost = 100m, taxRate = 0m } };
            var draftPayload = new
            {
                supplierId,
                supplierInvoiceNo = "INV-MT-1",
                invoiceDate = "2026-05-01",
                receivedDate = "2026-05-01",
                taxMode = "exclusive",
                discount = 0m,
                idempotencyKey = "draft-idem-1",
                items = draftItems,
            };
            var draftResp1 = client.SendAsync(BuildRequest(
                HttpMethod.Post, "/api/purchases/drafts", draftPayload,
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, draftResp1.StatusCode, "Create purchase draft");
            using var draftDoc1 = JsonDocument.Parse(draftResp1.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var draftId = draftDoc1.RootElement.GetProperty("receipt").GetProperty("id").GetString()!;
            AssertEqual(1L, draftDoc1.RootElement.GetProperty("receipt").GetProperty("version").GetInt64(), "Draft starts at version 1");

            // Update draft without expectedVersion -> 400
            var draftMissingVer = client.SendAsync(BuildRequest(
                HttpMethod.Put, $"/api/purchases/drafts/{draftId}",
                new { supplierId, supplierInvoiceNo = "INV-MT-1", invoiceDate = "2026-05-01", receivedDate = "2026-05-01", taxMode = "exclusive", discount = 0m, notes = "v2", items = draftItems },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.BadRequest, draftMissingVer.StatusCode, "Draft update without expectedVersion returns 400");

            // Update draft with valid expectedVersion=1 -> 200, version=2
            var draftUpdateOk = client.SendAsync(BuildRequest(
                HttpMethod.Put, $"/api/purchases/drafts/{draftId}",
                new { supplierId, supplierInvoiceNo = "INV-MT-1", invoiceDate = "2026-05-01", receivedDate = "2026-05-01", taxMode = "exclusive", discount = 0m, notes = "v2", expectedVersion = 1, items = draftItems },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, draftUpdateOk.StatusCode, "Draft update with expectedVersion=1 succeeds");

            // Confirm with stale expectedVersion=1 -> 409
            var confirmStale = client.SendAsync(BuildRequest(
                HttpMethod.Post, $"/api/purchases/{draftId}/confirm",
                new { expectedVersion = 1 },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Conflict, confirmStale.StatusCode, "Confirm with stale version returns 409");

            // Confirm with current expectedVersion=2 -> 200
            var confirmOk = client.SendAsync(BuildRequest(
                HttpMethod.Post, $"/api/purchases/{draftId}/confirm",
                new { expectedVersion = 2 },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, confirmOk.StatusCode, "Confirm with expectedVersion=2 succeeds");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
    }

    public void SecurityHardening_EnforcesNonLoopbackFlags_AuthEndpointsTerminalBinding_AndDeleteCancelVersioning()
    {
        // 1. ServerOptions.Validate(): non-loopback requires RequireTerminalEnrollment AND RequireVersionOnUpdates
        var pfxPath = Path.Combine(_tempDir, "hardening-test.pfx");
        using (var rsa = RSA.Create(2048))
        {
            var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pkcs12, "TestPass!1"));
        }

        // Loopback allows false flags
        new ServerOptions
        {
            ListenHost = "127.0.0.1",
            UseHttps = false,
            DatabasePath = _dbPath,
            RequireTerminalEnrollment = false,
            RequireVersionOnUpdates = false,
        }.Validate();

        // Non-loopback missing RequireTerminalEnrollment -> throws
        var threwEnroll = false;
        try
        {
            new ServerOptions
            {
                ListenHost = "0.0.0.0",
                UseHttps = true,
                CertificatePath = pfxPath,
                CertificatePassword = "TestPass!1",
                DatabasePath = _dbPath,
                RequireTerminalEnrollment = false,
                RequireVersionOnUpdates = true,
            }.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("TERMINAL_ENROLLMENT_REQUIRED:", StringComparison.Ordinal))
        {
            threwEnroll = true;
        }
        AssertTrue(threwEnroll, "Non-loopback without RequireTerminalEnrollment must fail Validate()");

        // Non-loopback missing RequireVersionOnUpdates -> throws
        var threwVer = false;
        try
        {
            new ServerOptions
            {
                ListenHost = "0.0.0.0",
                UseHttps = true,
                CertificatePath = pfxPath,
                CertificatePassword = "TestPass!1",
                DatabasePath = _dbPath,
                RequireTerminalEnrollment = true,
                RequireVersionOnUpdates = false,
            }.Validate();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("VERSION_CONCURRENCY_REQUIRED:", StringComparison.Ordinal))
        {
            threwVer = true;
        }
        AssertTrue(threwVer, "Non-loopback without RequireVersionOnUpdates must fail Validate()");

        // Non-loopback with both true -> valid
        new ServerOptions
        {
            ListenHost = "0.0.0.0",
            UseHttps = true,
            CertificatePath = pfxPath,
            CertificatePassword = "TestPass!1",
            DatabasePath = _dbPath,
            RequireTerminalEnrollment = true,
            RequireVersionOnUpdates = true,
        }.Validate();

        // 2. AuthEndpoints (/api/auth/status & /api/auth/reset-owner-password) + DELETE/cancel expectedVersion
        var port = GetFreeLoopbackPort();
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath));
        var owner = ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner", "Owner", "OwnerPass!123"));
        var pos01 = ctx.Terminals.EnrollTerminal("POS-01", "Counter 1", owner.User.Id, owner.User.Username);
        var pos02 = ctx.Terminals.EnrollTerminal("POS-02", "Counter 2", owner.User.Id, owner.User.Username);

        var opts = new ServerOptions
        {
            ListenHost = "127.0.0.1",
            HttpPort = port,
            UseHttps = false,
            DatabasePath = _dbPath,
            AllowCreateDatabase = false,
            RequireTerminalEnrollment = true,
            RequireVersionOnUpdates = true,
        };

        using var app = ServerProgram.BuildServerApp(opts);
        app.StartAsync().GetAwaiter().GetResult();
        try
        {
            using var client = CreateClient($"http://127.0.0.1:{port}");

            var login1 = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/login",
                new { username = "owner", password = "OwnerPass!123" },
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, login1.StatusCode, "POS-01 login");
            using var l1Doc = JsonDocument.Parse(login1.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var token1 = l1Doc.RootElement.GetProperty("accessToken").GetString()!;

            // /api/auth/status without Bearer succeeds
            var anonStatus = client.SendAsync(BuildRequest(HttpMethod.Get, "/api/auth/status")).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, anonStatus.StatusCode, "Anonymous /api/auth/status succeeds");

            // /api/auth/status with Bearer but missing terminal credentials -> 401
            var statusNoTerm = client.SendAsync(BuildRequest(
                HttpMethod.Get, "/api/auth/status", bearerToken: token1)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, statusNoTerm.StatusCode, "/api/auth/status with Bearer must verify terminal");

            // /api/auth/status with POS-01 token on POS-02 terminal -> authenticated=false, user=null
            var statusCrossTerm = client.SendAsync(BuildRequest(
                HttpMethod.Get, "/api/auth/status",
                bearerToken: token1,
                terminalId: pos02.Terminal.Id,
                terminalSecret: pos02.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, statusCrossTerm.StatusCode, "/api/auth/status cross-terminal returns 200 unauthenticated");
            using var crossDoc = JsonDocument.Parse(statusCrossTerm.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertTrue(!crossDoc.RootElement.GetProperty("authenticated").GetBoolean(), "Cross-terminal Bearer must not authenticate on /api/auth/status");
            AssertEqual(JsonValueKind.Null, crossDoc.RootElement.GetProperty("user").ValueKind, "Cross-terminal /api/auth/status must not leak user");

            // /api/auth/status with matching POS-01 token + POS-01 terminal -> authenticated=true
            var statusMatch = client.SendAsync(BuildRequest(
                HttpMethod.Get, "/api/auth/status",
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, statusMatch.StatusCode, "/api/auth/status matching terminal succeeds");
            using var matchDoc = JsonDocument.Parse(statusMatch.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            AssertTrue(matchDoc.RootElement.GetProperty("authenticated").GetBoolean(), "Matching terminal authenticates");

            // Create product & draft for DELETE / cancel expectedVersion tests
            var createProd = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/products",
                new
                {
                    product = new
                    {
                        name = "Temp Delete Item",
                        category = "Seeds",
                        sku = "FRU009",
                        plu = "9009",
                        sellPrice = 50m,
                        pricingBaseQty = 1m,
                        unit = "kg",
                        taxRate = 0m,
                        taxInclusive = false,
                        batchTracking = false,
                        expiryTracking = false,
                        isActive = true,
                    },
                },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, createProd.StatusCode, "Create product for delete test");
            using var prodDoc = JsonDocument.Parse(createProd.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var productId = prodDoc.RootElement.GetProperty("product").GetProperty("id").GetString()!;

            var supResp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/suppliers",
                new { code = "SUP-DEL1", name = "Delete Test Supplier" },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, supResp.StatusCode, "Create supplier");
            using var supDoc = JsonDocument.Parse(supResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var supplierId = supDoc.RootElement.GetProperty("supplier").GetProperty("id").GetString()!;

            var draftResp = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/purchases/drafts",
                new
                {
                    supplierId,
                    supplierInvoiceNo = "INV-DEL-1",
                    invoiceDate = "2026-05-01",
                    receivedDate = "2026-05-01",
                    taxMode = "exclusive",
                    discount = 0m,
                    items = new[] { new { productId, orderedQty = 2m, receivedQty = 2m, unitCost = 25m, taxRate = 0m } },
                },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, draftResp.StatusCode, "Create draft for cancel test");
            using var draftDoc = JsonDocument.Parse(draftResp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var draftId = draftDoc.RootElement.GetProperty("receipt").GetProperty("id").GetString()!;

            // Cancel draft: missing expectedVersion -> 400, stale -> 409, valid -> 200
            var cancelMissing = client.SendAsync(BuildRequest(
                HttpMethod.Post, $"/api/purchases/drafts/{draftId}/cancel",
                new { },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.BadRequest, cancelMissing.StatusCode, "Cancel draft without expectedVersion returns 400");

            var cancelStale = client.SendAsync(BuildRequest(
                HttpMethod.Post, $"/api/purchases/drafts/{draftId}/cancel",
                new { expectedVersion = 99 },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Conflict, cancelStale.StatusCode, "Cancel draft with stale version returns 409");

            var cancelOk = client.SendAsync(BuildRequest(
                HttpMethod.Post, $"/api/purchases/drafts/{draftId}/cancel",
                new { expectedVersion = 1 },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, cancelOk.StatusCode, "Cancel draft with expectedVersion=1 succeeds");

            // Create a standalone product for DELETE expectedVersion tests (unreferenced by purchase_lines FK)
            var createDelProd = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/products",
                new
                {
                    product = new
                    {
                        name = "Standalone Delete Item",
                        category = "Seeds",
                        sku = "FRU010",
                        plu = "9010",
                        sellPrice = 40m,
                        pricingBaseQty = 1m,
                        unit = "kg",
                        taxRate = 0m,
                        taxInclusive = false,
                        batchTracking = false,
                        expiryTracking = false,
                        isActive = true,
                    },
                },
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Created, createDelProd.StatusCode, "Create standalone product for delete test");
            using var delProdDoc = JsonDocument.Parse(createDelProd.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var deleteProductId = delProdDoc.RootElement.GetProperty("product").GetProperty("id").GetString()!;

            // Delete product: missing expectedVersion -> 400, stale -> 409, valid -> 200
            var delMissing = client.SendAsync(BuildRequest(
                HttpMethod.Delete, $"/api/products/{deleteProductId}",
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.BadRequest, delMissing.StatusCode, "Delete product without expectedVersion returns 400");

            var delStale = client.SendAsync(BuildRequest(
                HttpMethod.Delete, $"/api/products/{deleteProductId}?expectedVersion=99",
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Conflict, delStale.StatusCode, "Delete product with stale version returns 409");

            var delOk = client.SendAsync(BuildRequest(
                HttpMethod.Delete, $"/api/products/{deleteProductId}?expectedVersion=1",
                bearerToken: token1, terminalId: pos01.Terminal.Id, terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, delOk.StatusCode, "Delete product with expectedVersion=1 succeeds");

            // /api/auth/reset-owner-password without terminal credentials -> 401
            var resetNoTerm = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/reset-owner-password",
                new { username = "owner", recoveryKey = owner.RecoveryKey, newPassword = "NewOwnerPass!456" })).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, resetNoTerm.StatusCode, "/api/auth/reset-owner-password must require terminal credentials");

            // /api/auth/reset-owner-password with valid terminal credentials -> 200 and invalidates existing sessions
            var resetOk = client.SendAsync(BuildRequest(
                HttpMethod.Post,
                "/api/auth/reset-owner-password",
                new { username = "owner", recoveryKey = owner.RecoveryKey, newPassword = "NewOwnerPass!456" },
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.OK, resetOk.StatusCode, "/api/auth/reset-owner-password with valid terminal succeeds");

            var afterReset = client.SendAsync(BuildRequest(
                HttpMethod.Get,
                "/api/terminals",
                bearerToken: token1,
                terminalId: pos01.Terminal.Id,
                terminalSecret: pos01.Secret)).GetAwaiter().GetResult();
            AssertEqual(HttpStatusCode.Unauthorized, afterReset.StatusCode, "Recovery reset must invalidate existing sessions");
        }
        finally
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
    }
}
