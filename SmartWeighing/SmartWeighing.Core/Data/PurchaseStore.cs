using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed record SupplierRecord(
    string Id,
    string Code,
    string Name,
    string? Gstin,
    string? Phone,
    string? City,
    bool IsActive,
    string CreatedAt,
    string UpdatedAt);

public sealed record SupplierInput(
    string? Id,
    string Code,
    string Name,
    string? Gstin = null,
    string? Phone = null,
    string? City = null,
    bool IsActive = true,
    string? IdempotencyKey = null);

public sealed record PurchaseLineInput(
    string ProductId,
    long OrderedQtyMicros,
    long ReceivedQtyMicros,
    long UnitCostPaise,
    long TaxRateScaled,
    string BatchNumber = "",
    string ExpiryDate = "");

public sealed record PurchaseDraftInput(
    string? Id,
    string SupplierId,
    string SupplierInvoiceNo,
    string InvoiceDate,
    string ReceivedDate,
    string PurchaseOrderRef,
    string Notes,
    string TaxMode,
    long DiscountPaise,
    IReadOnlyList<PurchaseLineInput> Items,
    string? IdempotencyKey = null,
    long? ExpectedVersion = null);

public sealed record PurchaseLineRecord(
    string Id,
    int LineIndex,
    string ProductId,
    string ProductName,
    string Sku,
    string Unit,
    long OrderedQtyMicros,
    long ReceivedQtyMicros,
    long UnitCostPaise,
    long TaxRateScaled,
    string BatchNumber,
    string ExpiryDate,
    long TaxAmountPaise,
    long LineTotalPaise);

public sealed record PurchaseReceiptRecord(
    string Id,
    string ReceiptNumber,
    string SupplierId,
    string SupplierName,
    string SupplierInvoiceNo,
    string InvoiceDate,
    string ReceivedDate,
    string PurchaseOrderRef,
    string Notes,
    string TaxMode,
    long DiscountPaise,
    string Status,
    IReadOnlyList<PurchaseLineRecord> Items,
    long SubtotalPaise,
    long TaxTotalPaise,
    long GrandTotalPaise,
    string CreatedAt,
    string UpdatedAt,
    string? CancelledAt,
    string? ConfirmedAt = null,
    long Version = 1);

public sealed record PurchaseReturnLineInput(
    string PurchaseLineId,
    long QuantityMicros);

public sealed record PostPurchaseReturnInput(
    string IdempotencyKey,
    string ReceiptId,
    string Reason,
    IReadOnlyList<PurchaseReturnLineInput> Lines);

public sealed record PurchaseReturnLineRecord(
    string Id,
    int LineIndex,
    string PurchaseLineId,
    string ProductId,
    string ProductName,
    string Sku,
    string Unit,
    long QuantityMicros,
    long UnitCostPaise,
    long LineValuePaise,
    string BatchNumber,
    string ExpiryDate);

public sealed record PurchaseReturnRecord(
    string Id,
    string ReturnNumber,
    string PurchaseId,
    string ReceiptNumber,
    string SupplierId,
    string SupplierName,
    string IdempotencyKey,
    string Reason,
    long TotalQuantityMicros,
    long TotalValuePaise,
    string CreatedAt,
    IReadOnlyList<PurchaseReturnLineRecord> Lines,
    IReadOnlyList<string> MovementIds);

public sealed record PurchaseReturnLineStateRecord(
    PurchaseLineRecord Line,
    long ReturnedQtyMicros,
    long OnHandQtyMicros,
    long ReturnableQtyMicros);

public sealed record PurchaseReturnContextRecord(
    PurchaseReceiptRecord Receipt,
    IReadOnlyList<PurchaseReturnLineStateRecord> LineStates,
    IReadOnlyList<PurchaseReturnRecord> Returns,
    long TotalReturnedQuantityMicros,
    long TotalReturnedValuePaise);

public sealed record PostPurchaseReturnResult(
    PurchaseReturnRecord ReturnRecord,
    bool AlreadyCommitted);

public sealed record StockMovementRecord(
    string Id,
    string MovementType,
    string ProductId,
    string ProductName,
    string Sku,
    string Unit,
    long SignedQtyMicros,
    string BatchNumber,
    string ExpiryDate,
    long UnitCostPaise,
    long TotalValuePaise,
    string SourceType,
    string SourceDocumentId,
    string SourceLineId,
    string Reason,
    string CreatedAt);

public sealed record StockBalanceRecord(
    string ProductId,
    string BatchNumber,
    string ExpiryDate,
    long QuantityMicros,
    long AvgUnitCostPaise,
    string UpdatedAt);

public sealed record OpeningStockInput(
    string RequestId,
    string ProductId,
    long QuantityMicros,
    long UnitCostPaise,
    string Reason,
    string BatchNumber = "",
    string ExpiryDate = "",
    string? SourceDocumentId = null);

public sealed record OpeningStockResult(
    StockMovementRecord Movement,
    StockBalanceRecord Balance,
    bool AlreadyPosted);

public sealed record StockAdjustmentInput(
    string RequestId,
    string MovementType,
    string ProductId,
    long SignedQtyMicros,
    long UnitCostPaise,
    string Reason,
    string BatchNumber = "",
    string ExpiryDate = "",
    string? SourceDocumentId = null);

public sealed record StockAdjustmentResult(
    StockMovementRecord Movement,
    StockBalanceRecord Balance,
    bool AlreadyPosted);

public sealed record PurchaseFilter(
    string? Search = null,
    string? Status = null,
    string? SupplierId = null,
    string? DateFrom = null,
    string? DateTo = null);

/// <summary>
/// SQLite store for suppliers, purchase receipt headers/lines, and purchase confirmation stock updates.
/// Uses exact integer paise (1 INR = 100 paise) and integer micro-units
/// (1,000,000 = 1 base unit; milligrams when unit is kg).
/// </summary>
public sealed class PurchaseStore
{
    public const long QtyMicrosPerUnit = 1_000_000L;
    public const long TaxRateScale = 1_000_000L; // 100% * 10^4

    private readonly SqliteDatabase _db;

