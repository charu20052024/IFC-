using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed record PosCheckoutLineInput(string ProductId, long QuantityMicros);

public sealed record FinalizeSaleInput(
    string IdempotencyKey,
    string CustomerId,
    string CustomerName,
    long DiscountPercentBps,
    string PaymentMethod,
    long ReceivedPaise,
    IReadOnlyList<PosCheckoutLineInput> Items);

public sealed record SaleLineRecord(
    string Id,
    int LineIndex,
    string ProductId,
    string ProductName,
    string Sku,
    string Unit,
    long QuantityMicros,
    long UnitPricePaise,
    long PricingBaseQtyMicros,
    long LineTotalPaise);

public sealed record SalePaymentRecord(
    string Id,
    string SaleId,
    string Method,
    long AmountPaise,
    long ReceivedPaise,
    long ChangePaise,
    string Status,
    string CreatedAt);

public sealed record SaleLineAllocationRecord(
    string Id,
    string SaleLineId,
    string ProductId,
    string BatchNumber,
    string ExpiryDate,
    long DeductedQtyMicros,
    long UnitCostPaise,
    long TotalCostValuePaise);

public sealed record SaleRecord(
    string Id,
    string InvoiceNumber,
    string IdempotencyKey,
    string CustomerId,
    string CustomerName,
    long DiscountPercentBps,
    long SubtotalPaise,
    long DiscountPaise,
    long TaxTotalPaise,
    long GrandTotalPaise,
    string PaymentMethod,
    long ReceivedPaise,
    long ChangePaise,
    string Status,
    string BusinessDate,
    string CreatedAt,
    IReadOnlyList<SaleLineRecord> Lines,
    SalePaymentRecord Payment,
    IReadOnlyList<SaleLineAllocationRecord> Allocations);

public sealed record FinalizeSaleResult(
    SaleRecord Sale,
    bool AlreadyCommitted);

public sealed record SaleReturnLineInput(
    string SaleLineId,
    long QuantityMicros,
    string Condition,
    string Reason);

public sealed record PostSaleReturnInput(
    string IdempotencyKey,
    string SaleId,
    string RefundMethod,
    IReadOnlyList<SaleReturnLineInput> Lines);

public sealed record SaleReturnLineRecord(
    string Id,
    int LineIndex,
    string SaleLineId,
    string ProductId,
    string ProductName,
    string Sku,
    string Unit,
    long QuantityMicros,
    long UnitPricePaise,
    long RefundPaise,
    string Condition,
    string Disposition,
    string Reason);

public sealed record SaleReturnRecord(
    string Id,
    string ReturnNumber,
    string SaleId,
    string InvoiceNumber,
    string CustomerName,
    string IdempotencyKey,
    string RefundMethod,
    long TotalRefundPaise,
    string BusinessDate,
    string CreatedAt,
    IReadOnlyList<SaleReturnLineRecord> Lines);

public sealed record SaleLineReturnStateRecord(
    SaleLineRecord Line,
    long NetPaidLinePaise,
    long ReturnedQtyMicros,
    long ReturnableQtyMicros,
    long RefundedPaise,
    long RemainingRefundablePaise);

public sealed record SaleReturnContextRecord(
    SaleRecord Sale,
    IReadOnlyList<SaleLineReturnStateRecord> LineStates,
    IReadOnlyList<SaleReturnRecord> Returns,
    long TotalRefundedPaise,
    long RemainingRefundablePaise);

public sealed record SaleSummaryRecord(
    string Id,
    string InvoiceNumber,
    string CustomerId,
    string CustomerName,
    long SubtotalPaise,
    long DiscountPaise,
    long TaxTotalPaise,
    long GrandTotalPaise,
    string PaymentMethod,
    string Status,
    string BusinessDate,
    string CreatedAt,
    int LineCount,
    int ReturnCount,
    long TotalRefundedPaise);

public sealed record PostSaleReturnResult(
    SaleReturnRecord ReturnRecord,
    bool AlreadyCommitted,
    IReadOnlyList<SaleLineAllocationRecord> RestockedAllocations);

/// <summary>
/// SQLite store for POS checkout transactions, atomic invoice allocation,
/// non-expired sellable stock validation, and FEFO stock_balances deduction.
/// Uses integer paise and integer micro-units matching PurchaseStore.
/// </summary>
public sealed class SaleStore
{
    private readonly SqliteDatabase _db;
    private readonly Func<DateOnly> _todayProvider;

    public SaleStore(SqliteDatabase db, Func<DateOnly>? todayProvider = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _todayProvider = todayProvider ?? (() => DateOnly.FromDateTime(DateTime.Now));

        lock (_db.Gate)
        {
            PurchaseStore.EnsureStockLedgerSchema(_db.Connection);
            EnsureSchema(_db.Connection);
            _db.RecordMigration("004_pos_sales_fefo");
            _db.RecordMigration("005_pos_sales_returns");
        }
    }

    public static long PercentToBps(decimal percent) =>
        checked((long)decimal.Round(percent * 100m, 0, MidpointRounding.AwayFromZero));

