using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class CoreFoundationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public CoreFoundationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-core-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-core.db");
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

    public void DatabaseOptions_RejectsUncAndNetworkPaths_AndUsesDefaultLocalPath()
    {
        var defaultOpts = new DatabaseOptions();
        AssertTrue(
            defaultOpts.DatabasePath.EndsWith(
                Path.Combine("SmartWeighing", "weighpos.db"),
                StringComparison.OrdinalIgnoreCase),
            "Default database path should remain %LOCALAPPDATA%\\SmartWeighing\\weighpos.db");

        bool rejectedUncBackslash = false;
        try
        {
            _ = new DatabaseOptions(@"\\fileserver\shared\weighpos.db");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("NETWORK_SHARE_NOT_SUPPORTED", StringComparison.Ordinal))
        {
            rejectedUncBackslash = true;
        }
        AssertTrue(rejectedUncBackslash, "UNC backslash path must be rejected for SQLite WAL.");

        bool rejectedUncForward = false;
        try
        {
            _ = new DatabaseOptions("//fileserver/shared/weighpos.db");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("NETWORK_SHARE_NOT_SUPPORTED", StringComparison.Ordinal))
        {
            rejectedUncForward = true;
        }
        AssertTrue(rejectedUncForward, "UNC forward-slash path must be rejected for SQLite WAL.");
    }

    public void DatabaseInitializer_IsIdempotent_AndPreservesExistingDataCredentialsAndSequences()
    {
        var opts = new DatabaseOptions(_dbPath);
        string productId;

        using (var ctx = DatabaseInitializer.Initialize(opts))
        {
            var prod = ctx.Products.Save(new JsonObject
            {
                ["nameEn"] = "Organic Tomato",
                ["shortLabel"] = "TOMATO",
                ["category"] = "Vegetables",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["purchaseCost"] = 40.0,
                ["sellingPrice"] = 60.0,
                ["isActive"] = true,
            });
            productId = prod["id"]!.GetValue<string>();

            var boot = ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("owner_one", "Owner One", "OwnerPass!2026"));
            var ownerActor = new AuthenticatedActor(
                boot.User.Id,
                boot.User.Username,
                boot.User.DisplayName,
                boot.User.Roles,
                ctx.Auth.GetUserPermissions(boot.User.Id),
                "POS-01");

            ctx.Purchases.PostOpeningStock(
                new OpeningStockInput("open-core-1", productId, PurchaseStore.QtyToMicros(10m), 4000, "Initial"),
                ownerActor);

            var sale = ctx.Sales.FinalizeSale(
                new FinalizeSaleInput(
                    "sale-core-1",
                    "walk-in",
                    "Walk-in",
                    0,
                    "cash",
                    6000,
                    [new PosCheckoutLineInput(productId, PurchaseStore.QtyToMicros(1m))]),
                ownerActor);
            AssertEqual("WP-0001", sale.Sale.InvoiceNumber, "First invoice number");
        }

        // Re-initialize twice to prove idempotency and preservation.
        using (var ctx2 = DatabaseInitializer.Initialize(opts))
        {
            AssertTrue(!ctx2.Auth.NeedsOwnerBootstrap(), "Owner must still exist after re-init");
            var login = ctx2.Auth.AuthenticateWithPassword("owner_one", "OwnerPass!2026");
            AssertTrue(login.Succeeded, "Existing Owner password hash must remain valid");
        }

        using (var ctx3 = DatabaseInitializer.Initialize(opts))
        {
            var sale2 = ctx3.Sales.FinalizeSale(
                new FinalizeSaleInput(
                    "sale-core-2",
                    "walk-in",
                    "Walk-in",
                    0,
                    "cash",
                    6000,
                    [new PosCheckoutLineInput(productId, PurchaseStore.QtyToMicros(1m))]));
            AssertEqual("WP-0002", sale2.Sale.InvoiceNumber, "Invoice sequence must continue from WP-0001 to WP-0002");

            var migrations = ctx3.Database.Read(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM schema_migrations;";
                return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            });
            AssertEqual(11L, migrations, "Migrations 001-011 must remain recorded");

            var stock = ctx3.Products.Get(productId)?["currentStock"]?.GetValue<decimal>() ?? -1m;
            AssertEqual(8m, stock, "Stock balance must be preserved across re-initializations");
        }
    }

    public void SqliteDatabase_Write_UsesImmediateTransactions_AndRollsBackCleanly()
    {
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath));

        var threw = false;
        try
        {
            ctx.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO meta (key, value) VALUES ('rollback_probe', '1');";
                cmd.ExecuteNonQuery();
                throw new InvalidOperationException("Simulated mid-transaction failure");
            });
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        AssertTrue(threw, "Expected simulated failure to throw");

        var count = ctx.Database.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM meta WHERE key = 'rollback_probe';";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        });
        AssertEqual(0L, count, "Rolled-back write must not persist partial meta row");
    }

    public void ProductStore_ConcurrentReadsWritesAndCheckConflicts_AreThreadSafe()
    {
        using var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath));

        const int workerCount = 6;
        const int opsPerWorker = 10;
        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        var tasks = Enumerable.Range(0, workerCount).Select(w => Task.Run(() =>
        {
            try
            {
                for (var i = 0; i < opsPerWorker; i++)
                {
                    var code = $"CON{w:D2}{(w * 10 + i):D3}";
                    var plu = (9000 + w * 10 + i).ToString(CultureInfo.InvariantCulture);
                    _ = ctx.Products.CheckConflicts(code, plu, [$"890{w}{i:D4}"], null);
                    _ = ctx.Products.PeekNextCodes("Vegetables");
                    ctx.Products.Save(new JsonObject
                    {
                        ["nameEn"] = $"Concurrent Item {w}-{i}",
                        ["shortLabel"] = $"CI{w}{i}",
                        ["category"] = "Vegetables",
                        ["sellMode"] = "weight",
                        ["unit"] = "kg",
                        ["sku"] = code,
                        ["plu"] = plu,
                        ["skuAuto"] = false,
                        ["pluAuto"] = false,
                        ["sellingPrice"] = 50.0,
                        ["isActive"] = true,
                    });
                    _ = ctx.Products.List();
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        })).ToArray();

        Task.WaitAll(tasks);
        AssertTrue(errors.IsEmpty, $"Concurrent ProductStore operations failed: {errors.FirstOrDefault()?.Message}");
        AssertEqual(workerCount * opsPerWorker, ctx.Products.List().Count, "All concurrently saved products must persist");
    }

    public void SqliteDatabase_BackupTo_PreservesActiveWalDataAndRestoresCleanly()
    {
        var backupPath = Path.Combine(_tempDir, "backups", "weighpos-backup.db");
        var restoredPath = Path.Combine(_tempDir, "restored", "weighpos-restored.db");

        using (var ctx = DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath, enableWal: true)))
        {
            ctx.Auth.BootstrapOwner(new BootstrapOwnerInput("backup_owner", "Backup Owner", "BackupPass!2026"));
            var prod = ctx.Products.Save(new JsonObject
            {
                ["nameEn"] = "WAL Apple",
                ["shortLabel"] = "APPLE",
                ["category"] = "Fruits",
                ["sellMode"] = "weight",
                ["unit"] = "kg",
                ["sellingPrice"] = 120.0,
                ["isActive"] = true,
            });
            var pid = prod["id"]!.GetValue<string>();
            ctx.Purchases.PostOpeningStock(new OpeningStockInput("open-bak-1", pid, PurchaseStore.QtyToMicros(5m), 9000, "Opening"));

            // Capture backup while WAL DB is open with active committed data.
            ctx.Database.BackupTo(backupPath);
        }

        AssertTrue(File.Exists(backupPath), "Backup file must exist");

        // Verify standalone integrity_check directly on the backup file.
        var integrity = CheckIntegrity(backupPath);
        AssertEqual("ok", integrity, "Backup PRAGMA integrity_check must return ok");

        // Restore into a separate temporary location and verify all records & Owner auth.
        var restoredDir = Path.GetDirectoryName(restoredPath)!;
        Directory.CreateDirectory(restoredDir);
        File.Copy(backupPath, restoredPath, overwrite: false);

        using var restoredCtx = DatabaseInitializer.Initialize(new DatabaseOptions(restoredPath));
        AssertEqual(1, restoredCtx.Products.List().Count, "Restored product count must match");
        AssertEqual(5m, restoredCtx.Products.List()[0]["currentStock"]?.GetValue<decimal>() ?? 0m, "Restored stock must match");
        var migrationCount = restoredCtx.Database.Read(conn =>
        {
            using var migration = conn.CreateCommand();
            migration.CommandText =
                """
                SELECT COUNT(*)
                FROM schema_migrations
                WHERE version IN (
                  '010_product_selling_price_paise',
                  '011_database_integrity_protections'
                );
                """;
            return Convert.ToInt32(migration.ExecuteScalar());
        });
        AssertEqual(2, migrationCount, "Restored database has migrations 010 and 011 exactly once");
        AssertTrue(restoredCtx.Database.Read(conn =>
        {
            using var trigger = conn.CreateCommand();
            trigger.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'trg_stock_movements_no_delete';";
            return Convert.ToInt64(trigger.ExecuteScalar()) == 1;
        }), "Restored database includes migration 011 integrity triggers");
        var login = restoredCtx.Auth.AuthenticateWithPassword("backup_owner", "BackupPass!2026");
        AssertTrue(login.Succeeded, "Restored Owner credential must authenticate");
    }

    private static string CheckIntegrity(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        return (cmd.ExecuteScalar() as string ?? string.Empty).Trim();
    }
}
