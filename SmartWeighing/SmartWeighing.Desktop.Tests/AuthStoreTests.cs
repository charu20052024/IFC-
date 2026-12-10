using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class AuthStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public AuthStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-auth-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-auth.db");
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

    public void EmptyDatabaseMigration_CreatesSchemaSeedsSixRolesAndRecordsMigration008()
    {
        using var db = new SqliteDatabase(_dbPath);
        var auth = new AuthStore(db);

        AssertTrue(auth.NeedsOwnerBootstrap(), "Fresh database should require owner bootstrap (no hardcoded users)");
        AssertEqual(0, auth.ListUsers().Count, "Fresh database must start with zero users");

        var roles = auth.ListRoles();
        AssertEqual(6, roles.Count, "Expected exactly 6 Blueprint system roles");

        var expectedRoles = new[]
        {
            "auditor",
            "cashier",
            "inventory_clerk",
            "manager",
            "owner",
            "weighing_operator",
        };
        AssertSequenceEqual(expectedRoles, roles.Select(r => r.Code).ToArray(), "Seeded role codes mismatch");

        db.Read(conn =>
        {
            foreach (var table in new[] { "users", "roles", "permissions", "role_permissions", "user_roles", "audit_events" })
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
                cmd.Parameters.AddWithValue("$name", table);
                AssertEqual(1L, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture), $"Missing table {table}");
            }

            using var migCmd = conn.CreateCommand();
            migCmd.CommandText = "SELECT COUNT(*) FROM schema_migrations WHERE version = $v";
            migCmd.Parameters.AddWithValue("$v", AuthStore.MigrationVersion008);
            AssertEqual(1L, Convert.ToInt64(migCmd.ExecuteScalar(), CultureInfo.InvariantCulture), "Migration 008 not recorded");
            return true;
        });
    }

    public void ExistingPopulatedDatabaseMigration_PreservesOperationalRecordsAndAddsNullableAttributionColumns()
    {
        // Populate an existing pre-008 database with products, purchases, shifts, held bills, sales, and returns.
        using (var db = new SqliteDatabase(_dbPath))
        {
            var products = new ProductStore(db);
            var purchases = new PurchaseStore(db);
            var sales = new SaleStore(db);

            var savedProduct = products.Save(new JsonObject
            {
                ["nameEn"] = "California Almonds",
                ["shortLabel"] = "ALMONDS",
                ["category"] = "Nuts",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["pricingBaseQty"] = 1.0,
                ["sellingPrice"] = 850.0,
                ["purchaseCost"] = 600.0,
                ["gstRate"] = 0.0,
                ["taxMode"] = "exclusive",
                ["isActive"] = true,
                ["batchTracking"] = false,
                ["expiryTracking"] = false,
                ["skuAuto"] = true,
                ["pluAuto"] = true,
            });
            var productId = savedProduct["id"]!.GetValue<string>();

            var supplier = purchases.SaveSupplier(new SupplierInput(null, "SUP-008", "NutriSource"));
            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null,
                supplier.Id,
                "INV-PRE-008",
                "2026-12-09",
                "2026-12-09",
                "PO-PRE-008",
                "",
                "exclusive",
                0,
                [new PurchaseLineInput(productId, 10_000_000, 10_000_000, 60_000, 0)]));
            purchases.Confirm(draft.Id);

            var shift = sales.OpenShift(new OpenShiftInput("open-shift-pre-008", 100_000, "Counter 01", "Morning float"));
            sales.RecordCashMovement(new CashMovementInput("cm-pre-008", shift.Shift.Id, "cash_in", 25_000, "Petty change"));

            sales.HoldBill(new HoldBillInput(
                "hold-pre-008",
                "",
                "Walk-in",
                0,
                "Cash",
                "Pre-migration held cart",
                [new HeldBillLineInput(productId, 1_000_000)]));

            var saleResult = sales.FinalizeSale(new FinalizeSaleInput(
                "sale-pre-008",
                "",
                "Walk-in Customer",
                0,
                "Cash",
                100_000,
                [new PosCheckoutLineInput(productId, 1_000_000)]));

            sales.PostReturn(new PostSaleReturnInput(
                "ret-pre-008",
                saleResult.Sale.Id,
                "Cash",
                [new SaleReturnLineInput(saleResult.Sale.Lines[0].Id, 200_000, "damaged", "Torn pack")]));
        }

        // Reopen database and run 008 migration.
        using (var db = new SqliteDatabase(_dbPath))
        {
            _ = new AuthStore(db);

            db.Read(conn =>
            {
                AssertEqual(1L, CountRows(conn, "products"), "Existing products must be preserved");
                AssertEqual(1L, CountRows(conn, "purchases"), "Existing purchases must be preserved");
                AssertEqual(1L, CountRows(conn, "shifts"), "Existing shifts must be preserved");
                AssertEqual(1L, CountRows(conn, "cash_movements"), "Existing cash_movements must be preserved");
                AssertEqual(1L, CountRows(conn, "carts"), "Existing held carts must be preserved");
                AssertEqual(1L, CountRows(conn, "sales"), "Existing sales must be preserved");
                AssertEqual(1L, CountRows(conn, "returns"), "Existing returns must be preserved");
                AssertTrue(CountRows(conn, "stock_movements") >= 2L, "Existing stock_movements must be preserved");

                AssertHasColumn(conn, "sales", "actor_user_id");
                AssertHasColumn(conn, "sales", "actor_name");
                AssertHasColumn(conn, "sales", "approved_by_user_id");
                AssertHasColumn(conn, "sales", "terminal_id");
                AssertHasColumn(conn, "returns", "actor_user_id");
                AssertHasColumn(conn, "returns", "approved_by_user_id");
                AssertHasColumn(conn, "shifts", "opened_by_user_id");
                AssertHasColumn(conn, "shifts", "closed_by_user_id");
                AssertHasColumn(conn, "shifts", "variance_approved_by_user_id");
                AssertHasColumn(conn, "cash_movements", "actor_user_id");
                AssertHasColumn(conn, "carts", "actor_user_id");
                AssertHasColumn(conn, "purchases", "actor_user_id");
                AssertHasColumn(conn, "purchases", "approved_by_user_id");
                AssertHasColumn(conn, "stock_movements", "actor_user_id");
                AssertHasColumn(conn, "stock_movements", "approved_by_user_id");

                using var nullCheck = conn.CreateCommand();
                nullCheck.CommandText = "SELECT COUNT(*) FROM sales WHERE actor_user_id IS NOT NULL";
                AssertEqual(0L, Convert.ToInt64(nullCheck.ExecuteScalar(), CultureInfo.InvariantCulture), "Legacy sales attribution must start NULL");
                return true;
            });
        }
    }

    public void PasswordHashing_UsesPbkdf2Sha256WithMin310kIterationsRandomSaltAndConstantTimeVerify()
    {
        var hash1 = AuthStore.HashSecret("StrongOwnerPass!23");
        var hash2 = AuthStore.HashSecret("StrongOwnerPass!23");

        AssertTrue(hash1 != hash2, "Identical passwords must produce distinct salted hashes");
        AssertTrue(hash1.StartsWith("pbkdf2-sha256$310000$", StringComparison.Ordinal), "Unexpected PBKDF2 prefix or iteration count");
        AssertTrue(AuthStore.VerifySecret("StrongOwnerPass!23", hash1), "Valid password must verify");
        AssertTrue(!AuthStore.VerifySecret("WrongOwnerPass!23", hash1), "Wrong password must fail verification");
        AssertTrue(!AuthStore.VerifySecret("StrongOwnerPass!23", "pbkdf2-sha256$10000$AAAA$BBBB"), "Sub-310k iteration hashes must be rejected");

        AssertThrows<ArgumentOutOfRangeException>(
            () => AuthStore.HashSecret("StrongOwnerPass!23", 100_000),
            "Should reject PBKDF2 iterations below 310,000");
    }

    public void Lockout_PersistsFailedAttemptsAcrossDatabaseReopenAndUnlocksAfterDuration()
    {
        var clock = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

        using (var db = new SqliteDatabase(_dbPath))
        {
            var auth = new AuthStore(db, () => clock, maxFailedAttempts: 3, lockoutDuration: TimeSpan.FromMinutes(15));
            auth.BootstrapOwner(new BootstrapOwnerInput("owner1", "Store Owner", "CorrectPass#99"));

            var firstBad = auth.AuthenticateWithPassword("owner1", "WrongPass#1");
            AssertTrue(!firstBad.Succeeded, "Wrong password must fail");
            AssertEqual("INVALID_CREDENTIALS", firstBad.Code);
            AssertEqual(2, firstBad.RemainingAttemptsBeforeLockout);

            var secondBad = auth.AuthenticateWithPassword("owner1", "WrongPass#2");
            AssertTrue(!secondBad.Succeeded);
            AssertEqual("INVALID_CREDENTIALS", secondBad.Code);
            AssertEqual(1, secondBad.RemainingAttemptsBeforeLockout);

            var thirdBad = auth.AuthenticateWithPassword("owner1", "WrongPass#3");
            AssertTrue(!thirdBad.Succeeded);
            AssertEqual("ACCOUNT_LOCKED", thirdBad.Code);
            AssertTrue(!string.IsNullOrWhiteSpace(thirdBad.LockedUntilUtc), "Lockout timestamp must be persisted");
        }

        // Reopen DB (simulates full desktop restart 5 minutes later, still inside lockout window).
        clock = clock.AddMinutes(5);
        using (var reopenedDb = new SqliteDatabase(_dbPath))
        {
            var reopenedAuth = new AuthStore(reopenedDb, () => clock, maxFailedAttempts: 3, lockoutDuration: TimeSpan.FromMinutes(15));
            var blockedEvenWithRightPass = reopenedAuth.AuthenticateWithPassword("owner1", "CorrectPass#99");
            AssertTrue(!blockedEvenWithRightPass.Succeeded, "Lockout must persist across app/DB restart");
            AssertEqual("ACCOUNT_LOCKED", blockedEvenWithRightPass.Code);

            // Advance past lockout expiry (total 16 minutes elapsed).
            clock = clock.AddMinutes(11);
            var unlocked = reopenedAuth.AuthenticateWithPassword("owner1", "CorrectPass#99");
            AssertTrue(unlocked.Succeeded, "Account should authenticate after lockout expiry");
            AssertEqual("AUTHENTICATED", unlocked.Code);
            AssertEqual(0, unlocked.User!.FailedAttempts, "Successful login must clear failed attempt counter");
            AssertTrue(unlocked.User.LockedUntilUtc is null, "Successful login must clear lockout timestamp");
        }
    }

    public void OwnerBootstrapAndRecoveryKey_StoresOnlyHashedKeyVerifiesAndRotatesOnReset()
    {
        using var db = new SqliteDatabase(_dbPath);
        var auth = new AuthStore(db);

        var bootstrap = auth.BootstrapOwner(new BootstrapOwnerInput("chief_owner", "Priya Sharma", "InitialOwner!88"));
        AssertTrue(!auth.NeedsOwnerBootstrap(), "Bootstrap flag should clear once owner exists");
        AssertTrue(bootstrap.RecoveryKey.StartsWith("GWPOS-", StringComparison.Ordinal), "Recovery key format mismatch");
        AssertSequenceEqual(new[] { "owner" }, bootstrap.User.Roles.ToArray(), "Bootstrapped user must have owner role");

        AssertThrows<InvalidOperationException>(
            () => auth.BootstrapOwner(new BootstrapOwnerInput("second_owner", "Other", "AnotherPass!88")),
            "Second owner bootstrap must fail");

        // Confirm neither plaintext password nor plaintext recovery key is persisted in SQLite.
        db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT password_hash, recovery_key_hash FROM users WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", bootstrap.User.Id);
            using var reader = cmd.ExecuteReader();
            AssertTrue(reader.Read(), "Owner row must exist");
            var storedPw = reader.GetString(0);
            var storedRec = reader.GetString(1);
            AssertTrue(!storedPw.Contains("InitialOwner!88", StringComparison.Ordinal), "Plaintext password must never be stored");
            AssertTrue(!storedRec.Contains(bootstrap.RecoveryKey, StringComparison.Ordinal), "Plaintext recovery key must never be stored");
            AssertTrue(storedRec.StartsWith("pbkdf2-sha256$310000$", StringComparison.Ordinal), "Recovery key must use PBKDF2-SHA256");
            return true;
        });

        // Verify with lowercase & without hyphens to confirm operator-friendly normalization works.
        var compactLowerKey = bootstrap.RecoveryKey.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        AssertTrue(auth.VerifyOwnerRecoveryKey("chief_owner", compactLowerKey), "Valid recovery key must verify");
        AssertTrue(!auth.VerifyOwnerRecoveryKey("chief_owner", "GWPOS-AAAAA-BBBBB-CCCCC-DDDDD-EEEEE"), "Invalid recovery key must fail");

        var reset = auth.ResetOwnerPasswordWithRecoveryKey("chief_owner", bootstrap.RecoveryKey, "RotatedOwner!99");
        AssertTrue(reset.Succeeded, "Recovery reset should succeed with valid recovery key");
        AssertTrue(!string.IsNullOrWhiteSpace(reset.NewRecoveryKey) && reset.NewRecoveryKey != bootstrap.RecoveryKey, "One-time recovery key must rotate on reset");

        // Old password & old recovery key must no longer work; new password & new recovery key must work.
        AssertTrue(!auth.AuthenticateWithPassword("chief_owner", "InitialOwner!88").Succeeded, "Old password must stop working");
        AssertTrue(auth.AuthenticateWithPassword("chief_owner", "RotatedOwner!99").Succeeded, "New password must succeed");
        AssertTrue(!auth.VerifyOwnerRecoveryKey("chief_owner", bootstrap.RecoveryKey), "Used recovery key must be invalidated after rotation");
        AssertTrue(auth.VerifyOwnerRecoveryKey("chief_owner", reset.NewRecoveryKey!), "Rotated recovery key must verify");
    }

    public void LastActiveOwnerProtection_BlocksDeactivationOrDemotionUntilSecondActiveOwnerExists()
    {
        using var db = new SqliteDatabase(_dbPath);
        var auth = new AuthStore(db);

        var owner1 = auth.BootstrapOwner(new BootstrapOwnerInput("owner1", "Primary Owner", "OwnerPass!111")).User;

        var deactivateBlocked = AssertThrows<InvalidOperationException>(
            () => auth.SetUserActive(owner1.Id, isActive: false, actorUserId: owner1.Id),
            "Last active owner deactivation must be blocked");
        AssertTrue(deactivateBlocked.Message.StartsWith("LAST_OWNER_PROTECTED", StringComparison.Ordinal));

        var demoteBlocked = AssertThrows<InvalidOperationException>(
            () => auth.SetUserRoles(owner1.Id, ["manager"], actorUserId: owner1.Id),
            "Removing owner role from last active owner must be blocked");
        AssertTrue(demoteBlocked.Message.StartsWith("LAST_OWNER_PROTECTED", StringComparison.Ordinal));

        // Add an INACTIVE second owner -> must NOT count as active owner!
        var inactiveOwner2 = auth.CreateUser(
            new CreateUserInput("owner2_inactive", "Backup Owner", "OwnerPass!222", ["owner"], IsActive: false),
            actorUserId: owner1.Id);
        AssertThrows<InvalidOperationException>(
            () => auth.SetUserActive(owner1.Id, isActive: false, actorUserId: owner1.Id),
            "Inactive owner must not satisfy last-active-owner guard");

        // Activate second owner -> now owner1 can be demoted or deactivated, while owner2 becomes protected.
        auth.SetUserActive(inactiveOwner2.Id, isActive: true, actorUserId: owner1.Id);
        var demotedOwner1 = auth.SetUserRoles(owner1.Id, ["manager"], actorUserId: owner1.Id);
        AssertSequenceEqual(new[] { "manager" }, demotedOwner1.Roles.ToArray(), "Owner1 should now hold manager role");

        AssertThrows<InvalidOperationException>(
            () => auth.SetUserActive(inactiveOwner2.Id, isActive: false, actorUserId: owner1.Id),
            "New sole active owner must be protected against deactivation");
    }

    public void RolesAndPermissions_ResolvesLeastPrivilegeAndClearsEffectivePermissionsWhenInactive()
    {
        using var db = new SqliteDatabase(_dbPath);
        var auth = new AuthStore(db);

        var owner = auth.BootstrapOwner(new BootstrapOwnerInput("owner1", "Owner", "OwnerPass!123")).User;
        var cashier = auth.CreateUser(
            new CreateUserInput("cashier1", "Asha", "CashierPass!123", ["cashier"], Pin: "1234"),
            owner.Id);
        var weigher = auth.CreateUser(
            new CreateUserInput("weigher1", "Ravi", "WeigherPass!123", ["weighing_operator"]),
            owner.Id);
        var clerk = auth.CreateUser(
            new CreateUserInput("clerk1", "Meera", "ClerkPass!123", ["inventory_clerk"]),
            owner.Id);
        var auditor = auth.CreateUser(
            new CreateUserInput("auditor1", "Vikram", "AuditorPass!123", ["auditor"]),
            owner.Id);

        AssertTrue(auth.HasPermission(owner.Id, "users.manage"), "Owner must have users.manage");
        AssertTrue(auth.HasPermission(owner.Id, "restore.run"), "Owner must have restore.run");

        AssertTrue(auth.HasPermission(cashier.Id, "pos.sell"), "Cashier must have pos.sell");
        AssertTrue(auth.HasPermission(cashier.Id, "pos.shift.open"), "Cashier must have pos.shift.open");
        AssertTrue(!auth.HasPermission(cashier.Id, "pos.return_approve"), "Cashier must not self-approve returns");
        AssertTrue(!auth.HasPermission(cashier.Id, "users.manage"), "Cashier must not manage users");

        AssertTrue(auth.HasPermission(weigher.Id, "weighing.capture"), "Weighing operator must capture weights");
        AssertTrue(!auth.HasPermission(weigher.Id, "pos.sell"), "Weighing operator must not checkout sales");

        AssertTrue(auth.HasPermission(clerk.Id, "purchases.write"), "Inventory clerk must access purchases");
        AssertTrue(auth.HasPermission(clerk.Id, "inventory.adjust"), "Inventory clerk must adjust inventory");
        AssertTrue(!auth.HasPermission(clerk.Id, "pos.sell"), "Inventory clerk must not access POS checkout");

        AssertTrue(auth.HasPermission(auditor.Id, "audit.read"), "Auditor must read audit logs");
        AssertTrue(auth.HasPermission(auditor.Id, "reports.read_all"), "Auditor must read all reports");
        AssertTrue(!auth.HasPermission(auditor.Id, "purchases.write"), "Auditor must be read-only");

        var pinOk = auth.VerifyPin("cashier1", "1234");
        AssertTrue(pinOk.Succeeded && pinOk.Permissions.Contains("pos.sell"), "PIN auth must resolve role permissions");

        // Deactivating user removes effective permissions and blocks login.
        auth.SetUserActive(cashier.Id, isActive: false, owner.Id);
        AssertEqual(0, auth.GetUserPermissions(cashier.Id).Count, "Inactive user must have zero effective permissions");
        AssertTrue(!auth.HasPermission(cashier.Id, "pos.sell"), "Inactive user permission check must fail");
        AssertEqual("USER_INACTIVE", auth.AuthenticateWithPassword("cashier1", "CashierPass!123").Code);
    }

    public void AuditEvents_PersistsHistoryAndEnforcesAppendOnlyTriggers()
    {
        using var db = new SqliteDatabase(_dbPath);
        var auth = new AuthStore(db);

        var owner = auth.BootstrapOwner(new BootstrapOwnerInput("owner1", "Owner", "OwnerPass!123")).User;
        var appended = auth.AppendAuditEvent(new AuditEventInput(
            EventType: "settings.checked",
            Outcome: "success",
            ActorUserId: owner.Id,
            ActorUsername: owner.Username,
            TargetType: "system",
            TargetId: "security",
            DetailsJson: """{"note":"baseline check"}"""));

        var events = auth.ListAuditEvents(limit: 20);
        AssertTrue(events.Any(e => e.EventType == "owner.bootstrapped" && e.ActorUserId == owner.Id), "Bootstrap audit event expected");
        AssertTrue(events.Any(e => e.Id == appended.Id && e.EventType == "settings.checked"), "Custom audit event expected");

        // Verify SQLite append-only triggers reject both UPDATE and DELETE.
        var updateEx = AssertThrows<SqliteException>(() =>
        {
            db.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE audit_events SET outcome = 'failure' WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", appended.Id);
                cmd.ExecuteNonQuery();
            });
        }, "Updating audit_events must be aborted by SQLite trigger");
        AssertTrue(updateEx.Message.Contains("AUDIT_EVENTS_APPEND_ONLY", StringComparison.Ordinal));

        var deleteEx = AssertThrows<SqliteException>(() =>
        {
            db.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM audit_events WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", appended.Id);
                cmd.ExecuteNonQuery();
            });
        }, "Deleting audit_events must be aborted by SQLite trigger");
        AssertTrue(deleteEx.Message.Contains("AUDIT_EVENTS_APPEND_ONLY", StringComparison.Ordinal));
    }

    private static long CountRows(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void AssertHasColumn(SqliteConnection conn, string table, string column)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table})";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        }

        throw new InvalidOperationException($"Expected column {table}.{column} was not created by migration 008.");
    }

    private static void AssertTrue(bool condition, string message = "Assertion failed")
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message ?? "Assertion failed"}: expected '{expected}', actual '{actual}'.");
    }

    private static void AssertSequenceEqual<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, string? message = null)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException($"{message ?? "Sequence mismatch"}: expected [{string.Join(",", expected)}], actual [{string.Join(",", actual)}].");
    }

    private static TException AssertThrows<TException>(Action action, string message) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }

        throw new InvalidOperationException($"{message} (no {typeof(TException).Name} was thrown).");
    }
}