    private static void EnsureSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS sales (
              id                   TEXT PRIMARY KEY,
              invoice_number       TEXT NOT NULL UNIQUE,
              idempotency_key      TEXT NOT NULL UNIQUE,
              customer_id          TEXT NOT NULL DEFAULT 'walk-in',
              customer_name        TEXT NOT NULL DEFAULT 'Walk-in customer',
              discount_percent_bps INTEGER NOT NULL DEFAULT 0 CHECK (discount_percent_bps >= 0 AND discount_percent_bps <= 10000),
              subtotal_paise       INTEGER NOT NULL CHECK (subtotal_paise >= 0),
              discount_paise       INTEGER NOT NULL DEFAULT 0 CHECK (discount_paise >= 0),
              tax_total_paise      INTEGER NOT NULL DEFAULT 0 CHECK (tax_total_paise >= 0),
              grand_total_paise    INTEGER NOT NULL CHECK (grand_total_paise >= 0),
              payment_method       TEXT NOT NULL CHECK (payment_method IN ('cash', 'upi', 'card')),
              received_paise       INTEGER NOT NULL DEFAULT 0 CHECK (received_paise >= 0),
              change_paise         INTEGER NOT NULL DEFAULT 0 CHECK (change_paise >= 0),
              status               TEXT NOT NULL CHECK (status IN ('completed')),
              business_date        TEXT NOT NULL,
              created_at           TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_sales_created_at ON sales(created_at);

            CREATE TABLE IF NOT EXISTS sale_lines (
              id                     TEXT PRIMARY KEY,
              sale_id                TEXT NOT NULL REFERENCES sales(id) ON DELETE CASCADE,
              line_index             INTEGER NOT NULL CHECK (line_index >= 0),
              product_id             TEXT NOT NULL REFERENCES products(id),
              product_name           TEXT NOT NULL,
              sku                    TEXT NOT NULL,
              unit                   TEXT NOT NULL,
              quantity_micros        INTEGER NOT NULL CHECK (quantity_micros > 0),
              unit_price_paise       INTEGER NOT NULL CHECK (unit_price_paise >= 0),
              pricing_base_qty_micros INTEGER NOT NULL DEFAULT 1000000 CHECK (pricing_base_qty_micros > 0),
              line_total_paise       INTEGER NOT NULL CHECK (line_total_paise >= 0),
              UNIQUE (sale_id, line_index)
            );
            CREATE INDEX IF NOT EXISTS ix_sale_lines_sale ON sale_lines(sale_id);
            CREATE INDEX IF NOT EXISTS ix_sale_lines_product ON sale_lines(product_id);

            CREATE TABLE IF NOT EXISTS payments (
              id             TEXT PRIMARY KEY,
              sale_id        TEXT NOT NULL REFERENCES sales(id) ON DELETE CASCADE,
              method         TEXT NOT NULL CHECK (method IN ('cash', 'upi', 'card')),
              amount_paise   INTEGER NOT NULL CHECK (amount_paise >= 0),
              received_paise INTEGER NOT NULL CHECK (received_paise >= 0),
              change_paise   INTEGER NOT NULL CHECK (change_paise >= 0),
              status         TEXT NOT NULL CHECK (status IN ('recorded')),
              created_at     TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_payments_sale ON payments(sale_id);

            CREATE TABLE IF NOT EXISTS returns (
              id                 TEXT PRIMARY KEY,
              return_number      TEXT NOT NULL UNIQUE,
              sale_id            TEXT NOT NULL REFERENCES sales(id),
              idempotency_key    TEXT NOT NULL UNIQUE,
              refund_method      TEXT NOT NULL CHECK (refund_method IN ('cash', 'upi', 'card')),
              total_refund_paise INTEGER NOT NULL CHECK (total_refund_paise >= 0),
              business_date      TEXT NOT NULL,
              created_at         TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_returns_sale ON returns(sale_id);
            CREATE INDEX IF NOT EXISTS ix_returns_created_at ON returns(created_at);

            CREATE TABLE IF NOT EXISTS return_lines (
              id               TEXT PRIMARY KEY,
              return_id        TEXT NOT NULL REFERENCES returns(id) ON DELETE CASCADE,
              line_index       INTEGER NOT NULL CHECK (line_index >= 0),
              sale_line_id     TEXT NOT NULL REFERENCES sale_lines(id),
              product_id       TEXT NOT NULL REFERENCES products(id),
              product_name     TEXT NOT NULL,
              sku              TEXT NOT NULL,
              unit             TEXT NOT NULL,
              quantity_micros  INTEGER NOT NULL CHECK (quantity_micros > 0),
              unit_price_paise INTEGER NOT NULL CHECK (unit_price_paise >= 0),
              refund_paise     INTEGER NOT NULL CHECK (refund_paise >= 0),
              condition        TEXT NOT NULL CHECK (condition IN ('resellable', 'spoiled', 'damaged', 'expired')),
              disposition      TEXT NOT NULL CHECK (disposition IN ('sellable', 'waste', 'quarantine')),
              reason           TEXT NOT NULL,
              UNIQUE (return_id, line_index)
            );
            CREATE INDEX IF NOT EXISTS ix_return_lines_return ON return_lines(return_id);
            CREATE INDEX IF NOT EXISTS ix_return_lines_sale_line ON return_lines(sale_line_id);
            """;
        cmd.ExecuteNonQuery();
    }

    public FinalizeSaleResult FinalizeSale(FinalizeSaleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var idempotencyKey = input.IdempotencyKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(idempotencyKey))
            throw new InvalidOperationException("INVALID_REQUEST_ID:Checkout request ID is required");

        if (input.Items is null || input.Items.Count == 0)
            throw new InvalidOperationException("EMPTY_CART:Add at least one item before checkout");

        var paymentMethod = (input.PaymentMethod ?? string.Empty).Trim().ToLowerInvariant();
        if (paymentMethod is not ("cash" or "upi" or "card"))
            throw new InvalidOperationException("INVALID_PAYMENT:Payment method must be cash, upi, or card");

        if (input.DiscountPercentBps < 0 || input.DiscountPercentBps > 10_000)
            throw new InvalidOperationException("INVALID_DISCOUNT:Discount percentage must be between 0 and 100");

        if (paymentMethod == "cash" && input.ReceivedPaise < 0)
            throw new InvalidOperationException("PAYMENT_MISMATCH:Cash received cannot be negative");

        var customerId = string.IsNullOrWhiteSpace(input.CustomerId)
            ? "walk-in"
            : input.CustomerId.Trim();
        var customerName = string.IsNullOrWhiteSpace(input.CustomerName)
            ? "Walk-in customer"
            : input.CustomerName.Trim();

        var normalizedItems = new List<PosCheckoutLineInput>(input.Items.Count);
        for (var i = 0; i < input.Items.Count; i++)
        {
            var line = input.Items[i];
            var pid = line.ProductId?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(pid))
                throw new InvalidOperationException($"INVALID_PRODUCT:Line {i + 1}: product ID is required");
            if (line.QuantityMicros <= 0)
                throw new InvalidOperationException($"INVALID_QUANTITY:Line {i + 1}: quantity must be greater than 0");
            normalizedItems.Add(new PosCheckoutLineInput(pid, line.QuantityMicros));
        }

        return _db.Write((conn, tx) =>
        {
            var existing = ReadSaleByIdempotencyKey(conn, tx, idempotencyKey);
            if (existing is not null)
            {
                if (!MatchesSalePayload(existing, normalizedItems, customerId, input.DiscountPercentBps, paymentMethod, input.ReceivedPaise))
                {
                    throw new InvalidOperationException(
                        "CONFLICT_REQUEST_ID:Checkout request ID was already used for a different cart or payment.");
                }
                return new FinalizeSaleResult(existing, AlreadyCommitted: true);
            }

            var today = _todayProvider();
            var businessDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var now = DateTimeOffset.UtcNow.ToString("O");

            // Resolve authoritative product prices/status from SQLite and calculate exact paise totals.
            var resolvedLines = new List<(
                string LineId,
                int LineIndex,
                ProductCheckoutMeta Product,
                long QtyMicros,
                long LineTotalPaise)>(normalizedItems.Count);

            long subtotalPaise = 0;
            var requestedByProduct = new Dictionary<string, (ProductCheckoutMeta Product, long TotalMicros)>(StringComparer.Ordinal);

            for (var i = 0; i < normalizedItems.Count; i++)
            {
                var req = normalizedItems[i];
                var meta = ReadProductCheckoutMeta(conn, tx, req.ProductId);
                if (!meta.IsActive)
                    throw new InvalidOperationException($"PRODUCT_INACTIVE:{meta.Name} is inactive and cannot be sold.");

                var lineTotalPaise = PurchaseStore.RoundDivHalfAwayFromZero(
                    (BigInteger)req.QuantityMicros * meta.UnitPricePaise,
                    meta.PricingBaseQtyMicros);

                subtotalPaise = checked(subtotalPaise + lineTotalPaise);
                resolvedLines.Add(("sline-" + Guid.NewGuid().ToString("N")[..12], i, meta, req.QuantityMicros, lineTotalPaise));

                if (requestedByProduct.TryGetValue(meta.Id, out var acc))
                    requestedByProduct[meta.Id] = (meta, checked(acc.TotalMicros + req.QuantityMicros));
                else
                    requestedByProduct[meta.Id] = (meta, req.QuantityMicros);
            }

            var discountPaise = PurchaseStore.RoundDivHalfAwayFromZero(
                (BigInteger)subtotalPaise * input.DiscountPercentBps,
                10_000L);
            if (discountPaise > subtotalPaise) discountPaise = subtotalPaise;
            const long taxTotalPaise = 0L; // Store GST rates are not yet configured (Blueprint §6.2 forbids hard-coded rates).
            var grandTotalPaise = checked(subtotalPaise - discountPaise + taxTotalPaise);

            long receivedPaise;
            long changePaise;
            if (paymentMethod == "cash")
            {
                if (input.ReceivedPaise < grandTotalPaise)
                {
                    throw new InvalidOperationException(
                        $"PAYMENT_MISMATCH:Cash received ({FormatRupees(input.ReceivedPaise)}) cannot be less than grand total ({FormatRupees(grandTotalPaise)}).");
                }
                receivedPaise = input.ReceivedPaise;
                changePaise = receivedPaise - grandTotalPaise;
            }
            else
            {
                receivedPaise = grandTotalPaise;
                changePaise = 0L;
            }

            // Pre-check cumulative requested quantity per product against sellable non-expired lots.
            foreach (var (_, entry) in requestedByProduct)
            {
                var lots = ReadProductLotsFefo(conn, tx, entry.Product.Id, today);
                if (lots.SellableMicros < entry.TotalMicros)
                {
                    throw new InvalidOperationException(BuildInsufficientStockError(
                        entry.Product,
                        entry.TotalMicros,
                        lots.SellableMicros,
                        lots.ExpiredMicros));
                }
            }

            var saleId = "sale-" + Guid.NewGuid().ToString("N")[..12];
            var invoiceNumber = NextInvoiceNumber(conn, tx);

            using (var insSale = conn.CreateCommand())
            {
                insSale.Transaction = tx;
                insSale.CommandText =
                    """
                    INSERT INTO sales (
                      id, invoice_number, idempotency_key,
                      customer_id, customer_name, discount_percent_bps,
                      subtotal_paise, discount_paise, tax_total_paise, grand_total_paise,
                      payment_method, received_paise, change_paise,
                      status, business_date, created_at
                    ) VALUES (
                      $id, $inv, $key,
                      $cid, $cname, $discBps,
                      $sub, $disc, $tax, $grand,
                      $method, $recv, $chg,
                      'completed', $bdate, $created
                    );
                    """;
                insSale.Parameters.AddWithValue("$id", saleId);
                insSale.Parameters.AddWithValue("$inv", invoiceNumber);
                insSale.Parameters.AddWithValue("$key", idempotencyKey);
                insSale.Parameters.AddWithValue("$cid", customerId);
                insSale.Parameters.AddWithValue("$cname", customerName);
                insSale.Parameters.AddWithValue("$discBps", input.DiscountPercentBps);
                insSale.Parameters.AddWithValue("$sub", subtotalPaise);
                insSale.Parameters.AddWithValue("$disc", discountPaise);
                insSale.Parameters.AddWithValue("$tax", taxTotalPaise);
                insSale.Parameters.AddWithValue("$grand", grandTotalPaise);
                insSale.Parameters.AddWithValue("$method", paymentMethod);
                insSale.Parameters.AddWithValue("$recv", receivedPaise);
                insSale.Parameters.AddWithValue("$chg", changePaise);
                insSale.Parameters.AddWithValue("$bdate", businessDate);
                insSale.Parameters.AddWithValue("$created", now);
                insSale.ExecuteNonQuery();
            }

            foreach (var (lineId, lineIndex, meta, qtyMicros, lineTotalPaise) in resolvedLines)
            {
                using var insLine = conn.CreateCommand();
                insLine.Transaction = tx;
                insLine.CommandText =
                    """
                    INSERT INTO sale_lines (
                      id, sale_id, line_index, product_id, product_name, sku, unit,
                      quantity_micros, unit_price_paise, pricing_base_qty_micros, line_total_paise
                    ) VALUES (
                      $id, $sid, $idx, $pid, $pname, $sku, $unit,
                      $qty, $price, $base, $total
                    );
                    """;
                insLine.Parameters.AddWithValue("$id", lineId);
                insLine.Parameters.AddWithValue("$sid", saleId);
                insLine.Parameters.AddWithValue("$idx", lineIndex);
                insLine.Parameters.AddWithValue("$pid", meta.Id);
                insLine.Parameters.AddWithValue("$pname", meta.Name);
                insLine.Parameters.AddWithValue("$sku", meta.Sku);
                insLine.Parameters.AddWithValue("$unit", meta.Unit);
                insLine.Parameters.AddWithValue("$qty", qtyMicros);
                insLine.Parameters.AddWithValue("$price", meta.UnitPricePaise);
                insLine.Parameters.AddWithValue("$base", meta.PricingBaseQtyMicros);
                insLine.Parameters.AddWithValue("$total", lineTotalPaise);
                insLine.ExecuteNonQuery();
            }

            var paymentId = "pay-" + Guid.NewGuid().ToString("N")[..12];
            using (var insPay = conn.CreateCommand())
            {
                insPay.Transaction = tx;
                insPay.CommandText =
                    """
                    INSERT INTO payments (
                      id, sale_id, method, amount_paise, received_paise, change_paise, status, created_at
                    ) VALUES (
                      $id, $sid, $method, $amt, $recv, $chg, 'recorded', $created
                    );
                    """;
                insPay.Parameters.AddWithValue("$id", paymentId);
                insPay.Parameters.AddWithValue("$sid", saleId);
                insPay.Parameters.AddWithValue("$method", paymentMethod);
                insPay.Parameters.AddWithValue("$amt", grandTotalPaise);
                insPay.Parameters.AddWithValue("$recv", receivedPaise);
                insPay.Parameters.AddWithValue("$chg", changePaise);
                insPay.Parameters.AddWithValue("$created", now);
                insPay.ExecuteNonQuery();
            }

            // Deduct stock line-by-line strictly via FEFO non-expired lots and append 'sale' ledger rows.
            foreach (var (lineId, _, meta, qtyMicros, _) in resolvedLines)
            {
                var lotRead = ReadProductLotsFefo(conn, tx, meta.Id, today);
                if (lotRead.SellableMicros < qtyMicros)
                {
                    throw new InvalidOperationException(BuildInsufficientStockError(
                        meta,
                        qtyMicros,
                        lotRead.SellableMicros,
                        lotRead.ExpiredMicros));
                }

                var remaining = qtyMicros;
                var allocIndex = 0;

                foreach (var lot in lotRead.SellableLots)
                {
                    if (remaining <= 0) break;

                    var allocMicros = Math.Min(remaining, lot.QuantityMicros);
                    var newLotQty = checked(lot.QuantityMicros - allocMicros);

                    using (var updBal = conn.CreateCommand())
                    {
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
                        updBal.Parameters.AddWithValue("$pid", meta.Id);
                        updBal.Parameters.AddWithValue("$batch", lot.BatchNumber);
                        updBal.Parameters.AddWithValue("$exp", lot.ExpiryDate);
                        updBal.Parameters.AddWithValue("$oldQty", lot.QuantityMicros);
                        var updated = updBal.ExecuteNonQuery();
                        if (updated != 1)
                            throw new InvalidOperationException($"INSUFFICIENT_STOCK:Concurrent stock update for {meta.Name}.");
                    }

                    var costValuePaise = PurchaseStore.RoundDivHalfAwayFromZero(
                        (BigInteger)allocMicros * lot.AvgUnitCostPaise,
                        PurchaseStore.QtyMicrosPerUnit);
                    var movId = "mov-" + Guid.NewGuid().ToString("N")[..12];
                    var sourceLineKey = $"{lineId}#lot-{allocIndex}";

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
                              $id, 'sale', $pid, $pname, $sku, $unit,
                              $signedQty, $batch, $exp,
                              $unitCost, $totVal,
                              'pos_sale', $docId, $srcLine,
                              $reason, $created
                            );
                            """;
                        insMov.Parameters.AddWithValue("$id", movId);
                        insMov.Parameters.AddWithValue("$pid", meta.Id);
                        insMov.Parameters.AddWithValue("$pname", meta.Name);
                        insMov.Parameters.AddWithValue("$sku", meta.Sku);
                        insMov.Parameters.AddWithValue("$unit", meta.Unit);
                        insMov.Parameters.AddWithValue("$signedQty", -allocMicros);
                        insMov.Parameters.AddWithValue("$batch", lot.BatchNumber);
                        insMov.Parameters.AddWithValue("$exp", lot.ExpiryDate);
                        insMov.Parameters.AddWithValue("$unitCost", lot.AvgUnitCostPaise);
                        insMov.Parameters.AddWithValue("$totVal", -costValuePaise);
                        insMov.Parameters.AddWithValue("$docId", saleId);
                        insMov.Parameters.AddWithValue("$srcLine", sourceLineKey);
                        insMov.Parameters.AddWithValue("$reason", $"POS sale {invoiceNumber}");
                        insMov.Parameters.AddWithValue("$created", now);
                        insMov.ExecuteNonQuery();
                    }

                    remaining -= allocMicros;
                    allocIndex += 1;
                }

                if (remaining > 0)
                {
                    throw new InvalidOperationException(BuildInsufficientStockError(
                        meta,
                        qtyMicros,
                        lotRead.SellableMicros,
                        lotRead.ExpiredMicros));
                }
            }