    public PurchaseStore(SqliteDatabase db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));

        lock (_db.Gate)
        {
            EnsureSchema(_db.Connection);
            _db.RecordMigration("002_purchases_draft_schema");
            _db.RecordMigration("003_purchases_confirmation_stock");
            _db.RecordMigration("012_purchase_returns");
        }
    }

    public static long RupeesToPaise(decimal rupees) =>
        checked((long)decimal.Round(rupees * 100m, 0, MidpointRounding.AwayFromZero));

    public static bool TryParseRupeesToPaise(
        string? raw,
        out long paise)
    {
        paise = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var normalized = raw.Trim()
            .Replace(",", string.Empty, StringComparison.Ordinal)
            .Replace("₹", string.Empty, StringComparison.Ordinal);

        if (!decimal.TryParse(
                normalized,
                NumberStyles.AllowLeadingSign |
                NumberStyles.AllowDecimalPoint |
                NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var rupees))
            return false;

        if (rupees < 0m)
            return false;

        try
        {
            paise = RupeesToPaise(rupees);
            return true;
        }
        catch (OverflowException)
        {
            paise = 0;
            return false;
        }
    }

    public static long QtyToMicros(decimal qty) =>
        checked((long)decimal.Round(qty * QtyMicrosPerUnit, 0, MidpointRounding.AwayFromZero));

    public static long TaxPercentToScaled(decimal percent) =>
        checked((long)decimal.Round(percent * 10_000m, 0, MidpointRounding.AwayFromZero));

    public static long RoundDivHalfAwayFromZero(BigInteger numerator, BigInteger denominator)
    {
        if (denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(denominator));

        var neg = numerator < 0;
        var absNum = neg ? -numerator : numerator;
        var quot = BigInteger.DivRem(absNum, denominator, out var rem);
        if (rem * 2 >= denominator) quot += 1;
        return checked((long)(neg ? -quot : quot));
    }

    private static void EnsureSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS meta (
              key   TEXT PRIMARY KEY,
              value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS suppliers (
              id         TEXT PRIMARY KEY,
              code       TEXT NOT NULL UNIQUE COLLATE NOCASE,
              name       TEXT NOT NULL,
              gstin      TEXT,
              phone      TEXT,
              city       TEXT,
              is_active  INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0, 1)),
              created_at TEXT NOT NULL,
              updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_suppliers_name ON suppliers(name COLLATE NOCASE);

            CREATE TABLE IF NOT EXISTS purchases (
              id                  TEXT PRIMARY KEY,
              receipt_number      TEXT NOT NULL UNIQUE,
              supplier_id         TEXT NOT NULL REFERENCES suppliers(id),
              supplier_invoice_no TEXT NOT NULL DEFAULT '',
              invoice_date        TEXT NOT NULL,
              received_date       TEXT NOT NULL,
              purchase_order_ref  TEXT NOT NULL DEFAULT '',
              notes               TEXT NOT NULL DEFAULT '',
              tax_mode            TEXT NOT NULL CHECK (tax_mode IN ('inclusive', 'exclusive')),
              discount_paise      INTEGER NOT NULL DEFAULT 0 CHECK (discount_paise >= 0),
              status              TEXT NOT NULL CHECK (status IN ('draft', 'received', 'cancelled')),
              subtotal_paise      INTEGER NOT NULL DEFAULT 0 CHECK (subtotal_paise >= 0),
              tax_total_paise     INTEGER NOT NULL DEFAULT 0 CHECK (tax_total_paise >= 0),
              grand_total_paise   INTEGER NOT NULL DEFAULT 0 CHECK (grand_total_paise >= 0),
              created_at          TEXT NOT NULL,
              updated_at          TEXT NOT NULL,
              cancelled_at        TEXT,
              confirmed_at        TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_purchases_supplier ON purchases(supplier_id);
            CREATE INDEX IF NOT EXISTS ix_purchases_status_date ON purchases(status, received_date);

            CREATE TABLE IF NOT EXISTS purchase_lines (
              id                  TEXT PRIMARY KEY,
              purchase_id         TEXT NOT NULL REFERENCES purchases(id) ON DELETE CASCADE,
              line_index          INTEGER NOT NULL CHECK (line_index >= 0),
              product_id          TEXT NOT NULL REFERENCES products(id),
              product_name        TEXT NOT NULL,
              sku                 TEXT NOT NULL,
              unit                TEXT NOT NULL,
              ordered_qty_micros  INTEGER NOT NULL CHECK (ordered_qty_micros >= 0),
              received_qty_micros INTEGER NOT NULL CHECK (received_qty_micros >= 0),
              unit_cost_paise     INTEGER NOT NULL CHECK (unit_cost_paise >= 0),
              tax_rate_bps        INTEGER NOT NULL CHECK (tax_rate_bps >= 0 AND tax_rate_bps <= 1000000),
              batch_number        TEXT NOT NULL DEFAULT '',
              expiry_date         TEXT NOT NULL DEFAULT '',
              tax_amount_paise    INTEGER NOT NULL CHECK (tax_amount_paise >= 0),
              line_total_paise    INTEGER NOT NULL CHECK (line_total_paise >= 0),
              UNIQUE (purchase_id, line_index)
            );
            CREATE INDEX IF NOT EXISTS ix_purchase_lines_purchase ON purchase_lines(purchase_id);
            CREATE INDEX IF NOT EXISTS ix_purchase_lines_product ON purchase_lines(product_id);

            CREATE TABLE IF NOT EXISTS purchase_returns (
              id                     TEXT PRIMARY KEY,
              return_number          TEXT NOT NULL UNIQUE,
              purchase_id            TEXT NOT NULL REFERENCES purchases(id),
              supplier_id            TEXT NOT NULL REFERENCES suppliers(id),
              idempotency_key        TEXT NOT NULL UNIQUE,
              reason                 TEXT NOT NULL,
              total_quantity_micros  INTEGER NOT NULL CHECK (total_quantity_micros > 0),
              total_value_paise      INTEGER NOT NULL DEFAULT 0 CHECK (total_value_paise >= 0),
              created_at             TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_purchase_returns_purchase ON purchase_returns(purchase_id);
            CREATE INDEX IF NOT EXISTS ix_purchase_returns_created ON purchase_returns(created_at);

            CREATE TABLE IF NOT EXISTS purchase_return_lines (
              id                 TEXT PRIMARY KEY,
              return_id          TEXT NOT NULL REFERENCES purchase_returns(id) ON DELETE CASCADE,
              line_index         INTEGER NOT NULL CHECK (line_index >= 0),
              purchase_line_id   TEXT NOT NULL REFERENCES purchase_lines(id),
              product_id         TEXT NOT NULL REFERENCES products(id),
              product_name       TEXT NOT NULL,
              sku                TEXT NOT NULL,
              unit               TEXT NOT NULL,
              quantity_micros    INTEGER NOT NULL CHECK (quantity_micros > 0),
              unit_cost_paise    INTEGER NOT NULL CHECK (unit_cost_paise >= 0),
              line_value_paise   INTEGER NOT NULL CHECK (line_value_paise >= 0),
              batch_number       TEXT NOT NULL DEFAULT '',
              expiry_date        TEXT NOT NULL DEFAULT '',
              UNIQUE (return_id, line_index)
            );
            CREATE INDEX IF NOT EXISTS ix_purchase_return_lines_return ON purchase_return_lines(return_id);
            CREATE INDEX IF NOT EXISTS ix_purchase_return_lines_purchase_line ON purchase_return_lines(purchase_line_id);

            CREATE TRIGGER IF NOT EXISTS trg_purchase_returns_no_update
            BEFORE UPDATE ON purchase_returns
            BEGIN
                SELECT RAISE(ABORT, 'PURCHASE_RETURN_UPDATE_PROHIBITED');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_purchase_returns_no_delete
            BEFORE DELETE ON purchase_returns
            BEGIN
                SELECT RAISE(ABORT, 'PURCHASE_RETURN_DELETE_PROHIBITED');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_purchase_return_lines_no_update
            BEFORE UPDATE ON purchase_return_lines
            BEGIN
                SELECT RAISE(ABORT, 'PURCHASE_RETURN_LINE_UPDATE_PROHIBITED');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_purchase_return_lines_no_delete
            BEFORE DELETE ON purchase_return_lines
            BEGIN
                SELECT RAISE(ABORT, 'PURCHASE_RETURN_LINE_DELETE_PROHIBITED');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_purchase_returns_received_only
            BEFORE INSERT ON purchase_returns
            WHEN NOT EXISTS (
                SELECT 1 FROM purchases
                WHERE id = NEW.purchase_id AND status = 'received'
            )
            BEGIN
                SELECT RAISE(ABORT, 'PURCHASE_RETURN_REQUIRES_RECEIVED_RECEIPT');
            END;
            """;
        cmd.ExecuteNonQuery();

        EnsureStockLedgerSchema(conn);
        EnsureColumnExists(conn, "purchases", "confirmed_at", "TEXT");
    }

    /// <summary>
    /// Ensures the append-only stock_movements ledger and stock_balances projection
    /// tables exist so purchase, opening-stock, and POS sale stores share one schema.
    /// </summary>
    internal static void EnsureStockLedgerSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS stock_movements (
              id                  TEXT PRIMARY KEY,
              movement_type       TEXT NOT NULL CHECK (movement_type IN ('inbound', 'purchase-return', 'correction', 'sale', 'sale-return', 'wastage', 'adjustment', 'opening')),
              product_id          TEXT NOT NULL REFERENCES products(id),
              product_name        TEXT NOT NULL,
              sku                 TEXT NOT NULL,
              unit                TEXT NOT NULL,
              signed_qty_micros   INTEGER NOT NULL CHECK (signed_qty_micros <> 0),
              batch_number        TEXT NOT NULL DEFAULT '',
              expiry_date         TEXT NOT NULL DEFAULT '',
              unit_cost_paise     INTEGER NOT NULL DEFAULT 0 CHECK (unit_cost_paise >= 0),
              total_value_paise   INTEGER NOT NULL DEFAULT 0,
              source_type         TEXT NOT NULL,
              source_document_id  TEXT NOT NULL,
              source_line_id      TEXT NOT NULL,
              reason              TEXT NOT NULL DEFAULT '',
              created_at          TEXT NOT NULL,
              UNIQUE (movement_type, source_type, source_line_id)
            );
            CREATE INDEX IF NOT EXISTS ix_stock_movements_product_date ON stock_movements(product_id, created_at);
            CREATE INDEX IF NOT EXISTS ix_stock_movements_source ON stock_movements(source_document_id);

            CREATE TABLE IF NOT EXISTS stock_balances (
              product_id          TEXT NOT NULL REFERENCES products(id),
              batch_number        TEXT NOT NULL DEFAULT '',
              expiry_date         TEXT NOT NULL DEFAULT '',
              quantity_micros     INTEGER NOT NULL DEFAULT 0 CHECK (quantity_micros >= 0),
              avg_unit_cost_paise INTEGER NOT NULL DEFAULT 0 CHECK (avg_unit_cost_paise >= 0),
              updated_at          TEXT NOT NULL,
              PRIMARY KEY (product_id, batch_number, expiry_date)
            );
            CREATE INDEX IF NOT EXISTS ix_stock_balances_product ON stock_balances(product_id);
            """;
        cmd.ExecuteNonQuery();
    }

    private static void EnsureColumnExists(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnTypeSql)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({tableName});";
        using var r = check.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }
        r.Close();

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnTypeSql};";
        alter.ExecuteNonQuery();
    }

    public SupplierRecord SaveSupplier(SupplierInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var code = input.Code?.Trim() ?? string.Empty;
        var name = input.Name?.Trim() ?? string.Empty;
        if (code.Length == 0) throw new InvalidOperationException("INVALID_SUPPLIER:Supplier code is required");
        if (name.Length == 0) throw new InvalidOperationException("INVALID_SUPPLIER:Supplier name is required");

        var idempotencyKey = string.IsNullOrWhiteSpace(input.IdempotencyKey)
            ? null
            : input.IdempotencyKey.Trim();

        return _db.Write((conn, tx) =>
        {
            var hasIdemCol = HasColumn(conn, "suppliers", "idempotency_key", tx);
            if (string.IsNullOrWhiteSpace(input.Id) && idempotencyKey is not null && hasIdemCol)
            {
                using var idemCmd = conn.CreateCommand();
                idemCmd.Transaction = tx;
                idemCmd.CommandText =
                    """
                    SELECT id, code, name, gstin, phone, city, is_active, created_at, updated_at
                    FROM suppliers
                    WHERE idempotency_key = $key
                    LIMIT 1;
                    """;
                idemCmd.Parameters.AddWithValue("$key", idempotencyKey);
                using var ir = idemCmd.ExecuteReader();
                if (ir.Read())
                {
                    var existing = new SupplierRecord(
                        ir.GetString(0),
                        ir.GetString(1),
                        ir.GetString(2),
                        ir.IsDBNull(3) ? null : ir.GetString(3),
                        ir.IsDBNull(4) ? null : ir.GetString(4),
                        ir.IsDBNull(5) ? null : ir.GetString(5),
                        ir.GetInt64(6) == 1,
                        ir.GetString(7),
                        ir.GetString(8));
                    if (string.Equals(existing.Code, code, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.Name, name, StringComparison.Ordinal) &&
                        string.Equals(existing.Gstin, NullIfEmpty(input.Gstin), StringComparison.Ordinal) &&
                        string.Equals(existing.Phone, NullIfEmpty(input.Phone), StringComparison.Ordinal) &&
                        string.Equals(existing.City, NullIfEmpty(input.City), StringComparison.Ordinal) &&
                        existing.IsActive == input.IsActive)
                    {
                        return existing;
                    }
                    throw new InvalidOperationException("CONFLICT_REQUEST_ID:Supplier request ID was already used with different details.");
                }
            }

            var now = DateTimeOffset.UtcNow.ToString("O");
            var isCreateRow = string.IsNullOrWhiteSpace(input.Id);
            var id = isCreateRow ? "sup-" + Guid.NewGuid().ToString("N")[..12] : input.Id!.Trim();
            string createdAt;

            if (isCreateRow)
            {
                createdAt = now;
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = hasIdemCol
                    ? """
                      INSERT INTO suppliers (id, code, name, gstin, phone, city, is_active, created_at, updated_at, idempotency_key)
                      VALUES ($id, $code, $name, $gstin, $phone, $city, $active, $created, $updated, $idemKey);
                      """
                    : """
                      INSERT INTO suppliers (id, code, name, gstin, phone, city, is_active, created_at, updated_at)
                      VALUES ($id, $code, $name, $gstin, $phone, $city, $active, $created, $updated);
                      """;
                BindSupplier(ins, id, code, name, input, createdAt, now);
                if (hasIdemCol)
                    ins.Parameters.AddWithValue("$idemKey", (object?)idempotencyKey ?? DBNull.Value);
                try
                {
                    ins.ExecuteNonQuery();
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
                {
                    throw new InvalidOperationException("DUPLICATE_SUPPLIER_CODE");
                }
            }
            else
            {
                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT created_at FROM suppliers WHERE id = $id;";
                get.Parameters.AddWithValue("$id", id);
                createdAt = get.ExecuteScalar() as string
                    ?? throw new InvalidOperationException("SUPPLIER_NOT_FOUND");

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText =
                    """
                    UPDATE suppliers SET
                      code = $code, name = $name, gstin = $gstin, phone = $phone,
                      city = $city, is_active = $active, updated_at = $updated
                    WHERE id = $id;
                    """;
                BindSupplier(upd, id, code, name, input, createdAt, now);
                try
                {
                    upd.ExecuteNonQuery();
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
                {
                    throw new InvalidOperationException("DUPLICATE_SUPPLIER_CODE");
                }
            }

            return new SupplierRecord(
                id,
                code,
                name,
                NullIfEmpty(input.Gstin),
                NullIfEmpty(input.Phone),
                NullIfEmpty(input.City),
                input.IsActive,
                createdAt,
                now);
        });
    }

    public IReadOnlyList<SupplierRecord> ListSuppliers() =>
        _db.Read(conn =>
        {
            var list = new List<SupplierRecord>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, code, name, gstin, phone, city, is_active, created_at, updated_at
                FROM suppliers
                ORDER BY name COLLATE NOCASE;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(ReadSupplier(r));
            }
            return list;
        });

    public SupplierRecord? GetSupplier(string id) =>
        _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, code, name, gstin, phone, city, is_active, created_at, updated_at
                FROM suppliers
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadSupplier(r) : null;
        });

    public PurchaseReceiptRecord SaveDraft(
        PurchaseDraftInput input,
        AuthenticatedActor? actor = null,
        bool requireVersionOnUpdate = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateDraftInput(input);

        var idempotencyKey = string.IsNullOrWhiteSpace(input.IdempotencyKey)
            ? null
            : input.IdempotencyKey.Trim();

        return _db.Write((conn, tx) =>
        {
            var hasVersionCol = HasColumn(conn, "purchases", "version", tx);
            var hasIdemCol = HasColumn(conn, "purchases", "idempotency_key", tx);
            var supplierId = input.SupplierId.Trim();
            var supplierName = ReadSupplierName(conn, tx, supplierId)
                ?? throw new InvalidOperationException("SUPPLIER_NOT_FOUND");

            var snapshots = ResolveProductSnapshots(conn, tx, input.Items);
            var (subtotalPaise, discountPaise, taxTotalPaise, grandTotalPaise, lineComputed) =
                ComputeTotalsPaise(input.Items, input.DiscountPaise, input.TaxMode);

            var now = DateTimeOffset.UtcNow.ToString("O");
            var isCreate = string.IsNullOrWhiteSpace(input.Id);
            string id;
            string receiptNumber;
            string createdAt;

            if (isCreate)
            {
                if (idempotencyKey is not null && hasIdemCol)
                {
                    using var idemCmd = conn.CreateCommand();
                    idemCmd.Transaction = tx;
                    idemCmd.CommandText = "SELECT id FROM purchases WHERE idempotency_key = $key LIMIT 1;";
                    idemCmd.Parameters.AddWithValue("$key", idempotencyKey);
                    var existingId = idemCmd.ExecuteScalar() as string;
                    if (existingId is not null)
                    {
                        var existing = ReadReceipt(conn, tx, existingId)!;
                        if (MatchesDraftPayload(existing, supplierId, input))
                            return existing;
                        throw new InvalidOperationException(
                            "CONFLICT_REQUEST_ID:Purchase draft request ID was already used with different details.");
                    }
                }

                id = "grn-" + Guid.NewGuid().ToString("N")[..12];
                receiptNumber = NextReceiptNumber(conn, tx);
                createdAt = now;

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = hasIdemCol
                    ? """
                      INSERT INTO purchases (
                        id, receipt_number, supplier_id, supplier_invoice_no,
                        invoice_date, received_date, purchase_order_ref, notes,
                        tax_mode, discount_paise, status,
                        subtotal_paise, tax_total_paise, grand_total_paise,
                        created_at, updated_at, cancelled_at, idempotency_key
                      ) VALUES (
                        $id, $num, $sup, $invNo,
                        $invDate, $recDate, $poRef, $notes,
                        $taxMode, $disc, 'draft',
                        $sub, $taxTot, $grand,
                        $created, $updated, NULL, $idemKey
                      );
                      """
                    : """
                      INSERT INTO purchases (
                        id, receipt_number, supplier_id, supplier_invoice_no,
                        invoice_date, received_date, purchase_order_ref, notes,
                        tax_mode, discount_paise, status,
                        subtotal_paise, tax_total_paise, grand_total_paise,
                        created_at, updated_at, cancelled_at
                      ) VALUES (
                        $id, $num, $sup, $invNo,
                        $invDate, $recDate, $poRef, $notes,
                        $taxMode, $disc, 'draft',
                        $sub, $taxTot, $grand,
                        $created, $updated, NULL
                      );
                      """;
                BindHeader(ins, id, receiptNumber, supplierId, input, discountPaise,
                    subtotalPaise, taxTotalPaise, grandTotalPaise, createdAt, now);
                if (hasIdemCol)
                    ins.Parameters.AddWithValue("$idemKey", (object?)idempotencyKey ?? DBNull.Value);
                ins.ExecuteNonQuery();
            }
            else
            {
                if (requireVersionOnUpdate && !input.ExpectedVersion.HasValue)
                    throw new InvalidOperationException("INVALID_VERSION:Expected draft version is required.");

                id = input.Id!.Trim();
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = hasVersionCol
                    ? "SELECT receipt_number, status, created_at, version FROM purchases WHERE id = $id;"
                    : "SELECT receipt_number, status, created_at FROM purchases WHERE id = $id;";
                check.Parameters.AddWithValue("$id", id);
                using var r = check.ExecuteReader();
                if (!r.Read())
                    throw new InvalidOperationException("RECEIPT_NOT_FOUND");

                receiptNumber = r.GetString(0);
                var status = r.GetString(1);
                createdAt = r.GetString(2);
                var currentVersion = hasVersionCol ? r.GetInt64(3) : 1L;
                if (!string.Equals(status, "draft", StringComparison.Ordinal))
                    throw new InvalidOperationException($"INVALID_STATUS:Cannot edit a {status} purchase receipt");
                if (input.ExpectedVersion.HasValue && input.ExpectedVersion.Value != currentVersion)
                    throw new InvalidOperationException($"CONFLICT_VERSION:Purchase draft {receiptNumber} was modified elsewhere (version {currentVersion}). Reload before saving.");

                r.Close();

                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = hasVersionCol
                    ? """
                      UPDATE purchases SET
                        supplier_id = $sup,
                        supplier_invoice_no = $invNo,
                        invoice_date = $invDate,
                        received_date = $recDate,
                        purchase_order_ref = $poRef,
                        notes = $notes,
                        tax_mode = $taxMode,
                        discount_paise = $disc,
                        subtotal_paise = $sub,
                        tax_total_paise = $taxTot,
                        grand_total_paise = $grand,
                        updated_at = $updated,
                        version = version + 1
                      WHERE id = $id AND status = 'draft' AND version = $ver;
                      """
                    : """
                      UPDATE purchases SET
                        supplier_id = $sup,
                        supplier_invoice_no = $invNo,
                        invoice_date = $invDate,
                        received_date = $recDate,
                        purchase_order_ref = $poRef,
                        notes = $notes,
                        tax_mode = $taxMode,
                        discount_paise = $disc,
                        subtotal_paise = $sub,
                        tax_total_paise = $taxTot,
                        grand_total_paise = $grand,
                        updated_at = $updated
                      WHERE id = $id;
                      """;
                BindHeader(upd, id, receiptNumber, supplierId, input, discountPaise,
                    subtotalPaise, taxTotalPaise, grandTotalPaise, createdAt, now);
                if (hasVersionCol)
                    upd.Parameters.AddWithValue("$ver", currentVersion);
                if (upd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException($"CONFLICT_VERSION:Purchase draft {receiptNumber} changed concurrently.");

                using var delLines = conn.CreateCommand();
                delLines.Transaction = tx;
                delLines.CommandText = "DELETE FROM purchase_lines WHERE purchase_id = $pid;";
                delLines.Parameters.AddWithValue("$pid", id);
                delLines.ExecuteNonQuery();
            }

            var lineRecords = new List<PurchaseLineRecord>(input.Items.Count);
            for (var i = 0; i < input.Items.Count; i++)
            {
                var lineInput = input.Items[i];
                var snap = snapshots[i];
                var (taxPaise, totalPaise) = lineComputed[i];
                var lineId = $"{id}-line-{i + 1}";
                var batch = lineInput.BatchNumber?.Trim() ?? string.Empty;
                var expiry = lineInput.ExpiryDate?.Trim() ?? string.Empty;

                using var insLine = conn.CreateCommand();
                insLine.Transaction = tx;
                insLine.CommandText =
                    """
                    INSERT INTO purchase_lines (
                      id, purchase_id, line_index, product_id, product_name, sku, unit,
                      ordered_qty_micros, received_qty_micros, unit_cost_paise, tax_rate_bps,
                      batch_number, expiry_date, tax_amount_paise, line_total_paise
                    ) VALUES (
                      $id, $pid, $idx, $prodId, $prodName, $sku, $unit,
                      $ord, $rec, $cost, $rate,
                      $batch, $exp, $tax, $tot
                    );
                    """;
                insLine.Parameters.AddWithValue("$id", lineId);
                insLine.Parameters.AddWithValue("$pid", id);
                insLine.Parameters.AddWithValue("$idx", i);
                insLine.Parameters.AddWithValue("$prodId", snap.Id);
                insLine.Parameters.AddWithValue("$prodName", snap.Name);
                insLine.Parameters.AddWithValue("$sku", snap.Sku);
                insLine.Parameters.AddWithValue("$unit", snap.Unit);
                insLine.Parameters.AddWithValue("$ord", lineInput.OrderedQtyMicros);
                insLine.Parameters.AddWithValue("$rec", lineInput.ReceivedQtyMicros);
                insLine.Parameters.AddWithValue("$cost", lineInput.UnitCostPaise);
                insLine.Parameters.AddWithValue("$rate", lineInput.TaxRateScaled);
                insLine.Parameters.AddWithValue("$batch", batch);
                insLine.Parameters.AddWithValue("$exp", expiry);
                insLine.Parameters.AddWithValue("$tax", taxPaise);
                insLine.Parameters.AddWithValue("$tot", totalPaise);
                insLine.ExecuteNonQuery();

                lineRecords.Add(new PurchaseLineRecord(
                    lineId,
                    i,
                    snap.Id,
                    snap.Name,
                    snap.Sku,
                    snap.Unit,
                    lineInput.OrderedQtyMicros,
                    lineInput.ReceivedQtyMicros,
                    lineInput.UnitCostPaise,
                    lineInput.TaxRateScaled,
                    batch,
                    expiry,
                    taxPaise,
                    totalPaise));
            }

            AuthStore.StampRowAttribution(conn, tx, "purchases", id, actor);

            return new PurchaseReceiptRecord(
                id,
                receiptNumber,
                supplierId,
                supplierName,
                input.SupplierInvoiceNo.Trim(),
                input.InvoiceDate,
                input.ReceivedDate,
                input.PurchaseOrderRef.Trim(),
                input.Notes.Trim(),
                input.TaxMode,
                discountPaise,
                "draft",
                lineRecords,
                subtotalPaise,
                taxTotalPaise,
                grandTotalPaise,
                createdAt,
                now,
                null);
        });
    }

    public PurchaseReceiptRecord CancelDraft(
        string id,
        AuthenticatedActor? actor = null,
        long? expectedVersion = null,
        bool requireVersion = false)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("RECEIPT_NOT_FOUND");

        if (expectedVersion.HasValue && expectedVersion.Value < 1)
            throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

        return _db.Write((conn, tx) =>
        {
            var hasVersionCol = HasColumn(conn, "purchases", "version", tx);
            if (requireVersion && hasVersionCol && !expectedVersion.HasValue)
                throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText = hasVersionCol
                ? "SELECT status, version FROM purchases WHERE id = $id;"
                : "SELECT status, 1 FROM purchases WHERE id = $id;";
            check.Parameters.AddWithValue("$id", id.Trim());
            string status;
            long currentVersion;
            using (var r = check.ExecuteReader())
            {
                if (!r.Read())
                    throw new InvalidOperationException("RECEIPT_NOT_FOUND");
                status = r.GetString(0);
                currentVersion = r.GetInt64(1);
            }

            if (!string.Equals(status, "draft", StringComparison.Ordinal))
                throw new InvalidOperationException($"INVALID_STATUS:Only draft receipts can be cancelled (current status: {status})");

            if (hasVersionCol && expectedVersion.HasValue && currentVersion != expectedVersion.Value)
            {
                throw new InvalidOperationException(
                    $"CONFLICT_VERSION:Purchase receipt {id.Trim()} was modified elsewhere (version {currentVersion}).");
            }

            var now = DateTimeOffset.UtcNow.ToString("O");
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = hasVersionCol
                ? """
                  UPDATE purchases
                  SET status = 'cancelled', cancelled_at = $now, updated_at = $now, version = version + 1
                  WHERE id = $id AND version = $ver;
                  """
                : """
                  UPDATE purchases
                  SET status = 'cancelled', cancelled_at = $now, updated_at = $now
                  WHERE id = $id;
                  """;
            upd.Parameters.AddWithValue("$now", now);
            upd.Parameters.AddWithValue("$id", id.Trim());
            if (hasVersionCol)
                upd.Parameters.AddWithValue("$ver", currentVersion);
            if (upd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException($"CONFLICT_VERSION:Purchase receipt {id.Trim()} changed concurrently.");

            AuthStore.StampRowAttribution(conn, tx, "purchases", id.Trim(), actor);

            return ReadReceipt(conn, tx, id.Trim())!;
        });
    }

    /// <summary>
    /// Atomically validates and confirms a draft purchase receipt: marks status as
    /// 'received', appends 'inbound' stock_movements per line, and updates
    /// stock_balances quantity and weighted-average cost in one transaction.
    /// </summary>
    public PurchaseReceiptRecord Confirm(
        string id,
        AuthenticatedActor? actor = null,
        long? expectedVersion = null,
        bool requireVersion = false)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("RECEIPT_NOT_FOUND");
        if (requireVersion && !expectedVersion.HasValue)
            throw new InvalidOperationException("INVALID_VERSION:Expected receipt version is required.");

        var receiptId = id.Trim();
        return _db.Write((conn, tx) =>
        {
            var hasVersionCol = HasColumn(conn, "purchases", "version", tx);
            var receipt = ReadReceipt(conn, tx, receiptId)
                ?? throw new InvalidOperationException("RECEIPT_NOT_FOUND");

            if (!string.Equals(receipt.Status, "draft", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"INVALID_STATUS:Only draft receipts can be confirmed (current status: {receipt.Status})");
            if (expectedVersion.HasValue && receipt.Version != expectedVersion.Value)
                throw new InvalidOperationException(
                    $"CONFLICT_VERSION:Purchase receipt {receipt.ReceiptNumber} was modified elsewhere (version {receipt.Version}). Reload before confirming.");

            ValidateConfirmation(conn, tx, receipt);

            var now = DateTimeOffset.UtcNow.ToString("O");
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = hasVersionCol
                    ? """
                      UPDATE purchases
                      SET status = 'received', confirmed_at = $now, updated_at = $now, version = version + 1
                      WHERE id = $id AND status = 'draft' AND version = $ver;
                      """
                    : """
                      UPDATE purchases
                      SET status = 'received', confirmed_at = $now, updated_at = $now
                      WHERE id = $id AND status = 'draft';
                      """;
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", receiptId);
                if (hasVersionCol)
                    upd.Parameters.AddWithValue("$ver", receipt.Version);
                var updatedRows = upd.ExecuteNonQuery();
                if (updatedRows != 1)
                    throw new InvalidOperationException("CONFLICT_VERSION:Receipt status or version changed concurrently");
            }

            foreach (var line in receipt.Items)
            {
                var movementId = "mov-" + Guid.NewGuid().ToString("N")[..12];
                using (var insMov = conn.CreateCommand())
                {
                    insMov.Transaction = tx;
                    insMov.CommandText =
                        """
                        INSERT INTO stock_movements (
                          id, movement_type, product_id, product_name, sku, unit,
                          signed_qty_micros, batch_number, expiry_date,
                          unit_cost_paise, total_value_paise,
                          source_type, source_document_id, source_line_id,
                          reason, created_at
                        ) VALUES (
                          $id, 'inbound', $prodId, $prodName, $sku, $unit,
                          $qty, $batch, $exp,
                          $unitCost, $val,
                          'purchase_receipt', $docId, $lineId,
                          $reason, $created
                        );
                        """;
                    insMov.Parameters.AddWithValue("$id", movementId);
                    insMov.Parameters.AddWithValue("$prodId", line.ProductId);
                    insMov.Parameters.AddWithValue("$prodName", line.ProductName);
                    insMov.Parameters.AddWithValue("$sku", line.Sku);
                    insMov.Parameters.AddWithValue("$unit", line.Unit);
                    insMov.Parameters.AddWithValue("$qty", line.ReceivedQtyMicros);
                    insMov.Parameters.AddWithValue("$batch", line.BatchNumber);
                    insMov.Parameters.AddWithValue("$exp", line.ExpiryDate);
                    insMov.Parameters.AddWithValue("$unitCost", line.UnitCostPaise);
                    insMov.Parameters.AddWithValue("$val", line.LineTotalPaise);
                    insMov.Parameters.AddWithValue("$docId", receipt.Id);
                    insMov.Parameters.AddWithValue("$lineId", line.Id);
                    insMov.Parameters.AddWithValue("$reason", $"Goods receipt {receipt.ReceiptNumber}");
                    insMov.Parameters.AddWithValue("$created", now);
                    insMov.ExecuteNonQuery();
                }

                UpsertStockBalance(
                    conn,
                    tx,
                    line.ProductId,
                    line.BatchNumber,
                    line.ExpiryDate,
                    line.ReceivedQtyMicros,
                    line.UnitCostPaise,
                    now);
            }

            AuthStore.StampRowAttribution(conn, tx, "purchases", receiptId, actor);
            AuthStore.StampStockMovementsByDocument(conn, tx, "purchase_receipt", receipt.Id, actor);

            return ReadReceipt(conn, tx, receiptId)!;
        });
    }

    public PurchaseReturnContextRecord? GetPurchaseReturnContext(string receiptIdOrNumber)
    {
        if (string.IsNullOrWhiteSpace(receiptIdOrNumber)) return null;
        var key = receiptIdOrNumber.Trim();
        return _db.Read(conn => ReadPurchaseReturnContext(conn, null, key));
    }

    /// <summary>
    /// Atomically posts a partial or full supplier return against a received purchase:
    /// validates cumulative line limits, reverses the exact purchase lot, uses the
    /// original unit cost snapshot, writes append-only ledger movements, and preserves
    /// idempotency through the request key.
    /// </summary>
    public PostPurchaseReturnResult PostPurchaseReturn(
        PostPurchaseReturnInput input,
        AuthenticatedActor? actor = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        var idempotencyKey = input.IdempotencyKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(idempotencyKey))
            throw new InvalidOperationException("INVALID_REQUEST_ID:Return request ID is required");

        var receiptKey = input.ReceiptId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(receiptKey))
            throw new InvalidOperationException("RECEIPT_NOT_FOUND");

        var reason = input.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(reason))
            throw new InvalidOperationException("INVALID_REASON:Return reason is required");

        if (input.Lines is null || input.Lines.Count == 0)
            throw new InvalidOperationException("EMPTY_RETURN_LINES:Select at least one item to return");

        var normalizedLines = new List<PurchaseReturnLineInput>(input.Lines.Count);
        var quantitiesByLine = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            var lineId = line.PurchaseLineId?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(lineId))
                throw new InvalidOperationException($"INVALID_LINE:Line {i + 1}: purchase line ID is required");
            if (line.QuantityMicros <= 0)
                throw new InvalidOperationException($"INVALID_QUANTITY:Line {i + 1}: return quantity must be greater than 0");
            quantitiesByLine[lineId] = checked(quantitiesByLine.GetValueOrDefault(lineId) + line.QuantityMicros);
        }
        foreach (var pair in quantitiesByLine)
        {
            normalizedLines.Add(new PurchaseReturnLineInput(pair.Key, pair.Value));
        }

        return _db.Write((conn, tx) =>
        {
            var existing = ReadPurchaseReturnByIdempotencyKey(conn, tx, idempotencyKey);
            if (existing is not null)
            {
                if (!string.Equals(existing.PurchaseId, receiptKey, StringComparison.Ordinal) &&
                    !string.Equals(existing.ReceiptNumber, receiptKey, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "CONFLICT_REQUEST_ID:Return request ID was already used for a different purchase return.");
                }
                if (!MatchesPurchaseReturnPayload(existing, reason, normalizedLines))
                {
                    throw new InvalidOperationException(
                        "CONFLICT_REQUEST_ID:Return request ID was already used with different return details.");
                }
                return new PostPurchaseReturnResult(existing, AlreadyCommitted: true);
            }

            var context = ReadPurchaseReturnContext(conn, tx, receiptKey)
                ?? throw new InvalidOperationException("RECEIPT_NOT_FOUND");
            if (!string.Equals(context.Receipt.Status, "received", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"INVALID_STATUS:Purchase returns require a received receipt (current status: {context.Receipt.Status})");

            var stateByLineId = context.LineStates.ToDictionary(s => s.Line.Id, StringComparer.Ordinal);
            var runningReturned = context.LineStates.ToDictionary(
                s => s.Line.Id,
                s => s.ReturnedQtyMicros,
                StringComparer.Ordinal);

            var now = DateTimeOffset.UtcNow.ToString("O");
            var returnId = "pret-" + Guid.NewGuid().ToString("N")[..12];
            var returnNumber = NextPurchaseReturnNumber(conn, tx);

            var pending = new List<(PurchaseLineRecord Line, long Qty)>(normalizedLines.Count);
            long totalQuantity = 0;
            long totalValue = 0;

            foreach (var req in normalizedLines)
            {
                if (!stateByLineId.TryGetValue(req.PurchaseLineId, out var state))
                {
                    throw new InvalidOperationException(
                        $"INVALID_LINE:Purchase line '{req.PurchaseLineId}' does not belong to receipt {context.Receipt.ReceiptNumber}");
                }

                var line = state.Line;
                var remaining = checked(line.ReceivedQtyMicros - runningReturned[line.Id]);
                if (req.QuantityMicros > remaining)
                {
                    throw new InvalidOperationException(
                        $"OVER_RETURN:{line.ProductName}: return quantity {FormatQtyDecimal(req.QuantityMicros)} {line.Unit} exceeds remaining returnable {FormatQtyDecimal(remaining)} {line.Unit}.");
                }

                var onHand = ReadBalance(conn, tx, line.ProductId, line.BatchNumber, line.ExpiryDate)
                    ?.QuantityMicros ?? 0L;
                if (onHand < req.QuantityMicros)
                {
                    throw new InvalidOperationException(
                        $"INSUFFICIENT_STOCK:{line.ProductName}: requested return {FormatQtyDecimal(req.QuantityMicros)} {line.Unit} exceeds on-hand lot quantity {FormatQtyDecimal(onHand)} {line.Unit}.");
                }

                var lineValue = RoundDivHalfAwayFromZero(
                    (BigInteger)req.QuantityMicros * line.UnitCostPaise,
                    QtyMicrosPerUnit);
                pending.Add((line, req.QuantityMicros));
                runningReturned[line.Id] = checked(runningReturned[line.Id] + req.QuantityMicros);
                totalQuantity = checked(totalQuantity + req.QuantityMicros);
                totalValue = checked(totalValue + lineValue);
            }

            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText =
                    """
                    INSERT INTO purchase_returns (
                      id, return_number, purchase_id, supplier_id, idempotency_key,
                      reason, total_quantity_micros, total_value_paise, created_at
                    ) VALUES (
                      $id, $number, $purchaseId, $supplierId, $idem,
                      $reason, $qty, $value, $created
                    );
                    """;
                ins.Parameters.AddWithValue("$id", returnId);
                ins.Parameters.AddWithValue("$number", returnNumber);
                ins.Parameters.AddWithValue("$purchaseId", context.Receipt.Id);
                ins.Parameters.AddWithValue("$supplierId", context.Receipt.SupplierId);
                ins.Parameters.AddWithValue("$idem", idempotencyKey);
                ins.Parameters.AddWithValue("$reason", reason);
                ins.Parameters.AddWithValue("$qty", totalQuantity);
                ins.Parameters.AddWithValue("$value", totalValue);
                ins.Parameters.AddWithValue("$created", now);
                ins.ExecuteNonQuery();
            }

            var lineRecords = new List<PurchaseReturnLineRecord>(pending.Count);
            var movementIds = new List<string>(pending.Count);
            for (var i = 0; i < pending.Count; i++)
            {
                var line = pending[i].Line;
                var qty = pending[i].Qty;
                var lineValue = RoundDivHalfAwayFromZero(
                    (BigInteger)qty * line.UnitCostPaise,
                    QtyMicrosPerUnit);
                var returnLineId = $"{returnId}-line-{i + 1}";

                using (var insLine = conn.CreateCommand())
                {
                    insLine.Transaction = tx;
                    insLine.CommandText =
                        """
                        INSERT INTO purchase_return_lines (
                          id, return_id, line_index, purchase_line_id, product_id,
                          product_name, sku, unit, quantity_micros, unit_cost_paise,
                          line_value_paise, batch_number, expiry_date
                        ) VALUES (
                          $id, $returnId, $index, $purchaseLineId, $productId,
                          $productName, $sku, $unit, $qty, $unitCost,
                          $value, $batch, $expiry
                        );
                        """;
                    insLine.Parameters.AddWithValue("$id", returnLineId);
                    insLine.Parameters.AddWithValue("$returnId", returnId);
                    insLine.Parameters.AddWithValue("$index", i);
                    insLine.Parameters.AddWithValue("$purchaseLineId", line.Id);
                    insLine.Parameters.AddWithValue("$productId", line.ProductId);
                    insLine.Parameters.AddWithValue("$productName", line.ProductName);
                    insLine.Parameters.AddWithValue("$sku", line.Sku);
                    insLine.Parameters.AddWithValue("$unit", line.Unit);
                    insLine.Parameters.AddWithValue("$qty", qty);
                    insLine.Parameters.AddWithValue("$unitCost", line.UnitCostPaise);
                    insLine.Parameters.AddWithValue("$value", lineValue);
                    insLine.Parameters.AddWithValue("$batch", line.BatchNumber);
                    insLine.Parameters.AddWithValue("$expiry", line.ExpiryDate);
                    insLine.ExecuteNonQuery();
                }

                var movementId = "mov-" + Guid.NewGuid().ToString("N")[..12];
                using (var insMov = conn.CreateCommand())
                {
                    insMov.Transaction = tx;
                    insMov.CommandText =
                        """
                        INSERT INTO stock_movements (
                          id, movement_type, product_id, product_name, sku, unit,
                          signed_qty_micros, batch_number, expiry_date,
                          unit_cost_paise, total_value_paise,
                          source_type, source_document_id, source_line_id,
                          reason, created_at
                        ) VALUES (
                          $id, 'purchase-return', $productId, $productName, $sku, $unit,
                          $qty, $batch, $expiry,
                          $unitCost, $value,
                          'purchase_return', $documentId, $lineId,
                          $reason, $created
                        );
                        """;
                    insMov.Parameters.AddWithValue("$id", movementId);
                    insMov.Parameters.AddWithValue("$productId", line.ProductId);
                    insMov.Parameters.AddWithValue("$productName", line.ProductName);
                    insMov.Parameters.AddWithValue("$sku", line.Sku);
                    insMov.Parameters.AddWithValue("$unit", line.Unit);
                    insMov.Parameters.AddWithValue("$qty", -qty);
                    insMov.Parameters.AddWithValue("$batch", line.BatchNumber);
                    insMov.Parameters.AddWithValue("$expiry", line.ExpiryDate);
                    insMov.Parameters.AddWithValue("$unitCost", line.UnitCostPaise);
                    insMov.Parameters.AddWithValue("$value", -lineValue);
                    insMov.Parameters.AddWithValue("$documentId", returnId);
                    insMov.Parameters.AddWithValue("$lineId", returnLineId);
                    insMov.Parameters.AddWithValue("$reason", reason);
                    insMov.Parameters.AddWithValue("$created", now);
                    insMov.ExecuteNonQuery();
                }

                var balance = ReadBalance(conn, tx, line.ProductId, line.BatchNumber, line.ExpiryDate)!;
                var newQty = checked(balance.QuantityMicros - qty);
                using (var upd = conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText =
                        """
                        UPDATE stock_balances
                        SET quantity_micros = $qty, updated_at = $now
                        WHERE product_id = $productId
                          AND batch_number = $batch
                          AND expiry_date = $expiry
                          AND quantity_micros = $oldQty;
                        """;
                    upd.Parameters.AddWithValue("$qty", newQty);
                    upd.Parameters.AddWithValue("$now", now);
                    upd.Parameters.AddWithValue("$productId", line.ProductId);
                    upd.Parameters.AddWithValue("$batch", line.BatchNumber);
                    upd.Parameters.AddWithValue("$expiry", line.ExpiryDate);
                    upd.Parameters.AddWithValue("$oldQty", balance.QuantityMicros);
                    if (upd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException(
                            $"INSUFFICIENT_STOCK:Concurrent stock update changed lot for {line.ProductName}");
                }

                movementIds.Add(movementId);
                lineRecords.Add(new PurchaseReturnLineRecord(
                    returnLineId,
                    i,
                    line.Id,
                    line.ProductId,
                    line.ProductName,
                    line.Sku,
                    line.Unit,
                    qty,
                    line.UnitCostPaise,
                    lineValue,
                    line.BatchNumber,
                    line.ExpiryDate));
            }

            AuthStore.StampRowAttribution(conn, tx, "purchase_returns", returnId, actor);
            foreach (var movementId in movementIds)
                AuthStore.StampRowAttribution(conn, tx, "stock_movements", movementId, actor);

            var committed = ReadPurchaseReturnById(conn, tx, returnId)!;
            return new PostPurchaseReturnResult(committed, AlreadyCommitted: false);
        });
    }

    /// <summary>
    /// Atomically posts an explicit 'opening' ledger movement and updates
    /// stock_balances weighted-average cost in one transaction. Retries with
    /// the same RequestId and matching payload return the original posted
    /// movement idempotently; reusing a RequestId with different payload throws
    /// a conflict error.
    /// </summary>
    public OpeningStockResult PostOpeningStock(OpeningStockInput input, AuthenticatedActor? actor = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        var requestId = input.RequestId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(requestId))
            throw new InvalidOperationException("INVALID_REQUEST_ID:Request ID is required");

        var productId = input.ProductId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(productId))
            throw new InvalidOperationException("INVALID_PRODUCT:Product ID is required");

        if (input.QuantityMicros <= 0)
            throw new InvalidOperationException("INVALID_QUANTITY:Opening quantity must be greater than 0");

        if (input.UnitCostPaise < 0)
            throw new InvalidOperationException("INVALID_COST:Opening unit cost cannot be negative");

        var reason = input.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(reason))
            throw new InvalidOperationException("INVALID_REASON:Reason is required");

        var sourceDocumentId = string.IsNullOrWhiteSpace(input.SourceDocumentId)
            ? requestId
            : input.SourceDocumentId.Trim();

        return _db.Write((conn, tx) =>
        {
            var existingMovement = ReadMovementBySource(conn, tx, "opening", "opening_stock", requestId);
            if (existingMovement is not null &&
                !string.Equals(existingMovement.ProductId, productId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"CONFLICT_REQUEST_ID:Request ID '{requestId}' was already posted with different opening stock data");
            }

            var product = ReadProductOpeningMetadata(conn, tx, productId);

            var rawBatch = input.BatchNumber?.Trim() ?? string.Empty;
            var batchNumber = product.BatchTracking ? rawBatch : string.Empty;
            var expiryDate = input.ExpiryDate?.Trim() ?? string.Empty;

            if (existingMovement is not null)
            {
                if (!MatchesOpeningPayload(
                        existingMovement,
                        product.Id,
                        input.QuantityMicros,
                        input.UnitCostPaise,
                        batchNumber,
                        expiryDate,
                        reason,
                        sourceDocumentId))
                {
                    throw new InvalidOperationException(
                        $"CONFLICT_REQUEST_ID:Request ID '{requestId}' was already posted with different opening stock data");
                }

                var currentBalance = ReadBalance(
                    conn,
                    tx,
                    existingMovement.ProductId,
                    existingMovement.BatchNumber,
                    existingMovement.ExpiryDate)
                    ?? new StockBalanceRecord(
                        existingMovement.ProductId,
                        existingMovement.BatchNumber,
                        existingMovement.ExpiryDate,
                        0,
                        0,
                        existingMovement.CreatedAt);
                return new OpeningStockResult(existingMovement, currentBalance, AlreadyPosted: true);
            }

            if (product.BatchTracking && string.IsNullOrEmpty(batchNumber))
                throw new InvalidOperationException("INVALID_BATCH_NUMBER:Batch number is required for this product");

            if (product.ExpiryTracking && string.IsNullOrEmpty(expiryDate))
                throw new InvalidOperationException("INVALID_EXPIRY_DATE:Expiry date is required for this product");
            if (!string.IsNullOrEmpty(expiryDate) && !IsValidDate(expiryDate))
                throw new InvalidOperationException("INVALID_EXPIRY_DATE:Expiry date must be valid yyyy-MM-dd");

            var movementId = "mov-" + Guid.NewGuid().ToString("N")[..12];
            var totalValuePaise = RoundDivHalfAwayFromZero(
                (BigInteger)input.QuantityMicros * input.UnitCostPaise,
                QtyMicrosPerUnit);
            var now = DateTimeOffset.UtcNow.ToString("O");

            using (var insMov = conn.CreateCommand())
            {
                insMov.Transaction = tx;
                insMov.CommandText =
                    """
                    INSERT INTO stock_movements (
                      id, movement_type, product_id, product_name, sku, unit,
                      signed_qty_micros, batch_number, expiry_date,
                      unit_cost_paise, total_value_paise,
                      source_type, source_document_id, source_line_id,
                      reason, created_at
                    ) VALUES (
                      $id, 'opening', $prodId, $prodName, $sku, $unit,
                      $qty, $batch, $exp,
                      $unitCost, $val,
                      'opening_stock', $docId, $lineId,
                      $reason, $created
                    );
                    """;
                insMov.Parameters.AddWithValue("$id", movementId);
                insMov.Parameters.AddWithValue("$prodId", product.Id);
                insMov.Parameters.AddWithValue("$prodName", product.Name);
                insMov.Parameters.AddWithValue("$sku", product.Sku);
                insMov.Parameters.AddWithValue("$unit", product.Unit);
                insMov.Parameters.AddWithValue("$qty", input.QuantityMicros);
                insMov.Parameters.AddWithValue("$batch", batchNumber);
                insMov.Parameters.AddWithValue("$exp", expiryDate);
                insMov.Parameters.AddWithValue("$unitCost", input.UnitCostPaise);
                insMov.Parameters.AddWithValue("$val", totalValuePaise);
                insMov.Parameters.AddWithValue("$docId", sourceDocumentId);
                insMov.Parameters.AddWithValue("$lineId", requestId);
                insMov.Parameters.AddWithValue("$reason", reason);
                insMov.Parameters.AddWithValue("$created", now);
                insMov.ExecuteNonQuery();
            }

            var balance = UpsertStockBalance(
                conn,
                tx,
                product.Id,
                batchNumber,
                expiryDate,
                input.QuantityMicros,
                input.UnitCostPaise,
                now);

            AuthStore.StampRowAttribution(conn, tx, "stock_movements", movementId, actor);

            var movement = new StockMovementRecord(
                movementId,
                "opening",
                product.Id,
                product.Name,
                product.Sku,
                product.Unit,
                input.QuantityMicros,
                batchNumber,
                expiryDate,
                input.UnitCostPaise,
                totalValuePaise,
                "opening_stock",
                sourceDocumentId,
                requestId,
                reason,
                now);

            return new OpeningStockResult(movement, balance, AlreadyPosted: false);
        });
    }

    /// <summary>
    /// Atomically posts an append-only 'wastage' or 'adjustment' stock movement
    /// and updates stock_balances in one SQLite transaction. Blocks negative
    /// resulting lot balances and preserves idempotency by RequestId.
    /// </summary>
    public StockAdjustmentResult PostStockAdjustment(StockAdjustmentInput input, AuthenticatedActor? actor = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        var requestId = input.RequestId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(requestId))
            throw new InvalidOperationException("INVALID_REQUEST_ID:Request ID is required");

        var movementType = (input.MovementType ?? string.Empty).Trim().ToLowerInvariant();
        if (movementType is not ("wastage" or "adjustment"))
            throw new InvalidOperationException("INVALID_MOVEMENT_TYPE:Movement type must be wastage or adjustment");

        var productId = input.ProductId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(productId))
            throw new InvalidOperationException("INVALID_PRODUCT:Product ID is required");

        if (input.SignedQtyMicros == 0)
            throw new InvalidOperationException("INVALID_QUANTITY:Quantity cannot be 0");

        if (movementType == "wastage" && input.SignedQtyMicros > 0)
            throw new InvalidOperationException("INVALID_QUANTITY:Wastage quantity must be a deduction");

        if (input.UnitCostPaise < 0)
            throw new InvalidOperationException("INVALID_COST:Unit cost cannot be negative");

        var reason = input.Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(reason))
            throw new InvalidOperationException("INVALID_REASON:Reason is required");

        var sourceDocumentId = string.IsNullOrWhiteSpace(input.SourceDocumentId)
            ? requestId
            : input.SourceDocumentId.Trim();

        return _db.Write((conn, tx) =>
        {
            var existingMovement = ReadAdjustmentByRequestId(conn, tx, requestId);
            if (existingMovement is not null &&
                !string.Equals(existingMovement.ProductId, productId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"CONFLICT_REQUEST_ID:Request ID '{requestId}' was already posted with different stock adjustment data");
            }

            var product = ReadProductOpeningMetadata(conn, tx, productId);
            var rawBatch = input.BatchNumber?.Trim() ?? string.Empty;
            var batchNumber = product.BatchTracking ? rawBatch : string.Empty;
            var expiryDate = input.ExpiryDate?.Trim() ?? string.Empty;

            if (existingMovement is not null)
            {
                if (!MatchesAdjustmentPayload(
                        existingMovement,
                        movementType,
                        product.Id,
                        input.SignedQtyMicros,
                        input.UnitCostPaise,
                        batchNumber,
                        expiryDate,
                        reason,
                        sourceDocumentId))
                {
                    throw new InvalidOperationException(
                        $"CONFLICT_REQUEST_ID:Request ID '{requestId}' was already posted with different stock adjustment data");
                }

                var currentBalance = ReadBalance(
                    conn,
                    tx,
                    existingMovement.ProductId,
                    existingMovement.BatchNumber,
                    existingMovement.ExpiryDate)
                    ?? new StockBalanceRecord(
                        existingMovement.ProductId,
                        existingMovement.BatchNumber,
                        existingMovement.ExpiryDate,
                        0,
                        0,
                        existingMovement.CreatedAt);
                return new StockAdjustmentResult(existingMovement, currentBalance, AlreadyPosted: true);
            }

            if (product.BatchTracking && string.IsNullOrEmpty(batchNumber))
                throw new InvalidOperationException("INVALID_BATCH_NUMBER:Batch number is required for this product");

            if (product.ExpiryTracking && string.IsNullOrEmpty(expiryDate))
                throw new InvalidOperationException("INVALID_EXPIRY_DATE:Expiry date is required for this product");
            if (!string.IsNullOrEmpty(expiryDate) && !IsValidDate(expiryDate))
                throw new InvalidOperationException("INVALID_EXPIRY_DATE:Expiry date must be valid yyyy-MM-dd");

            var now = DateTimeOffset.UtcNow.ToString("O");
            var movementId = "mov-" + Guid.NewGuid().ToString("N")[..12];

            long effectiveUnitCostPaise;
            long totalValuePaise;
            StockBalanceRecord updatedBalance;

            if (input.SignedQtyMicros < 0)
            {
                var reductionMicros = -input.SignedQtyMicros;
                var existingLot = ReadBalance(conn, tx, product.Id, batchNumber, expiryDate);
                var availableMicros = existingLot?.QuantityMicros ?? 0L;
                if (existingLot is null || availableMicros < reductionMicros)
                {
                    throw new InvalidOperationException(
                        $"INSUFFICIENT_STOCK:Insufficient stock in selected lot for {product.Name}: " +
                        $"requested deduction {FormatQtyDecimal(reductionMicros)} {product.Unit}, " +
                        $"available {FormatQtyDecimal(availableMicros)} {product.Unit}.");
                }

                var newLotQty = checked(availableMicros - reductionMicros);
                effectiveUnitCostPaise = existingLot.AvgUnitCostPaise;
                totalValuePaise = -RoundDivHalfAwayFromZero(
                    (BigInteger)reductionMicros * effectiveUnitCostPaise,
                    QtyMicrosPerUnit);

                using var updBal = conn.CreateCommand();
                updBal.Transaction = tx;
                updBal.CommandText =
                    """
                    UPDATE stock_balances
                    SET quantity_micros = $newQty, updated_at = $now
                    WHERE product_id = $pid
                      AND batch_number = $batch
                      AND expiry_date = $exp
                      AND quantity_micros = $oldQty;
                    """;
                updBal.Parameters.AddWithValue("$newQty", newLotQty);
                updBal.Parameters.AddWithValue("$now", now);
                updBal.Parameters.AddWithValue("$pid", product.Id);
                updBal.Parameters.AddWithValue("$batch", batchNumber);
                updBal.Parameters.AddWithValue("$exp", expiryDate);
                updBal.Parameters.AddWithValue("$oldQty", availableMicros);
                if (updBal.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException($"INSUFFICIENT_STOCK:Concurrent stock update for {product.Name}.");

                updatedBalance = new StockBalanceRecord(
                    product.Id,
                    batchNumber,
                    expiryDate,
                    newLotQty,
                    existingLot.AvgUnitCostPaise,
                    now);
            }
            else
            {
                effectiveUnitCostPaise = input.UnitCostPaise;
                totalValuePaise = RoundDivHalfAwayFromZero(
                    (BigInteger)input.SignedQtyMicros * effectiveUnitCostPaise,
                    QtyMicrosPerUnit);
                updatedBalance = UpsertStockBalance(
                    conn,
                    tx,
                    product.Id,
                    batchNumber,
                    expiryDate,
                    input.SignedQtyMicros,
                    effectiveUnitCostPaise,
                    now);
            }

            using (var insMov = conn.CreateCommand())
            {
                insMov.Transaction = tx;
                insMov.CommandText =
                    """
                    INSERT INTO stock_movements (
                      id, movement_type, product_id, product_name, sku, unit,
                      signed_qty_micros, batch_number, expiry_date,
                      unit_cost_paise, total_value_paise,
                      source_type, source_document_id, source_line_id,
                      reason, created_at
                    ) VALUES (
                      $id, $mtype, $prodId, $prodName, $sku, $unit,
                      $qty, $batch, $exp,
                      $unitCost, $val,
                      'stock_adjustment', $docId, $lineId,
                      $reason, $created
                    );
                    """;
                insMov.Parameters.AddWithValue("$id", movementId);
                insMov.Parameters.AddWithValue("$mtype", movementType);
                insMov.Parameters.AddWithValue("$prodId", product.Id);
                insMov.Parameters.AddWithValue("$prodName", product.Name);
                insMov.Parameters.AddWithValue("$sku", product.Sku);
                insMov.Parameters.AddWithValue("$unit", product.Unit);
                insMov.Parameters.AddWithValue("$qty", input.SignedQtyMicros);
                insMov.Parameters.AddWithValue("$batch", batchNumber);
                insMov.Parameters.AddWithValue("$exp", expiryDate);
                insMov.Parameters.AddWithValue("$unitCost", effectiveUnitCostPaise);
                insMov.Parameters.AddWithValue("$val", totalValuePaise);
                insMov.Parameters.AddWithValue("$docId", sourceDocumentId);
                insMov.Parameters.AddWithValue("$lineId", requestId);
                insMov.Parameters.AddWithValue("$reason", reason);
                insMov.Parameters.AddWithValue("$created", now);
                insMov.ExecuteNonQuery();
            }

            var movement = new StockMovementRecord(
                movementId,
                movementType,
                product.Id,
                product.Name,
                product.Sku,
                product.Unit,
                input.SignedQtyMicros,
                batchNumber,
                expiryDate,
                effectiveUnitCostPaise,
                totalValuePaise,
                "stock_adjustment",
                sourceDocumentId,
                requestId,
                reason,
                now);

            AuthStore.StampRowAttribution(conn, tx, "stock_movements", movementId, actor);

            return new StockAdjustmentResult(movement, updatedBalance, AlreadyPosted: false);
        });
    }

    public IReadOnlyList<StockMovementRecord> ListMovements(
        string? productId = null,
        string? sourceDocumentId = null) =>
        _db.Read(conn =>
        {
            var conditions = new List<string>();
            using var cmd = conn.CreateCommand();
            if (!string.IsNullOrWhiteSpace(productId))
            {
                conditions.Add("product_id = $pid");
                cmd.Parameters.AddWithValue("$pid", productId.Trim());
            }
            if (!string.IsNullOrWhiteSpace(sourceDocumentId))
            {
                conditions.Add("source_document_id = $docId");
                cmd.Parameters.AddWithValue("$docId", sourceDocumentId.Trim());
            }

            var where = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
            cmd.CommandText =
                $"""
                SELECT
                  id, movement_type, product_id, product_name, sku, unit,
                  signed_qty_micros, batch_number, expiry_date,
                  unit_cost_paise, total_value_paise,
                  source_type, source_document_id, source_line_id,
                  reason, created_at
                FROM stock_movements
                {where}
                ORDER BY created_at ASC, rowid ASC;
                """;

            var list = new List<StockMovementRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new StockMovementRecord(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetInt64(6),
                    r.GetString(7),
                    r.GetString(8),
                    r.GetInt64(9),
                    r.GetInt64(10),
                    r.GetString(11),
                    r.GetString(12),
                    r.GetString(13),
                    r.GetString(14),
                    r.GetString(15)));
            }
            return list;
        });

    public IReadOnlyList<StockBalanceRecord> ListBalances(string? productId = null) =>
        _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            var where = string.Empty;
            if (!string.IsNullOrWhiteSpace(productId))
            {
                where = "WHERE product_id = $pid";
                cmd.Parameters.AddWithValue("$pid", productId.Trim());
            }

            cmd.CommandText =
                $"""
                SELECT product_id, batch_number, expiry_date, quantity_micros, avg_unit_cost_paise, updated_at
                FROM stock_balances
                {where}
                ORDER BY product_id ASC, batch_number ASC, expiry_date ASC;
                """;

            var list = new List<StockBalanceRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new StockBalanceRecord(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetInt64(3),
                    r.GetInt64(4),
                    r.GetString(5)));
            }
            return list;
        });

    public PurchaseReceiptRecord? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _db.Read(conn => ReadReceipt(conn, null, id.Trim()));
    }

    public IReadOnlyList<PurchaseReceiptRecord> List(PurchaseFilter? filter = null) =>
        _db.Read(conn =>
        {
            var conditions = new List<string>();
            using var cmd = conn.CreateCommand();

            if (!string.IsNullOrWhiteSpace(filter?.Status) &&
                !string.Equals(filter.Status, "all", StringComparison.OrdinalIgnoreCase))
            {
                conditions.Add("p.status = $status");
                cmd.Parameters.AddWithValue("$status", filter.Status.Trim());
            }

            if (!string.IsNullOrWhiteSpace(filter?.SupplierId))
            {
                conditions.Add("p.supplier_id = $sup");
                cmd.Parameters.AddWithValue("$sup", filter.SupplierId.Trim());
            }

            if (!string.IsNullOrWhiteSpace(filter?.DateFrom))
            {
                conditions.Add("p.received_date >= $from");
                cmd.Parameters.AddWithValue("$from", filter.DateFrom.Trim());
            }

            if (!string.IsNullOrWhiteSpace(filter?.DateTo))
            {
                conditions.Add("p.received_date <= $to");
                cmd.Parameters.AddWithValue("$to", filter.DateTo.Trim());
            }

            if (!string.IsNullOrWhiteSpace(filter?.Search))
            {
                conditions.Add(
                    "(p.receipt_number LIKE $q OR p.supplier_invoice_no LIKE $q OR s.name LIKE $q)");
                cmd.Parameters.AddWithValue("$q", $"%{filter.Search.Trim()}%");
            }

            var where = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
            cmd.CommandText =
                $"""
                SELECT p.id
                FROM purchases p
                JOIN suppliers s ON s.id = p.supplier_id
                {where}
                ORDER BY p.created_at DESC, p.receipt_number DESC;
                """;

            var ids = new List<string>();
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) ids.Add(r.GetString(0));
            }

            var results = new List<PurchaseReceiptRecord>(ids.Count);
            foreach (var id in ids)
            {
                var rec = ReadReceipt(conn, null, id);
                if (rec is not null) results.Add(rec);
            }
            return results;
        });

    private static void ValidateDraftInput(PurchaseDraftInput input)
    {
        if (string.IsNullOrWhiteSpace(input.SupplierId))
            throw new InvalidOperationException("INVALID_SUPPLIER:Select a supplier");

        if (!IsValidDate(input.InvoiceDate))
            throw new InvalidOperationException("INVALID_DATE:Invoice date is required");

        if (!IsValidDate(input.ReceivedDate))
            throw new InvalidOperationException("INVALID_DATE:Received date is required");

        if (input.TaxMode is not ("inclusive" or "exclusive"))
            throw new InvalidOperationException("INVALID_TAX_MODE:Tax mode must be inclusive or exclusive");

        if (input.DiscountPaise < 0)
            throw new InvalidOperationException("NEGATIVE_DISCOUNT:Discount cannot be negative");

        if (input.Items is null || input.Items.Count == 0)
            throw new InvalidOperationException("EMPTY_ITEMS:Add at least one product line");

        for (var i = 0; i < input.Items.Count; i++)
        {
            var line = input.Items[i];
            if (string.IsNullOrWhiteSpace(line.ProductId))
                throw new InvalidOperationException($"INVALID_PRODUCT:Line {i + 1} requires a product");
            if (line.OrderedQtyMicros < 0)
                throw new InvalidOperationException($"INVALID_QUANTITY:Line {i + 1} ordered quantity cannot be negative");
            if (line.ReceivedQtyMicros < 0)
                throw new InvalidOperationException($"INVALID_QUANTITY:Line {i + 1} received quantity cannot be negative");
            if (line.UnitCostPaise < 0)
                throw new InvalidOperationException($"INVALID_COST:Line {i + 1} unit cost cannot be negative");
            if (line.TaxRateScaled < 0 || line.TaxRateScaled > TaxRateScale)
                throw new InvalidOperationException($"INVALID_TAX_RATE:Line {i + 1} tax rate must be between 0% and 100%");
            if (!string.IsNullOrWhiteSpace(line.ExpiryDate) && !IsValidDate(line.ExpiryDate))
                throw new InvalidOperationException($"INVALID_EXPIRY_DATE:Line {i + 1} expiry date is invalid");
        }
    }

    private static void ValidateConfirmation(
        SqliteConnection conn,
        SqliteTransaction tx,
        PurchaseReceiptRecord receipt)
    {
        if (string.IsNullOrWhiteSpace(receipt.SupplierInvoiceNo))
            throw new InvalidOperationException("INVALID_INVOICE_NO:Supplier invoice number is required to confirm");

        if (!IsValidDate(receipt.InvoiceDate) || !IsValidDate(receipt.ReceivedDate))
            throw new InvalidOperationException("INVALID_DATE:Invoice and received dates are required");

        if (receipt.Items.Count == 0)
            throw new InvalidOperationException("EMPTY_ITEMS:Add at least one product line");

        if (receipt.DiscountPaise < 0)
            throw new InvalidOperationException("NEGATIVE_DISCOUNT:Discount cannot be negative");

        if (receipt.DiscountPaise > receipt.SubtotalPaise)
            throw new InvalidOperationException("INVALID_DISCOUNT:Discount cannot exceed receipt subtotal");

        for (var i = 0; i < receipt.Items.Count; i++)
        {
            var line = receipt.Items[i];
            if (line.ReceivedQtyMicros <= 0)
                throw new InvalidOperationException(
                    $"INVALID_QUANTITY:Line {i + 1}: received quantity must be greater than 0");

            var expiryTracking = ReadProductExpiryTracking(conn, tx, line.ProductId);
            if (expiryTracking && string.IsNullOrWhiteSpace(line.ExpiryDate))
                throw new InvalidOperationException(
                    $"INVALID_EXPIRY_DATE:Line {i + 1}: expiry date is required for this product");

            if (!string.IsNullOrWhiteSpace(line.ExpiryDate) && !IsValidDate(line.ExpiryDate))
                throw new InvalidOperationException(
                    $"INVALID_EXPIRY_DATE:Line {i + 1}: expiry date is invalid");
        }
    }

    private static bool ReadProductExpiryTracking(
        SqliteConnection conn,
        SqliteTransaction tx,
        string productId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT data FROM products WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", productId);
        var dataJson = cmd.ExecuteScalar() as string
            ?? throw new InvalidOperationException($"PRODUCT_NOT_FOUND:{productId}");

        try
        {
            if (JsonNode.Parse(dataJson) is JsonObject obj &&
                obj["expiryTracking"] is JsonValue val &&
                val.TryGetValue<bool>(out var tracked))
            {
                return tracked;
            }
        }
        catch
        {
            // Default to false when product JSON lacks expiryTracking.
        }
        return false;
    }

    private static bool MatchesOpeningPayload(
        StockMovementRecord existing,
        string productId,
        long quantityMicros,
        long unitCostPaise,
        string batchNumber,
        string expiryDate,
        string reason,
        string sourceDocumentId) =>
        string.Equals(existing.ProductId, productId, StringComparison.Ordinal) &&
        existing.SignedQtyMicros == quantityMicros &&
        existing.UnitCostPaise == unitCostPaise &&
        string.Equals(existing.BatchNumber, batchNumber, StringComparison.Ordinal) &&
        string.Equals(existing.ExpiryDate, expiryDate, StringComparison.Ordinal) &&
        string.Equals(existing.Reason, reason, StringComparison.Ordinal) &&
        string.Equals(existing.SourceDocumentId, sourceDocumentId, StringComparison.Ordinal);

    private static string FormatQtyDecimal(long micros) =>
        ((decimal)micros / QtyMicrosPerUnit).ToString("0.###", CultureInfo.InvariantCulture);

    private static StockMovementRecord? ReadAdjustmentByRequestId(
        SqliteConnection conn,
        SqliteTransaction tx,
        string requestId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT
              id, movement_type, product_id, product_name, sku, unit,
              signed_qty_micros, batch_number, expiry_date,
              unit_cost_paise, total_value_paise,
              source_type, source_document_id, source_line_id,
              reason, created_at
            FROM stock_movements
            WHERE source_type = 'stock_adjustment' AND source_line_id = $lineId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$lineId", requestId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new StockMovementRecord(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetInt64(6),
            r.GetString(7),
            r.GetString(8),
            r.GetInt64(9),
            r.GetInt64(10),
            r.GetString(11),
            r.GetString(12),
            r.GetString(13),
            r.GetString(14),
            r.GetString(15));
    }

    private static bool MatchesAdjustmentPayload(
        StockMovementRecord existing,
        string movementType,
        string productId,
        long signedQtyMicros,
        long unitCostPaise,
        string batchNumber,
        string expiryDate,
        string reason,
        string sourceDocumentId) =>
        string.Equals(existing.MovementType, movementType, StringComparison.Ordinal) &&
        string.Equals(existing.ProductId, productId, StringComparison.Ordinal) &&
        existing.SignedQtyMicros == signedQtyMicros &&
        (signedQtyMicros < 0 || existing.UnitCostPaise == unitCostPaise) &&
        string.Equals(existing.BatchNumber, batchNumber, StringComparison.Ordinal) &&
        string.Equals(existing.ExpiryDate, expiryDate, StringComparison.Ordinal) &&
        string.Equals(existing.Reason, reason, StringComparison.Ordinal) &&
        string.Equals(existing.SourceDocumentId, sourceDocumentId, StringComparison.Ordinal);

    private sealed record ProductOpeningMetadata(
        string Id,
        string Name,
        string Sku,
        string Unit,
        bool BatchTracking,
        bool ExpiryTracking);

    private static ProductOpeningMetadata ReadProductOpeningMetadata(
        SqliteConnection conn,
        SqliteTransaction tx,
        string productId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, name_en, sku, data FROM products WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", productId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            throw new InvalidOperationException($"PRODUCT_NOT_FOUND:{productId}");

        var id = r.GetString(0);
        var name = r.GetString(1);
        var sku = r.GetString(2);
        var dataJson = r.GetString(3);

        var unit = "kg";
        var batchTracking = false;
        var expiryTracking = false;
        try
        {
            if (JsonNode.Parse(dataJson) is JsonObject obj)
            {
                if (obj["unit"]?.GetValue<string>() is { Length: > 0 } u)
                    unit = u;
                if (obj["batchTracking"] is JsonValue bVal && bVal.TryGetValue<bool>(out var bt))
                    batchTracking = bt;
                if (obj["expiryTracking"] is JsonValue eVal && eVal.TryGetValue<bool>(out var et))
                    expiryTracking = et;
            }
        }
        catch
        {
            // Keep defaults when product JSON lacks optional fields.
        }

        return new ProductOpeningMetadata(id, name, sku, unit, batchTracking, expiryTracking);
    }

    private static StockMovementRecord? ReadMovementBySource(
        SqliteConnection conn,
        SqliteTransaction tx,
        string movementType,
        string sourceType,
        string sourceLineId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT
              id, movement_type, product_id, product_name, sku, unit,
              signed_qty_micros, batch_number, expiry_date,
              unit_cost_paise, total_value_paise,
              source_type, source_document_id, source_line_id,
              reason, created_at
            FROM stock_movements
            WHERE movement_type = $mtype AND source_type = $stype AND source_line_id = $lineId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$mtype", movementType);
        cmd.Parameters.AddWithValue("$stype", sourceType);
        cmd.Parameters.AddWithValue("$lineId", sourceLineId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new StockMovementRecord(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetInt64(6),
            r.GetString(7),
            r.GetString(8),
            r.GetInt64(9),
            r.GetInt64(10),
            r.GetString(11),
            r.GetString(12),
            r.GetString(13),
            r.GetString(14),
            r.GetString(15));
    }

    private static StockBalanceRecord? ReadBalance(
        SqliteConnection conn,
        SqliteTransaction tx,
        string productId,
        string batchNumber,
        string expiryDate)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT product_id, batch_number, expiry_date, quantity_micros, avg_unit_cost_paise, updated_at
            FROM stock_balances
            WHERE product_id = $pid AND batch_number = $batch AND expiry_date = $exp
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$pid", productId);
        cmd.Parameters.AddWithValue("$batch", batchNumber);
        cmd.Parameters.AddWithValue("$exp", expiryDate);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new StockBalanceRecord(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetInt64(3),
            r.GetInt64(4),
            r.GetString(5));
    }

    internal static StockBalanceRecord UpsertStockBalance(
        SqliteConnection conn,
        SqliteTransaction tx,
        string productId,
        string batchNumber,
        string expiryDate,
        long addedQtyMicros,
        long unitCostPaise,
        string now)
    {
        long oldQtyMicros = 0;
        long oldAvgCostPaise = 0;

        using (var get = conn.CreateCommand())
        {
            get.Transaction = tx;
            get.CommandText =
                """
                SELECT quantity_micros, avg_unit_cost_paise
                FROM stock_balances
                WHERE product_id = $pid AND batch_number = $batch AND expiry_date = $exp;
                """;
            get.Parameters.AddWithValue("$pid", productId);
            get.Parameters.AddWithValue("$batch", batchNumber);
            get.Parameters.AddWithValue("$exp", expiryDate);
            using var r = get.ExecuteReader();
            if (r.Read())
            {
                oldQtyMicros = r.GetInt64(0);
                oldAvgCostPaise = r.GetInt64(1);
            }
        }

        var newQtyMicros = checked(oldQtyMicros + addedQtyMicros);
        var weightedNumerator =
            (BigInteger)oldQtyMicros * oldAvgCostPaise +
            (BigInteger)addedQtyMicros * unitCostPaise;
        var newAvgCostPaise = newQtyMicros > 0
            ? RoundDivHalfAwayFromZero(weightedNumerator, newQtyMicros)
            : 0L;

        using var upsert = conn.CreateCommand();
        upsert.Transaction = tx;
        upsert.CommandText =
            """
            INSERT INTO stock_balances (
              product_id, batch_number, expiry_date,
              quantity_micros, avg_unit_cost_paise, updated_at
            ) VALUES (
              $pid, $batch, $exp,
              $qty, $avg, $now
            )
            ON CONFLICT(product_id, batch_number, expiry_date) DO UPDATE SET
              quantity_micros = $qty,
              avg_unit_cost_paise = $avg,
              updated_at = $now;
            """;
        upsert.Parameters.AddWithValue("$pid", productId);
        upsert.Parameters.AddWithValue("$batch", batchNumber);
        upsert.Parameters.AddWithValue("$exp", expiryDate);
        upsert.Parameters.AddWithValue("$qty", newQtyMicros);
        upsert.Parameters.AddWithValue("$avg", newAvgCostPaise);
        upsert.Parameters.AddWithValue("$now", now);
        upsert.ExecuteNonQuery();

        return new StockBalanceRecord(
            productId,
            batchNumber,
            expiryDate,
            newQtyMicros,
            newAvgCostPaise,
            now);
    }

    private static bool IsValidDate(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        DateOnly.TryParseExact(
            value.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _);

    private static string? ReadSupplierName(SqliteConnection conn, SqliteTransaction tx, string supplierId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT name FROM suppliers WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", supplierId);
        return cmd.ExecuteScalar() as string;
    }

    private sealed record ProductSnapshot(string Id, string Name, string Sku, string Unit);

    private static List<ProductSnapshot> ResolveProductSnapshots(
        SqliteConnection conn,
        SqliteTransaction tx,
        IReadOnlyList<PurchaseLineInput> items)
    {
        var result = new List<ProductSnapshot>(items.Count);
        foreach (var item in items)
        {
            var pid = item.ProductId.Trim();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id, name_en, sku, data FROM products WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", pid);
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                throw new InvalidOperationException($"PRODUCT_NOT_FOUND:{pid}");

            var id = r.GetString(0);
            var name = r.GetString(1);
            var sku = r.GetString(2);
            var dataJson = r.GetString(3);
            var unit = "kg";
            try
            {
                if (JsonNode.Parse(dataJson) is JsonObject obj &&
                    obj["unit"]?.GetValue<string>() is { Length: > 0 } u)
                {
                    unit = u;
                }
            }
            catch
            {
                // Keep default unit when product JSON lacks unit.
            }
            result.Add(new ProductSnapshot(id, name, sku, unit));
        }
        return result;
    }

    private static (
        long SubtotalPaise,
        long DiscountPaise,
        long TaxTotalPaise,
        long GrandTotalPaise,
        List<(long TaxPaise, long LineTotalPaise)> Lines)
        ComputeTotalsPaise(
            IReadOnlyList<PurchaseLineInput> items,
            long requestedDiscountPaise,
            string taxMode)
    {
        var grossList = new long[items.Count];
        long subtotalPaise = 0;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var gross = RoundDivHalfAwayFromZero(
                (BigInteger)item.ReceivedQtyMicros * item.UnitCostPaise,
                QtyMicrosPerUnit);
            grossList[i] = gross;
            subtotalPaise = checked(subtotalPaise + gross);
        }

        var discountPaise = Math.Min(Math.Max(requestedDiscountPaise, 0), subtotalPaise);
        var lineDiscounts = new long[items.Count];

        if (subtotalPaise > 0 && discountPaise > 0)
        {
            var remainders = new (int Index, BigInteger Rem)[items.Count];
            long allocated = 0;
            for (var i = 0; i < items.Count; i++)
            {
                var exact = (BigInteger)discountPaise * grossList[i];
                var share = (long)BigInteger.DivRem(exact, subtotalPaise, out var rem);
                lineDiscounts[i] = share;
                allocated += share;
                remainders[i] = (i, rem);
            }

            var leftover = discountPaise - allocated;
            Array.Sort(remainders, (a, b) =>
            {
                var cmp = b.Rem.CompareTo(a.Rem);
                return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
            });

            for (var i = 0; i < remainders.Length && leftover > 0; i++)
            {
                lineDiscounts[remainders[i].Index] += 1;
                leftover -= 1;
            }
        }

        long taxTotalPaise = 0;
        long grandTotalPaise = 0;
        var lineResults = new List<(long TaxPaise, long LineTotalPaise)>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            var basePaise = grossList[i] - lineDiscounts[i];
            var rateScaled = items[i].TaxRateScaled;
            var taxPaise = taxMode == "inclusive"
                ? RoundDivHalfAwayFromZero((BigInteger)basePaise * rateScaled, TaxRateScale + rateScaled)
                : RoundDivHalfAwayFromZero((BigInteger)basePaise * rateScaled, TaxRateScale);

            var lineTotalPaise = taxMode == "inclusive" ? basePaise : checked(basePaise + taxPaise);
            taxTotalPaise = checked(taxTotalPaise + taxPaise);
            grandTotalPaise = checked(grandTotalPaise + lineTotalPaise);
            lineResults.Add((taxPaise, lineTotalPaise));
        }

        return (subtotalPaise, discountPaise, taxTotalPaise, grandTotalPaise, lineResults);
    }

    private static string NextPurchaseReturnNumber(SqliteConnection conn, SqliteTransaction tx)
    {
        using var get = conn.CreateCommand();
        get.Transaction = tx;
        get.CommandText = "SELECT COUNT(*) FROM purchase_returns;";
        var count = Convert.ToInt64(get.ExecuteScalar(), CultureInfo.InvariantCulture);
        return $"PR-{count + 1:D4}";
    }

    private static string NextReceiptNumber(SqliteConnection conn, SqliteTransaction tx)
    {
        using var get = conn.CreateCommand();
        get.Transaction = tx;
        get.CommandText = "SELECT value FROM meta WHERE key = 'purchase_seq';";
        var raw = get.ExecuteScalar() as string;
        var current = raw is not null && int.TryParse(raw, out var n) ? n : 0;
        var next = current + 1;

        using var set = conn.CreateCommand();
        set.Transaction = tx;
        set.CommandText =
            "INSERT INTO meta (key, value) VALUES ('purchase_seq', $v) " +
            "ON CONFLICT(key) DO UPDATE SET value = $v;";
        set.Parameters.AddWithValue("$v", next.ToString(CultureInfo.InvariantCulture));
        set.ExecuteNonQuery();

        return $"GRN-{next:D4}";
    }

    private static PurchaseReturnContextRecord? ReadPurchaseReturnContext(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string receiptIdOrNumber)
    {
        using var receiptCmd = conn.CreateCommand();
        if (tx is not null) receiptCmd.Transaction = tx;
        receiptCmd.CommandText =
            """
            SELECT id FROM purchases
            WHERE id = $key OR receipt_number = $key
            LIMIT 1;
            """;
        receiptCmd.Parameters.AddWithValue("$key", receiptIdOrNumber);
        var receiptId = receiptCmd.ExecuteScalar() as string;
        if (receiptId is null) return null;

        var receipt = ReadReceipt(conn, tx, receiptId);
        if (receipt is null) return null;

        var returnedByLine = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var sumCmd = conn.CreateCommand())
        {
            if (tx is not null) sumCmd.Transaction = tx;
            sumCmd.CommandText =
                """
                SELECT prl.purchase_line_id, SUM(prl.quantity_micros)
                FROM purchase_return_lines prl
                JOIN purchase_returns pr ON pr.id = prl.return_id
                WHERE pr.purchase_id = $purchaseId
                GROUP BY prl.purchase_line_id;
                """;
            sumCmd.Parameters.AddWithValue("$purchaseId", receipt.Id);
            using var r = sumCmd.ExecuteReader();
            while (r.Read())
                returnedByLine[r.GetString(0)] = r.GetInt64(1);
        }

        var lineStates = new List<PurchaseReturnLineStateRecord>(receipt.Items.Count);
        foreach (var line in receipt.Items)
        {
            var returned = returnedByLine.GetValueOrDefault(line.Id);
            var onHand = ReadBalance(conn, tx!, line.ProductId, line.BatchNumber, line.ExpiryDate)?.QuantityMicros ?? 0L;
            var returnable = Math.Max(0L, line.ReceivedQtyMicros - returned);
            returnable = Math.Min(returnable, Math.Max(0L, onHand));
            lineStates.Add(new PurchaseReturnLineStateRecord(line, returned, onHand, returnable));
        }

        var returns = new List<PurchaseReturnRecord>();
        using (var returnCmd = conn.CreateCommand())
        {
            if (tx is not null) returnCmd.Transaction = tx;
            returnCmd.CommandText =
                "SELECT id FROM purchase_returns WHERE purchase_id = $purchaseId ORDER BY created_at DESC, rowid DESC;";
            returnCmd.Parameters.AddWithValue("$purchaseId", receipt.Id);
            var ids = new List<string>();
            using (var r = returnCmd.ExecuteReader())
            {
                while (r.Read()) ids.Add(r.GetString(0));
            }
            foreach (var id in ids)
            {
                var record = ReadPurchaseReturnById(conn, tx, id);
                if (record is not null) returns.Add(record);
            }
        }

        var totalReturnedQty = returns.Sum(r => r.TotalQuantityMicros);
        var totalReturnedValue = returns.Sum(r => r.TotalValuePaise);
        return new PurchaseReturnContextRecord(
            receipt,
            lineStates,
            returns,
            totalReturnedQty,
            totalReturnedValue);
    }

    private static PurchaseReturnRecord? ReadPurchaseReturnByIdempotencyKey(
        SqliteConnection conn,
        SqliteTransaction tx,
        string idempotencyKey)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM purchase_returns WHERE idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$key", idempotencyKey);
        var id = cmd.ExecuteScalar() as string;
        return id is null ? null : ReadPurchaseReturnById(conn, tx, id);
    }

    private static PurchaseReturnRecord? ReadPurchaseReturnById(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string returnId)
    {
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT
              pr.id, pr.return_number, pr.purchase_id, p.receipt_number,
              pr.supplier_id, s.name, pr.idempotency_key, pr.reason,
              pr.total_quantity_micros, pr.total_value_paise, pr.created_at
            FROM purchase_returns pr
            JOIN purchases p ON p.id = pr.purchase_id
            JOIN suppliers s ON s.id = pr.supplier_id
            WHERE pr.id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", returnId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        var id = r.GetString(0);
        var number = r.GetString(1);
        var purchaseId = r.GetString(2);
        var receiptNumber = r.GetString(3);
        var supplierId = r.GetString(4);
        var supplierName = r.GetString(5);
        var idem = r.GetString(6);
        var reason = r.GetString(7);
        var totalQty = r.GetInt64(8);
        var totalValue = r.GetInt64(9);
        var created = r.GetString(10);
        r.Close();

        var lines = new List<PurchaseReturnLineRecord>();
        using var lineCmd = conn.CreateCommand();
        if (tx is not null) lineCmd.Transaction = tx;
        lineCmd.CommandText =
            """
            SELECT id, line_index, purchase_line_id, product_id, product_name, sku, unit,
                   quantity_micros, unit_cost_paise, line_value_paise, batch_number, expiry_date
            FROM purchase_return_lines
            WHERE return_id = $returnId
            ORDER BY line_index ASC;
            """;
        lineCmd.Parameters.AddWithValue("$returnId", id);
        using var lr = lineCmd.ExecuteReader();
        while (lr.Read())
        {
            lines.Add(new PurchaseReturnLineRecord(
                lr.GetString(0), lr.GetInt32(1), lr.GetString(2), lr.GetString(3),
                lr.GetString(4), lr.GetString(5), lr.GetString(6), lr.GetInt64(7),
                lr.GetInt64(8), lr.GetInt64(9), lr.GetString(10), lr.GetString(11)));
        }
        lr.Close();

        var movementIds = new List<string>();
        using var movementCmd = conn.CreateCommand();
        if (tx is not null) movementCmd.Transaction = tx;
        movementCmd.CommandText =
            """
            SELECT id FROM stock_movements
            WHERE source_type = 'purchase_return' AND source_document_id = $returnId
            ORDER BY created_at ASC, rowid ASC;
            """;
        movementCmd.Parameters.AddWithValue("$returnId", id);
        using var mr = movementCmd.ExecuteReader();
        while (mr.Read()) movementIds.Add(mr.GetString(0));

        return new PurchaseReturnRecord(
            id, number, purchaseId, receiptNumber, supplierId, supplierName,
            idem, reason, totalQty, totalValue, created, lines, movementIds);
    }

    private static bool MatchesPurchaseReturnPayload(
        PurchaseReturnRecord existing,
        string reason,
        IReadOnlyList<PurchaseReturnLineInput> lines)
    {
        if (!string.Equals(existing.Reason, reason, StringComparison.Ordinal) ||
            existing.Lines.Count != lines.Count)
        {
            return false;
        }

        var quantities = lines
            .GroupBy(l => l.PurchaseLineId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityMicros), StringComparer.Ordinal);
        if (quantities.Count != existing.Lines.Count)
            return false;

        foreach (var line in existing.Lines)
        {
            if (!quantities.TryGetValue(line.PurchaseLineId, out var quantity) ||
                quantity != line.QuantityMicros)
                return false;
        }
        return true;
    }

    private static PurchaseReceiptRecord? ReadReceipt(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string id)
    {
        var hasVersionCol = HasColumn(conn, "purchases", "version", tx);
        var verCol = hasVersionCol ? ", p.version" : string.Empty;
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            $"""
            SELECT
              p.id, p.receipt_number, p.supplier_id, s.name, p.supplier_invoice_no,
              p.invoice_date, p.received_date, p.purchase_order_ref, p.notes,
              p.tax_mode, p.discount_paise, p.status,
              p.subtotal_paise, p.tax_total_paise, p.grand_total_paise,
              p.created_at, p.updated_at, p.cancelled_at, p.confirmed_at{verCol}
            FROM purchases p
            JOIN suppliers s ON s.id = p.supplier_id
            WHERE p.id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        var recId = r.GetString(0);
        var number = r.GetString(1);
        var supId = r.GetString(2);
        var supName = r.GetString(3);
        var invNo = r.GetString(4);
        var invDate = r.GetString(5);
        var recDate = r.GetString(6);
        var poRef = r.GetString(7);
        var notes = r.GetString(8);
        var taxMode = r.GetString(9);
        var disc = r.GetInt64(10);
        var status = r.GetString(11);
        var sub = r.GetInt64(12);
        var taxTot = r.GetInt64(13);
        var grand = r.GetInt64(14);
        var created = r.GetString(15);
        var updated = r.GetString(16);
        var cancelled = r.IsDBNull(17) ? null : r.GetString(17);
        var confirmed = r.IsDBNull(18) ? null : r.GetString(18);
        var version = hasVersionCol ? r.GetInt64(19) : 1L;
        r.Close();

        var lines = new List<PurchaseLineRecord>();
        using var lineCmd = conn.CreateCommand();
        if (tx is not null) lineCmd.Transaction = tx;
        lineCmd.CommandText =
            """
            SELECT
              id, line_index, product_id, product_name, sku, unit,
              ordered_qty_micros, received_qty_micros, unit_cost_paise, tax_rate_bps,
              batch_number, expiry_date, tax_amount_paise, line_total_paise
            FROM purchase_lines
            WHERE purchase_id = $pid
            ORDER BY line_index ASC;
            """;
        lineCmd.Parameters.AddWithValue("$pid", recId);
        using var lr = lineCmd.ExecuteReader();
        while (lr.Read())
        {
            lines.Add(new PurchaseLineRecord(
                lr.GetString(0),
                lr.GetInt32(1),
                lr.GetString(2),
                lr.GetString(3),
                lr.GetString(4),
                lr.GetString(5),
                lr.GetInt64(6),
                lr.GetInt64(7),
                lr.GetInt64(8),
                lr.GetInt64(9),
                lr.GetString(10),
                lr.GetString(11),
                lr.GetInt64(12),
                lr.GetInt64(13)));
        }

        return new PurchaseReceiptRecord(
            recId, number, supId, supName, invNo, invDate, recDate, poRef, notes,
            taxMode, disc, status, lines, sub, taxTot, grand, created, updated, cancelled, confirmed, version);
    }

    private static bool MatchesDraftPayload(PurchaseReceiptRecord existing, string supplierId, PurchaseDraftInput input)
    {
        if (!string.Equals(existing.SupplierId, supplierId, StringComparison.Ordinal) ||
            !string.Equals(existing.SupplierInvoiceNo, (input.SupplierInvoiceNo ?? string.Empty).Trim(), StringComparison.Ordinal) ||
            !string.Equals(existing.InvoiceDate, (input.InvoiceDate ?? string.Empty).Trim(), StringComparison.Ordinal) ||
            !string.Equals(existing.ReceivedDate, (input.ReceivedDate ?? string.Empty).Trim(), StringComparison.Ordinal) ||
            !string.Equals(existing.TaxMode, (input.TaxMode ?? string.Empty).Trim().ToLowerInvariant(), StringComparison.Ordinal) ||
            existing.DiscountPaise != input.DiscountPaise ||
            existing.Items.Count != input.Items.Count)
        {
            return false;
        }

        for (var i = 0; i < existing.Items.Count; i++)
        {
            var a = existing.Items[i];
            var b = input.Items[i];
            if (!string.Equals(a.ProductId, b.ProductId.Trim(), StringComparison.Ordinal) ||
                a.OrderedQtyMicros != b.OrderedQtyMicros ||
                a.ReceivedQtyMicros != b.ReceivedQtyMicros ||
                a.UnitCostPaise != b.UnitCostPaise ||
                a.TaxRateScaled != b.TaxRateScaled)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasColumn(
        SqliteConnection conn,
        string tableName,
        string columnName,
        SqliteTransaction? tx = null)
    {
        using var check = conn.CreateCommand();
        if (tx is not null) check.Transaction = tx;
        check.CommandText = $"PRAGMA table_info({tableName});";
        using var r = check.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void BindSupplier(
        SqliteCommand cmd,
        string id,
        string code,
        string name,
        SupplierInput input,
        string createdAt,
        string updatedAt)
    {
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$code", code);
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$gstin", (object?)NullIfEmpty(input.Gstin) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$phone", (object?)NullIfEmpty(input.Phone) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$city", (object?)NullIfEmpty(input.City) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$active", input.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", createdAt);
        cmd.Parameters.AddWithValue("$updated", updatedAt);
    }

    private static void BindHeader(
        SqliteCommand cmd,
        string id,
        string receiptNumber,
        string supplierId,
        PurchaseDraftInput input,
        long discountPaise,
        long subtotalPaise,
        long taxTotalPaise,
        long grandTotalPaise,
        string createdAt,
        string updatedAt)
    {
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$num", receiptNumber);
        cmd.Parameters.AddWithValue("$sup", supplierId);
        cmd.Parameters.AddWithValue("$invNo", input.SupplierInvoiceNo.Trim());
        cmd.Parameters.AddWithValue("$invDate", input.InvoiceDate.Trim());
        cmd.Parameters.AddWithValue("$recDate", input.ReceivedDate.Trim());
        cmd.Parameters.AddWithValue("$poRef", input.PurchaseOrderRef.Trim());
        cmd.Parameters.AddWithValue("$notes", input.Notes.Trim());
        cmd.Parameters.AddWithValue("$taxMode", input.TaxMode);
        cmd.Parameters.AddWithValue("$disc", discountPaise);
        cmd.Parameters.AddWithValue("$sub", subtotalPaise);
        cmd.Parameters.AddWithValue("$taxTot", taxTotalPaise);
        cmd.Parameters.AddWithValue("$grand", grandTotalPaise);
        cmd.Parameters.AddWithValue("$created", createdAt);
        cmd.Parameters.AddWithValue("$updated", updatedAt);
    }

    private static SupplierRecord ReadSupplier(SqliteDataReader r) =>
        new(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4),
            r.IsDBNull(5) ? null : r.GetString(5),
            r.GetInt64(6) == 1,
            r.GetString(7),
            r.GetString(8));

    private static string? NullIfEmpty(string? s)
    {
        var t = s?.Trim();
        return string.IsNullOrEmpty(t) ? null : t;
    }
}
