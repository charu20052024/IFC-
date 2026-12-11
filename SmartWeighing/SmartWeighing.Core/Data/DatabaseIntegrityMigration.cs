using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed class DatabaseIntegrityMigration
{
    public const string MigrationVersion011 = "011_database_integrity_protections";

    public static void EnsureMigration011(SqliteDatabase db)
    {
        ArgumentNullException.ThrowIfNull(db);

        db.Write((conn, tx) =>
        {
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText =
                "SELECT 1 FROM schema_migrations WHERE version = $version;";
            check.Parameters.AddWithValue("$version", MigrationVersion011);
            if (check.ExecuteScalar() is not null)
                return;

            ValidatePreconditions(conn, tx);

            using var trigger = conn.CreateCommand();
            trigger.Transaction = tx;
            trigger.CommandText =
                """
                CREATE TRIGGER IF NOT EXISTS trg_stock_movements_no_accounting_update
                BEFORE UPDATE ON stock_movements
                WHEN
                    NEW.id IS NOT OLD.id
                 OR NEW.movement_type IS NOT OLD.movement_type
                 OR NEW.product_id IS NOT OLD.product_id
                 OR NEW.product_name IS NOT OLD.product_name
                 OR NEW.sku IS NOT OLD.sku
                 OR NEW.unit IS NOT OLD.unit
                 OR NEW.signed_qty_micros IS NOT OLD.signed_qty_micros
                 OR NEW.batch_number IS NOT OLD.batch_number
                 OR NEW.expiry_date IS NOT OLD.expiry_date
                 OR NEW.unit_cost_paise IS NOT OLD.unit_cost_paise
                 OR NEW.total_value_paise IS NOT OLD.total_value_paise
                 OR NEW.source_type IS NOT OLD.source_type
                 OR NEW.source_document_id IS NOT OLD.source_document_id
                 OR NEW.source_line_id IS NOT OLD.source_line_id
                 OR NEW.reason IS NOT OLD.reason
                 OR NEW.created_at IS NOT OLD.created_at
                BEGIN
                    SELECT RAISE(ABORT, 'STOCK_MOVEMENT_ACCOUNTING_FIELDS_IMMUTABLE');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_stock_movements_no_delete
                BEFORE DELETE ON stock_movements
                BEGIN
                    SELECT RAISE(ABORT, 'STOCK_MOVEMENT_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_sales_no_accounting_update
                BEFORE UPDATE ON sales
                WHEN
                    NEW.id IS NOT OLD.id
                 OR NEW.invoice_number IS NOT OLD.invoice_number
                 OR NEW.idempotency_key IS NOT OLD.idempotency_key
                 OR NEW.customer_id IS NOT OLD.customer_id
                 OR NEW.customer_name IS NOT OLD.customer_name
                 OR NEW.discount_percent_bps IS NOT OLD.discount_percent_bps
                 OR NEW.subtotal_paise IS NOT OLD.subtotal_paise
                 OR NEW.discount_paise IS NOT OLD.discount_paise
                 OR NEW.tax_total_paise IS NOT OLD.tax_total_paise
                 OR NEW.grand_total_paise IS NOT OLD.grand_total_paise
                 OR NEW.payment_method IS NOT OLD.payment_method
                 OR NEW.received_paise IS NOT OLD.received_paise
                 OR NEW.change_paise IS NOT OLD.change_paise
                 OR NEW.status IS NOT OLD.status
                 OR NEW.business_date IS NOT OLD.business_date
                 OR NEW.created_at IS NOT OLD.created_at
                 OR NEW.shift_id IS NOT OLD.shift_id
                BEGIN
                    SELECT RAISE(ABORT, 'SALE_ACCOUNTING_FIELDS_IMMUTABLE');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_sales_no_delete
                BEFORE DELETE ON sales
                BEGIN
                    SELECT RAISE(ABORT, 'SALE_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_sale_lines_no_update
                BEFORE UPDATE ON sale_lines
                BEGIN
                    SELECT RAISE(ABORT, 'SALE_LINE_UPDATE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_sale_lines_no_delete
                BEFORE DELETE ON sale_lines
                BEGIN
                    SELECT RAISE(ABORT, 'SALE_LINE_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_payments_no_update
                BEFORE UPDATE ON payments
                BEGIN
                    SELECT RAISE(ABORT, 'PAYMENT_UPDATE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_payments_no_delete
                BEFORE DELETE ON payments
                BEGIN
                    SELECT RAISE(ABORT, 'PAYMENT_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchases_status_transition
                BEFORE UPDATE ON purchases
                WHEN NOT (
                    (OLD.status = 'draft' AND NEW.status IN ('draft', 'received', 'cancelled'))
                 OR (OLD.status = 'received' AND NEW.status = 'received')
                 OR (OLD.status = 'cancelled' AND NEW.status = 'cancelled')
                )
                BEGIN
                    SELECT RAISE(ABORT, 'PURCHASE_INVALID_STATUS_TRANSITION');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchases_draft_posting_fields
                BEFORE UPDATE ON purchases
                WHEN OLD.status = 'draft'
                 AND NEW.status IN ('received', 'cancelled')
                 AND (
                     NEW.receipt_number IS NOT OLD.receipt_number
                  OR NEW.supplier_id IS NOT OLD.supplier_id
                  OR NEW.supplier_invoice_no IS NOT OLD.supplier_invoice_no
                  OR NEW.invoice_date IS NOT OLD.invoice_date
                  OR NEW.received_date IS NOT OLD.received_date
                  OR NEW.purchase_order_ref IS NOT OLD.purchase_order_ref
                  OR NEW.notes IS NOT OLD.notes
                  OR NEW.tax_mode IS NOT OLD.tax_mode
                  OR NEW.discount_paise IS NOT OLD.discount_paise
                  OR NEW.subtotal_paise IS NOT OLD.subtotal_paise
                  OR NEW.tax_total_paise IS NOT OLD.tax_total_paise
                  OR NEW.grand_total_paise IS NOT OLD.grand_total_paise
                  OR NEW.created_at IS NOT OLD.created_at
                 )
                BEGIN
                    SELECT RAISE(ABORT, 'PURCHASE_POSTING_FIELDS_IMMUTABLE');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchases_no_posted_update
                BEFORE UPDATE ON purchases
                WHEN OLD.status IN ('received', 'cancelled')
                 AND (
                     NEW.receipt_number IS NOT OLD.receipt_number
                  OR NEW.supplier_id IS NOT OLD.supplier_id
                  OR NEW.supplier_invoice_no IS NOT OLD.supplier_invoice_no
                  OR NEW.invoice_date IS NOT OLD.invoice_date
                  OR NEW.received_date IS NOT OLD.received_date
                  OR NEW.purchase_order_ref IS NOT OLD.purchase_order_ref
                  OR NEW.notes IS NOT OLD.notes
                  OR NEW.tax_mode IS NOT OLD.tax_mode
                  OR NEW.discount_paise IS NOT OLD.discount_paise
                  OR NEW.subtotal_paise IS NOT OLD.subtotal_paise
                  OR NEW.tax_total_paise IS NOT OLD.tax_total_paise
                  OR NEW.grand_total_paise IS NOT OLD.grand_total_paise
                  OR NEW.created_at IS NOT OLD.created_at
                 )
                BEGIN
                    SELECT RAISE(ABORT, 'POSTED_PURCHASE_FIELDS_IMMUTABLE');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchases_no_posted_delete
                BEFORE DELETE ON purchases
                WHEN OLD.status IN ('received', 'cancelled')
                BEGIN
                    SELECT RAISE(ABORT, 'POSTED_PURCHASE_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchase_lines_insert_draft_only
                BEFORE INSERT ON purchase_lines
                WHEN NOT EXISTS (
                    SELECT 1 FROM purchases
                    WHERE id = NEW.purchase_id AND status = 'draft'
                )
                BEGIN
                    SELECT RAISE(ABORT, 'PURCHASE_LINE_CHANGE_REQUIRES_DRAFT');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchase_lines_update_draft_only
                BEFORE UPDATE ON purchase_lines
                WHEN NOT EXISTS (
                    SELECT 1 FROM purchases
                    WHERE id = OLD.purchase_id AND status = 'draft'
                )
                 OR NOT EXISTS (
                    SELECT 1 FROM purchases
                    WHERE id = NEW.purchase_id AND status = 'draft'
                )
                BEGIN
                    SELECT RAISE(ABORT, 'PURCHASE_LINE_CHANGE_REQUIRES_DRAFT');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_purchase_lines_delete_draft_only
                BEFORE DELETE ON purchase_lines
                WHEN NOT EXISTS (
                    SELECT 1 FROM purchases
                    WHERE id = OLD.purchase_id AND status = 'draft'
                )
                BEGIN
                    SELECT RAISE(ABORT, 'PURCHASE_LINE_DELETE_REQUIRES_DRAFT');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_returns_no_accounting_update
                BEFORE UPDATE ON returns
                WHEN
                    NEW.id IS NOT OLD.id
                 OR NEW.return_number IS NOT OLD.return_number
                 OR NEW.sale_id IS NOT OLD.sale_id
                 OR NEW.idempotency_key IS NOT OLD.idempotency_key
                 OR NEW.refund_method IS NOT OLD.refund_method
                 OR NEW.total_refund_paise IS NOT OLD.total_refund_paise
                 OR NEW.business_date IS NOT OLD.business_date
                 OR NEW.created_at IS NOT OLD.created_at
                 OR NEW.shift_id IS NOT OLD.shift_id
                BEGIN
                    SELECT RAISE(ABORT, 'RETURN_ACCOUNTING_FIELDS_IMMUTABLE');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_returns_no_delete
                BEFORE DELETE ON returns
                BEGIN
                    SELECT RAISE(ABORT, 'RETURN_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_return_lines_no_update
                BEFORE UPDATE ON return_lines
                BEGIN
                    SELECT RAISE(ABORT, 'RETURN_LINE_UPDATE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_return_lines_no_delete
                BEFORE DELETE ON return_lines
                BEGIN
                    SELECT RAISE(ABORT, 'RETURN_LINE_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_carts_status_transition
                BEFORE UPDATE ON carts
                WHEN NOT (
                    (OLD.status = 'held' AND NEW.status IN ('held', 'completed', 'discarded'))
                 OR (OLD.status = 'completed' AND NEW.status = 'completed')
                 OR (OLD.status = 'discarded' AND NEW.status = 'discarded')
                )
                BEGIN
                    SELECT RAISE(ABORT, 'HELD_BILL_INVALID_STATUS_TRANSITION');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_carts_no_completed_mutation
                BEFORE UPDATE ON carts
                WHEN OLD.status IN ('completed', 'discarded')
                 AND (
                     NEW.id IS NOT OLD.id
                  OR NEW.hold_number IS NOT OLD.hold_number
                  OR NEW.idempotency_key IS NOT OLD.idempotency_key
                  OR NEW.customer_id IS NOT OLD.customer_id
                  OR NEW.customer_name IS NOT OLD.customer_name
                  OR NEW.discount_percent_bps IS NOT OLD.discount_percent_bps
                  OR NEW.payment_method IS NOT OLD.payment_method
                  OR NEW.note IS NOT OLD.note
                  OR NEW.status IS NOT OLD.status
                  OR NEW.version IS NOT OLD.version
                  OR NEW.converted_sale_id IS NOT OLD.converted_sale_id
                  OR NEW.business_date IS NOT OLD.business_date
                  OR NEW.created_at IS NOT OLD.created_at
                  OR NEW.updated_at IS NOT OLD.updated_at
                 )
                BEGIN
                    SELECT RAISE(ABORT, 'COMPLETED_HELD_BILL_MUTATION_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_carts_no_delete
                BEFORE DELETE ON carts
                BEGIN
                    SELECT RAISE(ABORT, 'HELD_BILL_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_cart_lines_insert_held_only
                BEFORE INSERT ON cart_lines
                WHEN NOT EXISTS (
                    SELECT 1 FROM carts
                    WHERE id = NEW.cart_id AND status = 'held'
                )
                BEGIN
                    SELECT RAISE(ABORT, 'CART_LINE_CHANGE_REQUIRES_HELD_STATUS');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_cart_lines_update_held_only
                BEFORE UPDATE ON cart_lines
                WHEN NOT EXISTS (
                    SELECT 1 FROM carts
                    WHERE id = OLD.cart_id AND status = 'held'
                )
                 OR NOT EXISTS (
                    SELECT 1 FROM carts
                    WHERE id = NEW.cart_id AND status = 'held'
                )
                BEGIN
                    SELECT RAISE(ABORT, 'CART_LINE_CHANGE_REQUIRES_HELD_STATUS');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_cart_lines_delete_held_only
                BEFORE DELETE ON cart_lines
                WHEN NOT EXISTS (
                    SELECT 1 FROM carts
                    WHERE id = OLD.cart_id AND status = 'held'
                )
                BEGIN
                    SELECT RAISE(ABORT, 'CART_LINE_DELETE_REQUIRES_HELD_STATUS');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_shifts_status_transition
                BEFORE UPDATE ON shifts
                WHEN NOT (
                    (OLD.status = 'open' AND NEW.status IN ('open', 'closed'))
                 OR (OLD.status = 'closed' AND NEW.status = 'closed')
                )
                BEGIN
                    SELECT RAISE(ABORT, 'SHIFT_INVALID_STATUS_TRANSITION');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_shifts_no_closed_mutation
                BEFORE UPDATE ON shifts
                WHEN OLD.status = 'closed'
                 AND (
                     NEW.shift_number IS NOT OLD.shift_number
                  OR NEW.open_idempotency_key IS NOT OLD.open_idempotency_key
                  OR NEW.close_idempotency_key IS NOT OLD.close_idempotency_key
                  OR NEW.opened_by IS NOT OLD.opened_by
                  OR NEW.opening_cash_paise IS NOT OLD.opening_cash_paise
                  OR NEW.opening_note IS NOT OLD.opening_note
                  OR NEW.status IS NOT OLD.status
                  OR NEW.version IS NOT OLD.version
                  OR NEW.cash_sales_paise IS NOT OLD.cash_sales_paise
                  OR NEW.upi_sales_paise IS NOT OLD.upi_sales_paise
                  OR NEW.card_sales_paise IS NOT OLD.card_sales_paise
                  OR NEW.cash_refunds_paise IS NOT OLD.cash_refunds_paise
                  OR NEW.upi_refunds_paise IS NOT OLD.upi_refunds_paise
                  OR NEW.card_refunds_paise IS NOT OLD.card_refunds_paise
                  OR NEW.cash_in_paise IS NOT OLD.cash_in_paise
                  OR NEW.cash_out_paise IS NOT OLD.cash_out_paise
                  OR NEW.expected_cash_paise IS NOT OLD.expected_cash_paise
                  OR NEW.counted_cash_paise IS NOT OLD.counted_cash_paise
                  OR NEW.discrepancy_paise IS NOT OLD.discrepancy_paise
                  OR NEW.closing_note IS NOT OLD.closing_note
                  OR NEW.business_date IS NOT OLD.business_date
                  OR NEW.opened_at IS NOT OLD.opened_at
                  OR NEW.closed_at IS NOT OLD.closed_at
                  OR NEW.terminal_id IS NOT OLD.terminal_id
                 )
                BEGIN
                    SELECT RAISE(ABORT, 'CLOSED_SHIFT_MUTATION_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_shifts_no_delete
                BEFORE DELETE ON shifts
                BEGIN
                    SELECT RAISE(ABORT, 'SHIFT_DELETE_PROHIBITED');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_cash_movements_no_accounting_update
                BEFORE UPDATE ON cash_movements
                WHEN
                    NEW.id IS NOT OLD.id
                 OR NEW.shift_id IS NOT OLD.shift_id
                 OR NEW.idempotency_key IS NOT OLD.idempotency_key
                 OR NEW.movement_type IS NOT OLD.movement_type
                 OR NEW.amount_paise IS NOT OLD.amount_paise
                 OR NEW.reason IS NOT OLD.reason
                 OR NEW.created_at IS NOT OLD.created_at
                BEGIN
                    SELECT RAISE(ABORT, 'CASH_MOVEMENT_ACCOUNTING_FIELDS_IMMUTABLE');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_cash_movements_no_delete
                BEFORE DELETE ON cash_movements
                BEGIN
                    SELECT RAISE(ABORT, 'CASH_MOVEMENT_DELETE_PROHIBITED');
                END;
                """;
            trigger.ExecuteNonQuery();

            db.RecordMigration(MigrationVersion011, tx);
        });
    }

    private static void ValidatePreconditions(
        SqliteConnection conn,
        SqliteTransaction tx)
    {
        var requiredTables = new[]
        {
            "stock_movements", "sales", "sale_lines", "payments",
            "purchases", "purchase_lines", "returns", "return_lines",
            "carts", "cart_lines", "shifts", "cash_movements"
        };

        foreach (var table in requiredTables)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
            cmd.Parameters.AddWithValue("$name", table);
            if (Convert.ToInt64(cmd.ExecuteScalar()) != 1)
                throw new InvalidOperationException(
                    $"MIGRATION_011_PRECONDITION:Required table '{table}' is missing.");
        }

        using var migration = conn.CreateCommand();
        migration.Transaction = tx;
        migration.CommandText =
            "SELECT COUNT(*) FROM schema_migrations WHERE version = '010_product_selling_price_paise';";
        if (Convert.ToInt64(migration.ExecuteScalar()) != 1)
            throw new InvalidOperationException(
                "MIGRATION_011_PRECONDITION:Migration 010 must be applied first.");
    }
}
