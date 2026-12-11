using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class DatabaseIntegrityMigrationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public DatabaseIntegrityMigrationTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "smartweighing-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "integrity.db");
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
            // Temporary test databases may remain locked during Windows cleanup.
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertSqliteRejected(Action action, string prefix)
    {
        try
        {
            action();
        }
        catch (SqliteException ex) when (
            ex.Message.Contains(prefix, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Assertion failed: expected SQLite trigger '{prefix}' rejection.");
    }

    public void Migration011_AppliesAtomicallyAndPreserves001Through010()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));

        var migrations = context.Database.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT version
                FROM schema_migrations
                WHERE version IN (
                  '001_products_baseline',
                  '002_purchases_draft_schema',
                  '003_purchases_confirmation_stock',
                  '004_pos_sales_fefo',
                  '005_pos_sales_returns',
                  '006_pos_held_bills',
                  '007_pos_shifts_cash',
                  '008_users_roles_audit',
                  '009_multi_terminal_enrollment',
                  '010_product_selling_price_paise',
                  '011_database_integrity_protections'
                )
                ORDER BY version;
                """;
            using var reader = cmd.ExecuteReader();
            var versions = new List<string>();
            while (reader.Read())
                versions.Add(reader.GetString(0));
            return versions;
        });

        AssertTrue(
            migrations.Count == 11,
            "Migration 011 remains additive and preserves migrations 001-010");
    }

    public void Migration011_RollsBackWhen010PreconditionIsMissing()
    {
        using var db = new SqliteDatabase(_dbPath);
        try
        {
            DatabaseIntegrityMigration.EnsureMigration011(db);
            throw new InvalidOperationException(
                "Migration 011 should have stopped when migration 010 was missing.");
        }
        catch (InvalidOperationException ex) when (
            ex.Message.StartsWith(
                "MIGRATION_011_PRECONDITION:",
                StringComparison.Ordinal))
        {
        }

        var triggerCount = db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'trg_stock_movements%';";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        });
        AssertTrue(triggerCount == 0, "Failed migration leaves no partial integrity triggers");
    }

    public void StockMovements_ProtectAccountingAndDeletionButAllowAttribution()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));

        var product = context.Products.Save(new System.Text.Json.Nodes.JsonObject
        {
            ["nameEn"] = "Integrity Stock",
            ["shortLabel"] = "STOCK",
            ["category"] = "Groceries",
            ["sellMode"] = "count",
            ["unit"] = "piece",
            ["sellingPrice"] = 10m,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var productId = product["id"]!.GetValue<string>();
        var sku = product["sku"]!.GetValue<string>();

        context.Database.Write((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO stock_movements (
                  id, movement_type, product_id, product_name, sku, unit,
                  signed_qty_micros, batch_number, expiry_date,
                  unit_cost_paise, total_value_paise,
                  source_type, source_document_id, source_line_id,
                  reason, created_at
                ) VALUES (
                  'mov-integrity-1', 'opening', $pid,
                  'Test', $sku, 'piece',
                  1000000, '', '',
                  100, 100,
                  'opening_stock', 'opening-1', 'opening-line-1',
                  'Test opening', '2026-12-11T00:00:00Z'
                );
                """;
            cmd.Parameters.AddWithValue("$pid", productId);
            cmd.Parameters.AddWithValue("$sku", sku);
            cmd.ExecuteNonQuery();
        });

        context.Database.Write((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                "UPDATE stock_movements SET actor_name = 'Attribution' WHERE id = 'mov-integrity-1';";
            cmd.ExecuteNonQuery();
        });

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE stock_movements SET signed_qty_micros = 2000000 WHERE id = 'mov-integrity-1';";
                cmd.ExecuteNonQuery();
            }),
            "STOCK_MOVEMENT_ACCOUNTING_FIELDS_IMMUTABLE");

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "DELETE FROM stock_movements WHERE id = 'mov-integrity-1';";
                cmd.ExecuteNonQuery();
            }),
            "STOCK_MOVEMENT_DELETE_PROHIBITED");
    }

    public void PostedSalesProtectAccountingLinesAndPaymentsButAllowAttribution()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));
        var product = context.Products.Save(new System.Text.Json.Nodes.JsonObject
        {
            ["nameEn"] = "Integrity Sale",
            ["shortLabel"] = "SALE",
            ["category"] = "Groceries",
            ["sellMode"] = "count",
            ["unit"] = "piece",
            ["sellingPrice"] = 10m,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var productId = product["id"]!.GetValue<string>();
        var sku = product["sku"]!.GetValue<string>();

        context.Database.Write((conn, tx) =>
        {
            using var sale = conn.CreateCommand();
            sale.Transaction = tx;
            sale.CommandText =
                """
                INSERT INTO sales (
                  id, invoice_number, idempotency_key, customer_id, customer_name,
                  discount_percent_bps, subtotal_paise, discount_paise, tax_total_paise,
                  grand_total_paise, payment_method, received_paise, change_paise,
                  status, business_date, created_at
                ) VALUES (
                  'sale-integrity-1', 'WP-9001', 'sale-key-1', 'walk-in', 'Walk-in',
                  0, 1000, 0, 0,
                  1000, 'cash', 1000, 0,
                  'completed', '2026-12-11', '2026-12-11T00:00:00Z'
                );
                INSERT INTO sale_lines (
                  id, sale_id, line_index, product_id, product_name, sku, unit,
                  quantity_micros, unit_price_paise, pricing_base_qty_micros, line_total_paise
                ) VALUES (
                  'sline-integrity-1', 'sale-integrity-1', 0, $pid,
                  'Test', $sku, 'piece',
                  1000000, 1000, 1000000, 1000
                );
                INSERT INTO payments (
                  id, sale_id, method, amount_paise, received_paise, change_paise,
                  status, created_at
                ) VALUES (
                  'pay-integrity-1', 'sale-integrity-1', 'cash', 1000, 1000, 0,
                  'recorded', '2026-12-11T00:00:00Z'
                );
                """;
            sale.Parameters.AddWithValue("$pid", productId);
            sale.Parameters.AddWithValue("$sku", sku);
            sale.ExecuteNonQuery();
        });

        context.Database.Write((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                "UPDATE sales SET actor_name = 'Cashier' WHERE id = 'sale-integrity-1';";
            cmd.ExecuteNonQuery();
        });

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE sales SET grand_total_paise = 900 WHERE id = 'sale-integrity-1';";
                cmd.ExecuteNonQuery();
            }),
            "SALE_ACCOUNTING_FIELDS_IMMUTABLE");
        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "DELETE FROM sale_lines WHERE id = 'sline-integrity-1';";
                cmd.ExecuteNonQuery();
            }),
            "SALE_LINE_DELETE_PROHIBITED");
        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE payments SET amount_paise = 900 WHERE id = 'pay-integrity-1';";
                cmd.ExecuteNonQuery();
            }),
            "PAYMENT_UPDATE_PROHIBITED");
    }

    public void PurchaseDraftEditConfirmCancelAndLineProtectionWork()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));

        var supplier = context.Purchases.SaveSupplier(
            new SupplierInput(null, "INT-SUP", "Integrity Supplier"));
        var product = context.Products.Save(new System.Text.Json.Nodes.JsonObject
        {
            ["nameEn"] = "Integrity Purchase",
            ["shortLabel"] = "PUR",
            ["category"] = "Groceries",
            ["sellMode"] = "count",
            ["unit"] = "piece",
            ["sellingPrice"] = 10m,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });

        var draft = context.Purchases.SaveDraft(
            new PurchaseDraftInput(
                null,
                supplier.Id,
                "INV-INTEGRITY",
                "2026-12-11",
                "2026-12-11",
                "",
                "",
                "exclusive",
                0,
                [
                    new PurchaseLineInput(
                        product["id"]!.GetValue<string>(),
                        1000000,
                        1000000,
                        1000,
                        0)
                ]));

        AssertTrue(draft.Status == "draft", "Draft purchase is created");

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE purchases SET status = 'received', supplier_id = 'changed' WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", draft.Id);
                cmd.ExecuteNonQuery();
            }),
            "PURCHASE_POSTING_FIELDS_IMMUTABLE");

        context.Purchases.CancelDraft(draft.Id);

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE purchases SET notes = 'changed' WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", draft.Id);
                cmd.ExecuteNonQuery();
            }),
            "POSTED_PURCHASE_FIELDS_IMMUTABLE");
    }

    public void HeldBillsPreserveHeldEditingAndCompletionTransitions()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));

        var product = context.Products.Save(new System.Text.Json.Nodes.JsonObject
        {
            ["nameEn"] = "Integrity Tomato",
            ["shortLabel"] = "TOM",
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 60m,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var productId = product["id"]!.GetValue<string>();

        var held = context.Sales.HoldBill(
            new HoldBillInput(
                "held-integrity-1",
                "walk-in",
                "Walk-in",
                0,
                "cash",
                "Integrity held bill",
                [new HeldBillLineInput(productId, 1000000)]));

        var edited = context.Sales.HoldBill(
            new HoldBillInput(
                "held-integrity-edit",
                "walk-in",
                "Walk-in",
                0,
                "upi",
                "Edited held bill",
                [new HeldBillLineInput(productId, 2000000)],
                held.HeldBill.Id,
                held.HeldBill.Version));

        AssertTrue(edited.HeldBill.Status == "held", "Held bill editing remains allowed");

        var discarded = context.Sales.DiscardHeldBill(
            held.HeldBill.Id,
            edited.HeldBill.Version);
        AssertTrue(discarded.Status == "discarded", "Held-to-discarded transition remains allowed");

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE carts SET note = 'changed' WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", held.HeldBill.Id);
                cmd.ExecuteNonQuery();
            }),
            "COMPLETED_HELD_BILL_MUTATION_PROHIBITED");
    }

    public void ShiftsAndCashMovementsProtectClosedAndHistoricalRecords()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));

        var shift = context.Sales.OpenShift(
            new OpenShiftInput(
                "integrity-open",
                10000,
                "Counter",
                "Integrity test"));

        context.Sales.RecordCashMovement(
            new CashMovementInput(
                "integrity-cash-1",
                shift.Shift.Id,
                "cash_in",
                1000,
                "Test cash"));

        var closed = context.Sales.CloseShift(
            new CloseShiftInput(
                "integrity-close",
                shift.Shift.Id,
                11000,
                ClosingNote: "Integrity close"));

        AssertTrue(closed.Shift.Status == "closed", "Legitimate open-to-close transition works");

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE shifts SET opening_cash_paise = 1 WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", shift.Shift.Id);
                cmd.ExecuteNonQuery();
            }),
            "CLOSED_SHIFT_MUTATION_PROHIBITED");

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    """
                    UPDATE cash_movements
                    SET amount_paise = 1
                    WHERE idempotency_key = 'integrity-cash-1';
                    """;
                cmd.ExecuteNonQuery();
            }),
            "CASH_MOVEMENT_ACCOUNTING_FIELDS_IMMUTABLE");
    }

    public void Migration010And011_RehearseRepresentativeHistoricalDatabase()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));

        var product = context.Products.Save(new System.Text.Json.Nodes.JsonObject
        {
            ["nameEn"] = "Rehearsal Tomato",
            ["shortLabel"] = "TOM",
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 60m,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var productId = product["id"]!.GetValue<string>();

        var supplier = context.Purchases.SaveSupplier(
            new SupplierInput(null, "REH-SUP", "Rehearsal Supplier"));
        var receipt = context.Purchases.SaveDraft(new PurchaseDraftInput(
            null,
            supplier.Id,
            "REH-INV-001",
            "2026-12-11",
            "2026-12-11",
            "",
            "",
            "exclusive",
            0,
            [
                new PurchaseLineInput(
                    productId,
                    1000000,
                    1000000,
                    4000,
                    0)
            ]));
        context.Purchases.Confirm(receipt.Id);

        var shift = context.Sales.OpenShift(
            new OpenShiftInput(
                "reh-open",
                10000,
                "Rehearsal",
                "Rehearsal shift"));
        var sale = context.Sales.FinalizeSale(
            new FinalizeSaleInput(
                "reh-sale",
                "walk-in",
                "Walk-in",
                0,
                "cash",
                6000,
                [new PosCheckoutLineInput(productId, 1000000)]));

        var originalSaleLinePrice = sale.Sale.Lines[0].UnitPricePaise;
        AssertTrue(originalSaleLinePrice == 6000, "Sale-line snapshot remains 6000 paise");

        var held = context.Sales.HoldBill(new HoldBillInput(
            "reh-held",
            "walk-in",
            "Walk-in",
            0,
            "cash",
            "Rehearsal held bill",
            [new HeldBillLineInput(productId, 500000)]));
        AssertTrue(held.HeldBill.Status == "held", "Held bill remains intact");

        var migrationCheck = context.Database.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT COUNT(*)
                FROM schema_migrations
                WHERE version IN (
                  '010_product_selling_price_paise',
                  '011_database_integrity_protections'
                );
                """;
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        });
        AssertTrue(migrationCheck == 2, "Migration 010 and 011 are each recorded once");

        context.Database.Read(conn =>
        {
            using var integrity = conn.CreateCommand();
            integrity.CommandText = "PRAGMA integrity_check;";
            AssertTrue(
                (integrity.ExecuteScalar() as string) == "ok",
                "Rehearsal database integrity_check returns ok");

            using var foreignKeys = conn.CreateCommand();
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var rows = foreignKeys.ExecuteReader();
            AssertTrue(!rows.Read(), "Rehearsal database has no foreign-key violations");
            return true;
        });

        var currentSaleLinePrice = context.Database.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT unit_price_paise FROM sale_lines WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", sale.Sale.Lines[0].Id);
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        });
        AssertTrue(
            currentSaleLinePrice == originalSaleLinePrice,
            "Historical sale-line snapshot is unchanged after migrations");
    }

    public void ReturnsAndReturnLinesProtectCompletedReturnRecords()
    {
        using var context = DatabaseInitializer.Initialize(
            new DatabaseOptions(_dbPath));
        var product = context.Products.Save(new System.Text.Json.Nodes.JsonObject
        {
            ["nameEn"] = "Integrity Return",
            ["shortLabel"] = "RETURN",
            ["category"] = "Groceries",
            ["sellMode"] = "count",
            ["unit"] = "piece",
            ["sellingPrice"] = 10m,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var productId = product["id"]!.GetValue<string>();
        var sku = product["sku"]!.GetValue<string>();

        context.Database.Write((conn, tx) =>
        {
            using var sale = conn.CreateCommand();
            sale.Transaction = tx;
            sale.CommandText =
                """
                INSERT INTO sales (
                  id, invoice_number, idempotency_key, customer_id, customer_name,
                  discount_percent_bps, subtotal_paise, discount_paise, tax_total_paise,
                  grand_total_paise, payment_method, received_paise, change_paise,
                  status, business_date, created_at
                ) VALUES (
                  'sale-return-integrity', 'WP-9002', 'sale-return-key',
                  'walk-in', 'Walk-in', 0, 1000, 0, 0, 1000,
                  'cash', 1000, 0, 'completed', '2026-12-11', '2026-12-11T00:00:00Z'
                );
                INSERT INTO sale_lines (
                  id, sale_id, line_index, product_id, product_name, sku, unit,
                  quantity_micros, unit_price_paise, pricing_base_qty_micros, line_total_paise
                ) VALUES (
                  'sline-return-integrity', 'sale-return-integrity', 0,
                  $pid, 'Test', $sku, 'piece',
                  1000000, 1000, 1000000, 1000
                );
                INSERT INTO returns (
                  id, return_number, sale_id, idempotency_key, refund_method,
                  total_refund_paise, business_date, created_at
                ) VALUES (
                  'return-integrity', 'RET-9001', 'sale-return-integrity',
                  'return-key', 'cash', 100, '2026-12-11', '2026-12-11T00:00:00Z'
                );
                INSERT INTO return_lines (
                  id, return_id, line_index, sale_line_id, product_id,
                  product_name, sku, unit, quantity_micros, unit_price_paise,
                  refund_paise, condition, disposition, reason
                ) VALUES (
                  'rline-integrity', 'return-integrity', 0, 'sline-return-integrity',
                  $pid, 'Test', $sku, 'piece',
                  100000, 1000, 100, 'damaged', 'waste', 'Integrity test'
                );
                """;
            sale.Parameters.AddWithValue("$pid", productId);
            sale.Parameters.AddWithValue("$sku", sku);
            sale.ExecuteNonQuery();
        });

        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "UPDATE returns SET total_refund_paise = 200 WHERE id = 'return-integrity';";
                cmd.ExecuteNonQuery();
            }),
            "RETURN_ACCOUNTING_FIELDS_IMMUTABLE");
        AssertSqliteRejected(
            () => context.Database.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "DELETE FROM return_lines WHERE id = 'rline-integrity';";
                cmd.ExecuteNonQuery();
            }),
            "RETURN_LINE_DELETE_PROHIBITED");
    }
}