            var committed = ReadSaleById(conn, tx, saleId)!;
            return new FinalizeSaleResult(committed, AlreadyCommitted: false);
        });
    }

    public SaleRecord? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _db.Read(conn => ReadSaleById(conn, null, id.Trim()));
    }

    public IReadOnlyList<SaleSummaryRecord> ListSales(
        string? search = null,
        int limit = 50,
        string? businessDate = null,
        string? paymentMethod = null)
    {
        var cappedLimit = Math.Clamp(limit, 1, 200);
        var trimmedSearch = search?.Trim() ?? string.Empty;
        var trimmedDate = businessDate?.Trim() ?? string.Empty;
        var trimmedMethod = (paymentMethod?.Trim() ?? string.Empty).ToLowerInvariant();
        if (trimmedMethod == "all") trimmedMethod = string.Empty;

        return _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            var clauses = new List<string>();
            if (!string.IsNullOrEmpty(trimmedSearch))
            {
                clauses.Add("(s.invoice_number LIKE $q ESCAPE '\\' OR s.customer_name LIKE $q ESCAPE '\\')");
                var escaped = trimmedSearch
                    .Replace("\\", "\\\\", StringComparison.Ordinal)
                    .Replace("%", "\\%", StringComparison.Ordinal)
                    .Replace("_", "\\_", StringComparison.Ordinal);
                cmd.Parameters.AddWithValue("$q", $"%{escaped}%");
            }
            if (!string.IsNullOrEmpty(trimmedDate))
            {
                clauses.Add("s.business_date = $bdate");
                cmd.Parameters.AddWithValue("$bdate", trimmedDate);
            }
            if (!string.IsNullOrEmpty(trimmedMethod))
            {
                clauses.Add("s.payment_method = $pm");
                cmd.Parameters.AddWithValue("$pm", trimmedMethod);
            }

            var where = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;

            cmd.CommandText =
                $"""
                SELECT
                  s.id, s.invoice_number, s.customer_id, s.customer_name,
                  s.subtotal_paise, s.discount_paise, s.tax_total_paise, s.grand_total_paise,
                  s.payment_method, s.status, s.business_date, s.created_at,
                  (SELECT COUNT(*) FROM sale_lines sl WHERE sl.sale_id = s.id) AS line_count,
                  (SELECT COUNT(*) FROM returns r WHERE r.sale_id = s.id) AS return_count,
                  COALESCE((SELECT SUM(r.total_refund_paise) FROM returns r WHERE r.sale_id = s.id), 0) AS total_refunded
                FROM sales s
                {where}
                ORDER BY s.created_at DESC, s.rowid DESC
                LIMIT $lim;
                """;
            cmd.Parameters.AddWithValue("$lim", cappedLimit);

            var list = new List<SaleSummaryRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SaleSummaryRecord(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetInt64(4),
                    r.GetInt64(5),
                    r.GetInt64(6),
                    r.GetInt64(7),
                    r.GetString(8),
                    r.GetString(9),
                    r.GetString(10),
                    r.GetString(11),
                    r.GetInt32(12),
                    r.GetInt32(13),
                    r.GetInt64(14)));
            }
            return list;
        });
    }

    public SaleReturnContextRecord? GetSaleReturnContext(string saleIdOrInvoice)
    {
        if (string.IsNullOrWhiteSpace(saleIdOrInvoice)) return null;
        var key = saleIdOrInvoice.Trim();
        return _db.Read(conn => ReadReturnContext(conn, null, key));
    }

    /// <summary>
    /// Atomically commits a partial or full sales return for a completed sale:
    /// validates cumulative returnable quantities, allocates proportional net paid
    /// refunds in integer paise, enforces idempotency by key, restocks only
    /// 'resellable' items onto original non-expired sold lots via 'sale-return'
    /// ledger movements, and records spoiled/damaged/expired disposition without
    /// increasing sellable stock.
    /// </summary>
    public PostSaleReturnResult PostReturn(PostSaleReturnInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var idempotencyKey = input.IdempotencyKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(idempotencyKey))
            throw new InvalidOperationException("INVALID_REQUEST_ID:Return request ID is required");

        var saleKey = input.SaleId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(saleKey))
            throw new InvalidOperationException("SALE_NOT_FOUND");

        if (input.Lines is null || input.Lines.Count == 0)
            throw new InvalidOperationException("EMPTY_RETURN_LINES:Select at least one item to return");

        var rawMethod = (input.RefundMethod ?? string.Empty).Trim().ToLowerInvariant();
        if (rawMethod is not ("cash" or "upi" or "card" or "original"))
            throw new InvalidOperationException("INVALID_REFUND_METHOD:Refund method must be cash, upi, card, or original");

        var normalizedLines = new List<SaleReturnLineInput>(input.Lines.Count);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            var lineId = line.SaleLineId?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(lineId))
                throw new InvalidOperationException($"INVALID_LINE:Line {i + 1}: sale line ID is required");
            if (line.QuantityMicros <= 0)
                throw new InvalidOperationException($"INVALID_QUANTITY:Line {i + 1}: return quantity must be greater than 0");

            var cond = (line.Condition ?? string.Empty).Trim().ToLowerInvariant();
            if (cond is not ("resellable" or "spoiled" or "damaged" or "expired"))
                throw new InvalidOperationException($"INVALID_CONDITION:Line {i + 1}: condition must be resellable, spoiled, damaged, or expired");

            var reason = line.Reason?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(reason))
                throw new InvalidOperationException($"INVALID_REASON:Line {i + 1}: return reason is required");

            normalizedLines.Add(new SaleReturnLineInput(lineId, line.QuantityMicros, cond, reason));
        }

        return _db.Write((conn, tx) =>
        {
            var existing = ReadReturnByIdempotencyKey(conn, tx, idempotencyKey);
            if (existing is not null)
            {
                var matchedSaleId = string.Equals(existing.SaleId, saleKey, StringComparison.Ordinal) ||
                                    string.Equals(existing.InvoiceNumber, saleKey, StringComparison.OrdinalIgnoreCase);
                var expectedMethod = rawMethod == "original"
                    ? ReadSalePaymentMethod(conn, tx, existing.SaleId)
                    : rawMethod;

                if (!matchedSaleId ||
                    !MatchesReturnPayload(existing, expectedMethod, normalizedLines))
                {
                    throw new InvalidOperationException(
                        "CONFLICT_REQUEST_ID:Return request ID was already used for a different return.");
                }

                var replayRestocks = ReadReturnStockAllocations(conn, tx, existing.Id);
                return new PostSaleReturnResult(existing, AlreadyCommitted: true, replayRestocks);
            }

            var context = ReadReturnContext(conn, tx, saleKey)
                ?? throw new InvalidOperationException("SALE_NOT_FOUND");
            var sale = context.Sale;
            var refundMethod = rawMethod == "original" ? sale.PaymentMethod : rawMethod;

            var stateByLineId = context.LineStates.ToDictionary(s => s.Line.Id, StringComparer.Ordinal);
            var runningReturnedMicros = context.LineStates.ToDictionary(s => s.Line.Id, s => s.ReturnedQtyMicros, StringComparer.Ordinal);
            var runningRefundedPaise = context.LineStates.ToDictionary(s => s.Line.Id, s => s.RefundedPaise, StringComparer.Ordinal);

            // Track how much of each original sale lot has already been restocked across previous returns.
            var allocsBySaleLine = sale.Allocations
                .GroupBy(a => a.SaleLineId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var alreadyRestockedBySaleLineLot = ReadAlreadyRestockedBySaleLineLot(conn, tx, sale.Id);

            var today = _todayProvider();
            var businessDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var now = DateTimeOffset.UtcNow.ToString("O");
            var returnId = "ret-" + Guid.NewGuid().ToString("N")[..12];
            var returnNumber = NextReturnNumber(conn, tx);

            var pendingLines = new List<(
                string ReturnLineId,
                int LineIndex,
                SaleLineRecord SaleLine,
                long QtyMicros,
                long RefundPaise,
                string Condition,
                string Disposition,
                string Reason)>(normalizedLines.Count);

            long totalRefundPaise = 0;

            for (var i = 0; i < normalizedLines.Count; i++)
            {
                var req = normalizedLines[i];
                if (!stateByLineId.TryGetValue(req.SaleLineId, out var state))
                    throw new InvalidOperationException($"INVALID_LINE:Sale line '{req.SaleLineId}' does not belong to invoice {sale.InvoiceNumber}");

                var line = state.Line;
                var prevQty = runningReturnedMicros[line.Id];
                var remainingQty = checked(line.QuantityMicros - prevQty);
                if (req.QuantityMicros > remainingQty)
                {
                    throw new InvalidOperationException(
                        $"OVER_RETURN:{line.ProductName}: return quantity {FormatQty(req.QuantityMicros)} {line.Unit} exceeds remaining returnable {FormatQty(remainingQty)} {line.Unit}.");
                }

                var prevRefund = runningRefundedPaise[line.Id];
                var remainingRefund = checked(state.NetPaidLinePaise - prevRefund);
                long lineRefundPaise;
                if (req.QuantityMicros == remainingQty)
                {
                    // Final return of line reconciles exact net paid remainder with zero rounding drift.
                    lineRefundPaise = remainingRefund;
                }
                else
                {
                    var rawShare = PurchaseStore.RoundDivHalfAwayFromZero(
                        (BigInteger)req.QuantityMicros * state.NetPaidLinePaise,
                        line.QuantityMicros);
                    lineRefundPaise = Math.Min(remainingRefund, Math.Max(0L, rawShare));
                }

                runningReturnedMicros[line.Id] = checked(prevQty + req.QuantityMicros);
                runningRefundedPaise[line.Id] = checked(prevRefund + lineRefundPaise);
                totalRefundPaise = checked(totalRefundPaise + lineRefundPaise);

                var disposition = req.Condition == "resellable" ? "sellable" : "waste";
                pendingLines.Add((
                    "rline-" + Guid.NewGuid().ToString("N")[..12],
                    i,
                    line,
                    req.QuantityMicros,
                    lineRefundPaise,
                    req.Condition,
                    disposition,
                    req.Reason));
            }

            if (totalRefundPaise > context.RemainingRefundablePaise)
                throw new InvalidOperationException("OVER_RETURN:Total refund exceeds remaining refundable invoice balance.");

            using (var insRet = conn.CreateCommand())
            {
                insRet.Transaction = tx;
                insRet.CommandText =
                    """
                    INSERT INTO returns (
                      id, return_number, sale_id, idempotency_key,
                      refund_method, total_refund_paise, business_date, created_at
                    ) VALUES (
                      $id, $rnum, $sid, $key,
                      $method, $total, $bdate, $created
                    );
                    """;
                insRet.Parameters.AddWithValue("$id", returnId);
                insRet.Parameters.AddWithValue("$rnum", returnNumber);
                insRet.Parameters.AddWithValue("$sid", sale.Id);
                insRet.Parameters.AddWithValue("$key", idempotencyKey);
                insRet.Parameters.AddWithValue("$method", refundMethod);
                insRet.Parameters.AddWithValue("$total", totalRefundPaise);
                insRet.Parameters.AddWithValue("$bdate", businessDate);
                insRet.Parameters.AddWithValue("$created", now);
                insRet.ExecuteNonQuery();
            }

            var restockedAllocations = new List<SaleLineAllocationRecord>();

            foreach (var (retLineId, lineIndex, saleLine, qtyMicros, refundPaise, condition, disposition, reason) in pendingLines)
            {
                using (var insLine = conn.CreateCommand())
                {
                    insLine.Transaction = tx;
                    insLine.CommandText =
                        """
                        INSERT INTO return_lines (
                          id, return_id, line_index, sale_line_id, product_id, product_name, sku, unit,
                          quantity_micros, unit_price_paise, refund_paise, condition, disposition, reason
                        ) VALUES (
                          $id, $rid, $idx, $slid, $pid, $pname, $sku, $unit,
                          $qty, $price, $ref, $cond, $disp, $reason
                        );
                        """;
                    insLine.Parameters.AddWithValue("$id", retLineId);
                    insLine.Parameters.AddWithValue("$rid", returnId);
                    insLine.Parameters.AddWithValue("$idx", lineIndex);
                    insLine.Parameters.AddWithValue("$slid", saleLine.Id);
                    insLine.Parameters.AddWithValue("$pid", saleLine.ProductId);
                    insLine.Parameters.AddWithValue("$pname", saleLine.ProductName);
                    insLine.Parameters.AddWithValue("$sku", saleLine.Sku);
                    insLine.Parameters.AddWithValue("$unit", saleLine.Unit);
                    insLine.Parameters.AddWithValue("$qty", qtyMicros);
                    insLine.Parameters.AddWithValue("$price", saleLine.UnitPricePaise);
                    insLine.Parameters.AddWithValue("$ref", refundPaise);
                    insLine.Parameters.AddWithValue("$cond", condition);
                    insLine.Parameters.AddWithValue("$disp", disposition);
                    insLine.Parameters.AddWithValue("$reason", reason);
                    insLine.ExecuteNonQuery();
                }

                // Restock strictly for 'resellable' items onto original non-expired sold lots.
                if (condition == "resellable")
                {
                    if (!allocsBySaleLine.TryGetValue(saleLine.Id, out var saleAllocs) || saleAllocs.Count == 0)
                        throw new InvalidOperationException($"INVALID_RETURN:No original lot allocation found for {saleLine.ProductName}.");

                    var remainingToRestock = qtyMicros;
                    var allocIdx = 0;

                    // Prefer longest-dated non-expired original lot when reversing FEFO deductions.
                    for (var k = saleAllocs.Count - 1; k >= 0 && remainingToRestock > 0; k--)
                    {
                        var srcAlloc = saleAllocs[k];
                        if (!IsSellableExpiry(srcAlloc.ExpiryDate, today))
                            continue;

                        var lotKey = (saleLine.Id, srcAlloc.BatchNumber, srcAlloc.ExpiryDate);
                        var alreadyRestocked = alreadyRestockedBySaleLineLot.GetValueOrDefault(lotKey, 0L);
                        var lotCapacity = checked(srcAlloc.DeductedQtyMicros - alreadyRestocked);
                        if (lotCapacity <= 0) continue;

                        var restockMicros = Math.Min(remainingToRestock, lotCapacity);
                        alreadyRestockedBySaleLineLot[lotKey] = checked(alreadyRestocked + restockMicros);

                        PurchaseStore.UpsertStockBalance(
                            conn,
                            tx,
                            saleLine.ProductId,
                            srcAlloc.BatchNumber,
                            srcAlloc.ExpiryDate,
                            restockMicros,
                            srcAlloc.UnitCostPaise,
                            now);

                        var costValuePaise = PurchaseStore.RoundDivHalfAwayFromZero(
                            (BigInteger)restockMicros * srcAlloc.UnitCostPaise,
                            PurchaseStore.QtyMicrosPerUnit);
                        var movId = "mov-" + Guid.NewGuid().ToString("N")[..12];
                        var srcLineKey = $"{saleLine.Id}|{retLineId}#lot-{allocIdx}";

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
                                  $id, 'sale-return', $pid, $pname, $sku, $unit,
                                  $signedQty, $batch, $exp,
                                  $unitCost, $totVal,
                                  'pos_return', $docId, $srcLine,
                                  $reason, $created
                                );
                                """;
                            insMov.Parameters.AddWithValue("$id", movId);
                            insMov.Parameters.AddWithValue("$pid", saleLine.ProductId);
                            insMov.Parameters.AddWithValue("$pname", saleLine.ProductName);
                            insMov.Parameters.AddWithValue("$sku", saleLine.Sku);
                            insMov.Parameters.AddWithValue("$unit", saleLine.Unit);
                            insMov.Parameters.AddWithValue("$signedQty", restockMicros);
                            insMov.Parameters.AddWithValue("$batch", srcAlloc.BatchNumber);
                            insMov.Parameters.AddWithValue("$exp", srcAlloc.ExpiryDate);
                            insMov.Parameters.AddWithValue("$unitCost", srcAlloc.UnitCostPaise);
                            insMov.Parameters.AddWithValue("$totVal", costValuePaise);
                            insMov.Parameters.AddWithValue("$docId", returnId);
                            insMov.Parameters.AddWithValue("$srcLine", srcLineKey);
                            insMov.Parameters.AddWithValue("$reason", $"POS return {returnNumber}: {reason}");
                            insMov.Parameters.AddWithValue("$created", now);
                            insMov.ExecuteNonQuery();
                        }

                        restockedAllocations.Add(new SaleLineAllocationRecord(
                            movId,
                            retLineId,
                            saleLine.ProductId,
                            srcAlloc.BatchNumber,
                            srcAlloc.ExpiryDate,
                            restockMicros,
                            srcAlloc.UnitCostPaise,
                            costValuePaise));

                        remainingToRestock -= restockMicros;
                        allocIdx += 1;
                    }

                    if (remainingToRestock > 0)
                    {
                        throw new InvalidOperationException(
                            $"INVALID_CONDITION:{saleLine.ProductName}: remaining sold lot is expired or already restocked; mark non-resellable goods as 'expired' or 'spoiled'.");
                    }
                }
            }

            var committed = ReadReturnById(conn, tx, returnId)!;
            return new PostSaleReturnResult(committed, AlreadyCommitted: false, restockedAllocations);
        });
    }

    private sealed record ProductCheckoutMeta(
        string Id,
        string Name,
        string Sku,
        string Unit,
        bool IsActive,
        long UnitPricePaise,
        long PricingBaseQtyMicros);

    private sealed record LotStockRow(
        string BatchNumber,
        string ExpiryDate,
        long QuantityMicros,
        long AvgUnitCostPaise);

    private sealed record FefoLotRead(
        List<LotStockRow> SellableLots,
        long SellableMicros,
        long ExpiredMicros);

    private static ProductCheckoutMeta ReadProductCheckoutMeta(
        SqliteConnection conn,
        SqliteTransaction tx,
        string productId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, name_en, sku, is_active, selling_price, data FROM products WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", productId);
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            throw new InvalidOperationException($"PRODUCT_NOT_FOUND:{productId}");

        var id = r.GetString(0);
        var name = r.GetString(1);
        var sku = r.GetString(2);
        var isActive = r.GetInt64(3) == 1;
        var colPrice = Convert.ToDecimal(r.GetDouble(4), CultureInfo.InvariantCulture);
        var dataJson = r.GetString(5);

        var unit = "kg";
        var effectivePrice = colPrice;
        var pricingBaseQty = 1m;
        var isPrepack = false;

        try
        {
            if (JsonNode.Parse(dataJson) is JsonObject obj)
            {
                if (obj["unit"]?.GetValue<string>() is { Length: > 0 } u)
                    unit = u;
                if (obj["isActive"] is JsonValue actVal && actVal.TryGetValue<bool>(out var activeFlag))
                    isActive = activeFlag;

                var sellMode = obj["sellMode"]?.GetValue<string>() ?? "weight";
                isPrepack = string.Equals(sellMode, "prepack", StringComparison.OrdinalIgnoreCase);

                if (obj["sellingPrice"] is JsonValue sp && TryReadDecimal(sp, out var parsedSp))
                    effectivePrice = parsedSp;

                if (isPrepack)
                {
                    if (obj["pricePerPack"] is JsonValue pp && TryReadDecimal(pp, out var parsedPp))
                        effectivePrice = parsedPp;
                    if (obj["prepackWeight"]?.GetValue<decimal?>() is { } pw &&
                        obj["prepackUnit"]?.GetValue<string>() is { Length: > 0 } pu)
                    {
                        unit = $"{pw.ToString(CultureInfo.InvariantCulture)} {pu}";
                    }
                }
                else if (obj["pricingBaseQty"] is JsonValue pb &&
                         TryReadDecimal(pb, out var parsedBase) &&
                         parsedBase > 0m)
                {
                    pricingBaseQty = parsedBase;
                }
            }
        }
        catch
        {
            // Keep indexed column defaults when JSON lacks optional fields.
        }

        if (effectivePrice < 0m) effectivePrice = 0m;
        var baseQtyMicros = isPrepack
            ? PurchaseStore.QtyMicrosPerUnit
            : Math.Max(1L, PurchaseStore.QtyToMicros(pricingBaseQty));

        return new ProductCheckoutMeta(
            id,
            name,
            sku,
            unit,
            isActive,
            PurchaseStore.RupeesToPaise(effectivePrice),
            baseQtyMicros);
    }

    private static bool TryReadDecimal(JsonValue val, out decimal result)
    {
        if (val.TryGetValue<decimal>(out result)) return true;
        if (val.TryGetValue<double>(out var dbl))
        {
            result = Convert.ToDecimal(dbl);
            return true;
        }
        if (val.TryGetValue<long>(out var l))
        {
            result = l;
            return true;
        }
        result = 0m;
        return false;
    }

    private static FefoLotRead ReadProductLotsFefo(
        SqliteConnection conn,
        SqliteTransaction tx,
        string productId,
        DateOnly today)
    {
        var sellableLots = new List<LotStockRow>();
        long sellableMicros = 0;
        long expiredMicros = 0;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT batch_number, expiry_date, quantity_micros, avg_unit_cost_paise
            FROM stock_balances
            WHERE product_id = $pid AND quantity_micros > 0
            ORDER BY
              CASE WHEN expiry_date = '' THEN 1 ELSE 0 END ASC,
              expiry_date ASC,
              updated_at ASC,
              batch_number ASC,
              rowid ASC;
            """;
        cmd.Parameters.AddWithValue("$pid", productId);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var batch = r.GetString(0);
            var expiry = r.GetString(1);
            var qtyMicros = r.GetInt64(2);
            var avgCost = r.GetInt64(3);

            if (IsSellableExpiry(expiry, today))
            {
                sellableLots.Add(new LotStockRow(batch, expiry, qtyMicros, avgCost));
                sellableMicros = checked(sellableMicros + qtyMicros);
            }
            else
            {
                expiredMicros = checked(expiredMicros + qtyMicros);
            }
        }

        return new FefoLotRead(sellableLots, sellableMicros, expiredMicros);
    }

    private static bool IsSellableExpiry(string expiryDate, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(expiryDate)) return true;
        return DateOnly.TryParseExact(
                   expiryDate.Trim(),
                   "yyyy-MM-dd",
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out var parsed) &&
               parsed >= today;
    }

    private static string BuildInsufficientStockError(
        ProductCheckoutMeta product,
        long requestedMicros,
        long sellableMicros,
        long expiredMicros)
    {
        var expiredNote = expiredMicros > 0
            ? $" ({FormatQty(expiredMicros)} {product.Unit} expired excluded)."
            : ".";
        return $"INSUFFICIENT_STOCK:Insufficient sellable stock for {product.Name}: " +
               $"requested {FormatQty(requestedMicros)} {product.Unit}, " +
               $"available non-expired {FormatQty(sellableMicros)} {product.Unit}{expiredNote}";
    }

    private static string FormatQty(long micros) =>
        ((decimal)micros / PurchaseStore.QtyMicrosPerUnit).ToString("0.###", CultureInfo.InvariantCulture);

    private static string FormatRupees(long paise) =>
        $"Rs {(paise / 100m).ToString("0.00", CultureInfo.InvariantCulture)}";

    private static string NextInvoiceNumber(SqliteConnection conn, SqliteTransaction tx) =>
        NextSequenceNumber(conn, tx, "sale_seq", "WP");

    private static string NextReturnNumber(SqliteConnection conn, SqliteTransaction tx) =>
        NextSequenceNumber(conn, tx, "return_seq", "RET");

    private static string NextSequenceNumber(
        SqliteConnection conn,
        SqliteTransaction tx,
        string metaKey,
        string prefix)
    {
        using var get = conn.CreateCommand();
        get.Transaction = tx;
        get.CommandText = "SELECT value FROM meta WHERE key = $k;";
        get.Parameters.AddWithValue("$k", metaKey);
        var raw = get.ExecuteScalar() as string;
        var current = raw is not null && int.TryParse(raw, out var n) ? n : 0;
        var next = current + 1;

        using var set = conn.CreateCommand();
        set.Transaction = tx;
        set.CommandText =
            "INSERT INTO meta (key, value) VALUES ($k, $v) " +
            "ON CONFLICT(key) DO UPDATE SET value = $v;";
        set.Parameters.AddWithValue("$k", metaKey);
        set.Parameters.AddWithValue("$v", next.ToString(CultureInfo.InvariantCulture));
        set.ExecuteNonQuery();

        return $"{prefix}-{next:D4}";
    }

    private static SaleRecord? ReadSaleByIdempotencyKey(
        SqliteConnection conn,
        SqliteTransaction tx,
        string idempotencyKey)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM sales WHERE idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$key", idempotencyKey);
        var saleId = cmd.ExecuteScalar() as string;
        return saleId is null ? null : ReadSaleById(conn, tx, saleId);
    }

    private static SaleRecord? ReadSaleById(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string saleId)
    {
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT
              id, invoice_number, idempotency_key,
              customer_id, customer_name, discount_percent_bps,
              subtotal_paise, discount_paise, tax_total_paise, grand_total_paise,
              payment_method, received_paise, change_paise,
              status, business_date, created_at
            FROM sales
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", saleId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        var id = r.GetString(0);
        var inv = r.GetString(1);
        var key = r.GetString(2);
        var cid = r.GetString(3);
        var cname = r.GetString(4);
        var discBps = r.GetInt64(5);
        var sub = r.GetInt64(6);
        var disc = r.GetInt64(7);
        var tax = r.GetInt64(8);
        var grand = r.GetInt64(9);
        var method = r.GetString(10);
        var recv = r.GetInt64(11);
        var chg = r.GetInt64(12);
        var status = r.GetString(13);
        var bdate = r.GetString(14);
        var created = r.GetString(15);
        r.Close();

        var lines = new List<SaleLineRecord>();
        using (var lcmd = conn.CreateCommand())
        {
            if (tx is not null) lcmd.Transaction = tx;
            lcmd.CommandText =
                """
                SELECT
                  id, line_index, product_id, product_name, sku, unit,
                  quantity_micros, unit_price_paise, pricing_base_qty_micros, line_total_paise
                FROM sale_lines
                WHERE sale_id = $sid
                ORDER BY line_index ASC;
                """;
            lcmd.Parameters.AddWithValue("$sid", id);
            using var lr = lcmd.ExecuteReader();
            while (lr.Read())
            {
                lines.Add(new SaleLineRecord(
                    lr.GetString(0),
                    lr.GetInt32(1),
                    lr.GetString(2),
                    lr.GetString(3),
                    lr.GetString(4),
                    lr.GetString(5),
                    lr.GetInt64(6),
                    lr.GetInt64(7),
                    lr.GetInt64(8),
                    lr.GetInt64(9)));
            }
        }

        SalePaymentRecord? payment = null;
        using (var pcmd = conn.CreateCommand())
        {
            if (tx is not null) pcmd.Transaction = tx;
            pcmd.CommandText =
                """
                SELECT id, sale_id, method, amount_paise, received_paise, change_paise, status, created_at
                FROM payments
                WHERE sale_id = $sid
                LIMIT 1;
                """;
            pcmd.Parameters.AddWithValue("$sid", id);
            using var pr = pcmd.ExecuteReader();
            if (pr.Read())
            {
                payment = new SalePaymentRecord(
                    pr.GetString(0),
                    pr.GetString(1),
                    pr.GetString(2),
                    pr.GetInt64(3),
                    pr.GetInt64(4),
                    pr.GetInt64(5),
                    pr.GetString(6),
                    pr.GetString(7));
            }
        }

        payment ??= new SalePaymentRecord("pay-fallback", id, method, grand, recv, chg, "recorded", created);

        var allocations = new List<SaleLineAllocationRecord>();
        using (var mcmd = conn.CreateCommand())
        {
            if (tx is not null) mcmd.Transaction = tx;
            mcmd.CommandText =
                """
                SELECT id, source_line_id, product_id, batch_number, expiry_date, signed_qty_micros, unit_cost_paise, total_value_paise
                FROM stock_movements
                WHERE movement_type = 'sale' AND source_type = 'pos_sale' AND source_document_id = $sid
                ORDER BY rowid ASC;
                """;
            mcmd.Parameters.AddWithValue("$sid", id);
            using var mr = mcmd.ExecuteReader();
            while (mr.Read())
            {
                var srcLine = mr.GetString(1);
                var hashIdx = srcLine.IndexOf("#lot-", StringComparison.Ordinal);
                var saleLineId = hashIdx >= 0 ? srcLine[..hashIdx] : srcLine;
                allocations.Add(new SaleLineAllocationRecord(
                    mr.GetString(0),
                    saleLineId,
                    mr.GetString(2),
                    mr.GetString(3),
                    mr.GetString(4),
                    -mr.GetInt64(5),
                    mr.GetInt64(6),
                    -mr.GetInt64(7)));
            }
        }

        return new SaleRecord(
            id, inv, key, cid, cname, discBps, sub, disc, tax, grand,
            method, recv, chg, status, bdate, created, lines, payment, allocations);
    }

    private static bool MatchesSalePayload(
        SaleRecord existing,
        List<PosCheckoutLineInput> items,
        string customerId,
        long discountPercentBps,
        string paymentMethod,
        long requestedReceivedPaise)
    {
        if (!string.Equals(existing.CustomerId, customerId, StringComparison.Ordinal) ||
            existing.DiscountPercentBps != discountPercentBps ||
            !string.Equals(existing.PaymentMethod, paymentMethod, StringComparison.Ordinal) ||
            existing.Lines.Count != items.Count)
        {
            return false;
        }

        if (paymentMethod == "cash" && existing.ReceivedPaise != requestedReceivedPaise)
            return false;

        for (var i = 0; i < items.Count; i++)
        {
            var e = existing.Lines[i];
            var req = items[i];
            if (!string.Equals(e.ProductId, req.ProductId, StringComparison.Ordinal) ||
                e.QuantityMicros != req.QuantityMicros)
            {
                return false;
            }
        }

        return true;
    }

    private static SaleReturnContextRecord? ReadReturnContext(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string saleIdOrInvoice)
    {
        string? saleId;
        using (var find = conn.CreateCommand())
        {
            if (tx is not null) find.Transaction = tx;
            find.CommandText =
                "SELECT id FROM sales WHERE id = $key OR invoice_number = $key COLLATE NOCASE LIMIT 1;";
            find.Parameters.AddWithValue("$key", saleIdOrInvoice);
            saleId = find.ExecuteScalar() as string;
        }

        if (saleId is null) return null;
        var sale = ReadSaleById(conn, tx, saleId);
        if (sale is null) return null;

        var returnedQtyByLine = new Dictionary<string, long>(StringComparer.Ordinal);
        var refundedPaiseByLine = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var agg = conn.CreateCommand())
        {
            if (tx is not null) agg.Transaction = tx;
            agg.CommandText =
                """
                SELECT rl.sale_line_id, COALESCE(SUM(rl.quantity_micros), 0), COALESCE(SUM(rl.refund_paise), 0)
                FROM return_lines rl
                JOIN returns r ON r.id = rl.return_id
                WHERE r.sale_id = $sid
                GROUP BY rl.sale_line_id;
                """;
            agg.Parameters.AddWithValue("$sid", sale.Id);
            using var ar = agg.ExecuteReader();
            while (ar.Read())
            {
                var lineId = ar.GetString(0);
                returnedQtyByLine[lineId] = ar.GetInt64(1);
                refundedPaiseByLine[lineId] = ar.GetInt64(2);
            }
        }

        var netPaidByLine = ComputeNetPaidLinesPaise(sale);
        var lineStates = new List<SaleLineReturnStateRecord>(sale.Lines.Count);
        for (var i = 0; i < sale.Lines.Count; i++)
        {
            var line = sale.Lines[i];
            var netPaid = netPaidByLine[i];
            var returnedQty = returnedQtyByLine.GetValueOrDefault(line.Id, 0L);
            var returnableQty = Math.Max(0L, line.QuantityMicros - returnedQty);
            var refundedPaise = refundedPaiseByLine.GetValueOrDefault(line.Id, 0L);
            var remainingRefund = Math.Max(0L, netPaid - refundedPaise);
            lineStates.Add(new SaleLineReturnStateRecord(
                line,
                netPaid,
                returnedQty,
                returnableQty,
                refundedPaise,
                remainingRefund));
        }

        var returns = new List<SaleReturnRecord>();
        using (var retCmd = conn.CreateCommand())
        {
            if (tx is not null) retCmd.Transaction = tx;
            retCmd.CommandText =
                "SELECT id FROM returns WHERE sale_id = $sid ORDER BY created_at DESC, rowid DESC;";
            retCmd.Parameters.AddWithValue("$sid", sale.Id);
            var returnIds = new List<string>();
            using (var rr = retCmd.ExecuteReader())
            {
                while (rr.Read()) returnIds.Add(rr.GetString(0));
            }
            foreach (var rid in returnIds)
            {
                var rec = ReadReturnById(conn, tx, rid);
                if (rec is not null) returns.Add(rec);
            }
        }

        var totalRefunded = returns.Sum(r => r.TotalRefundPaise);
        var remainingRefundable = Math.Max(0L, sale.GrandTotalPaise - totalRefunded);
        return new SaleReturnContextRecord(sale, lineStates, returns, totalRefunded, remainingRefundable);
    }

    private static long[] ComputeNetPaidLinesPaise(SaleRecord sale)
    {
        var count = sale.Lines.Count;
        var result = new long[count];
        if (count == 0) return result;

        var gross = sale.Lines.Select(l => l.LineTotalPaise).ToArray();
        var lineDiscounts = AllocateProportionally(gross, sale.DiscountPaise);
        var discountedBases = new long[count];
        for (var i = 0; i < count; i++)
            discountedBases[i] = Math.Max(0L, gross[i] - lineDiscounts[i]);

        var lineTaxes = AllocateProportionally(discountedBases, sale.TaxTotalPaise);
        for (var i = 0; i < count; i++)
            result[i] = checked(discountedBases[i] + lineTaxes[i]);

        return result;
    }

    private static long[] AllocateProportionally(long[] weights, long totalAmount)
    {
        var n = weights.Length;
        var shares = new long[n];
        if (n == 0 || totalAmount <= 0) return shares;

        long weightSum = 0;
        foreach (var w in weights) weightSum = checked(weightSum + Math.Max(0L, w));
        if (weightSum <= 0) return shares;

        var remainders = new (int Index, BigInteger Rem)[n];
        long allocated = 0;
        for (var i = 0; i < n; i++)
        {
            var w = Math.Max(0L, weights[i]);
            var exact = (BigInteger)totalAmount * w;
            var share = (long)BigInteger.DivRem(exact, weightSum, out var rem);
            shares[i] = share;
            allocated += share;
            remainders[i] = (i, rem);
        }

        var leftover = totalAmount - allocated;
        Array.Sort(remainders, (a, b) =>
        {
            var cmp = b.Rem.CompareTo(a.Rem);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        for (var i = 0; i < remainders.Length && leftover > 0; i++)
        {
            shares[remainders[i].Index] += 1;
            leftover -= 1;
        }
        return shares;
    }

    private static string ReadSalePaymentMethod(SqliteConnection conn, SqliteTransaction tx, string saleId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT payment_method FROM sales WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", saleId);
        return cmd.ExecuteScalar() as string ?? "cash";
    }

    private static SaleReturnRecord? ReadReturnByIdempotencyKey(
        SqliteConnection conn,
        SqliteTransaction tx,
        string idempotencyKey)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM returns WHERE idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$key", idempotencyKey);
        var id = cmd.ExecuteScalar() as string;
        return id is null ? null : ReadReturnById(conn, tx, id);
    }

    private static SaleReturnRecord? ReadReturnById(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string returnId)
    {
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT
              r.id, r.return_number, r.sale_id, s.invoice_number, s.customer_name,
              r.idempotency_key, r.refund_method, r.total_refund_paise, r.business_date, r.created_at
            FROM returns r
            JOIN sales s ON s.id = r.sale_id
            WHERE r.id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", returnId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        var id = r.GetString(0);
        var retNum = r.GetString(1);
        var saleId = r.GetString(2);
        var invNum = r.GetString(3);
        var custName = r.GetString(4);
        var idemKey = r.GetString(5);
        var method = r.GetString(6);
        var totalRefund = r.GetInt64(7);
        var bdate = r.GetString(8);
        var created = r.GetString(9);
        r.Close();

        var lines = new List<SaleReturnLineRecord>();
        using (var lcmd = conn.CreateCommand())
        {
            if (tx is not null) lcmd.Transaction = tx;
            lcmd.CommandText =
                """
                SELECT
                  id, line_index, sale_line_id, product_id, product_name, sku, unit,
                  quantity_micros, unit_price_paise, refund_paise, condition, disposition, reason
                FROM return_lines
                WHERE return_id = $rid
                ORDER BY line_index ASC;
                """;
            lcmd.Parameters.AddWithValue("$rid", id);
            using var lr = lcmd.ExecuteReader();
            while (lr.Read())
            {
                lines.Add(new SaleReturnLineRecord(
                    lr.GetString(0),
                    lr.GetInt32(1),
                    lr.GetString(2),
                    lr.GetString(3),
                    lr.GetString(4),
                    lr.GetString(5),
                    lr.GetString(6),
                    lr.GetInt64(7),
                    lr.GetInt64(8),
                    lr.GetInt64(9),
                    lr.GetString(10),
                    lr.GetString(11),
                    lr.GetString(12)));
            }
        }

        return new SaleReturnRecord(
            id, retNum, saleId, invNum, custName, idemKey, method, totalRefund, bdate, created, lines);
    }

    private static Dictionary<(string SaleLineId, string BatchNumber, string ExpiryDate), long>
        ReadAlreadyRestockedBySaleLineLot(
            SqliteConnection conn,
            SqliteTransaction tx,
            string saleId)
    {
        var map = new Dictionary<(string, string, string), long>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT m.source_line_id, m.batch_number, m.expiry_date, m.signed_qty_micros
            FROM stock_movements m
            JOIN returns r ON r.id = m.source_document_id
            WHERE m.movement_type = 'sale-return'
              AND m.source_type = 'pos_return'
              AND r.sale_id = $sid;
            """;
        cmd.Parameters.AddWithValue("$sid", saleId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var srcLine = r.GetString(0);
            var barIdx = srcLine.IndexOf('|', StringComparison.Ordinal);
            if (barIdx <= 0) continue;
            var saleLineId = srcLine[..barIdx];
            var batch = r.GetString(1);
            var exp = r.GetString(2);
            var qty = r.GetInt64(3);
            var key = (saleLineId, batch, exp);
            map[key] = checked(map.GetValueOrDefault(key, 0L) + qty);
        }
        return map;
    }

    private static List<SaleLineAllocationRecord> ReadReturnStockAllocations(
        SqliteConnection conn,
        SqliteTransaction tx,
        string returnId)
    {
        var list = new List<SaleLineAllocationRecord>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT id, source_line_id, product_id, batch_number, expiry_date, signed_qty_micros, unit_cost_paise, total_value_paise
            FROM stock_movements
            WHERE movement_type = 'sale-return' AND source_type = 'pos_return' AND source_document_id = $rid
            ORDER BY rowid ASC;
            """;
        cmd.Parameters.AddWithValue("$rid", returnId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var src = r.GetString(1);
            var barIdx = src.IndexOf('|', StringComparison.Ordinal);
            var hashIdx = src.IndexOf("#lot-", StringComparison.Ordinal);
            var start = barIdx >= 0 ? barIdx + 1 : 0;
            var len = hashIdx >= start ? hashIdx - start : src.Length - start;
            var retLineId = src.Substring(start, len);
            list.Add(new SaleLineAllocationRecord(
                r.GetString(0),
                retLineId,
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetInt64(5),
                r.GetInt64(6),
                r.GetInt64(7)));
        }
        return list;
    }

    private static bool MatchesReturnPayload(
        SaleReturnRecord existing,
        string refundMethod,
        List<SaleReturnLineInput> lines)
    {
        if (!string.Equals(existing.RefundMethod, refundMethod, StringComparison.Ordinal) ||
            existing.Lines.Count != lines.Count)
        {
            return false;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var e = existing.Lines[i];
            var req = lines[i];
            if (!string.Equals(e.SaleLineId, req.SaleLineId, StringComparison.Ordinal) ||
                e.QuantityMicros != req.QuantityMicros ||
                !string.Equals(e.Condition, req.Condition, StringComparison.Ordinal) ||
                !string.Equals(e.Reason, req.Reason, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}
