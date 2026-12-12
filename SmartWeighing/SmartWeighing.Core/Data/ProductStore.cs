using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Local SQLite catalogue store. Full product documents live as JSON; indexed
/// columns enforce unique SKU / PLU / barcode. Codes are allocated from
/// monotonic sequences inside a transaction so they are never reused — even
/// after a delete — and concurrent creates cannot collide.
/// </summary>
public sealed class ProductStore : IDisposable
{
    public const string MigrationVersion010 = "010_product_selling_price_paise";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Scale-friendly PLU window: 4 digits, 1000–9999.</summary>
    public const int PluMin = 1000;
    public const int PluMax = 9999;

    private static readonly Dictionary<string, string> CategoryPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Vegetables"] = "VEG",
        ["Fruits"] = "FRU",
        ["Groceries"] = "GRC",
        ["Dairy"] = "DAI",
        ["Dry Fruits"] = "DRY",
        ["Beverages"] = "BEV",
    };

    /// <summary>PLU band per category: Fruits → 2000+n (2001, 2002, …).</summary>
    private static readonly Dictionary<string, int> CategoryPluBases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Vegetables"] = 1000,
        ["Fruits"] = 2000,
        ["Groceries"] = 3000,
        ["Dry Fruits"] = 4000,
        ["Dairy"] = 5000,
        ["Bakery"] = 6000,
        ["Meat"] = 7000,
        ["Beverages"] = 8000,
    };

    private readonly SqliteDatabase _db;
    private readonly bool _ownsDatabase;
    private readonly string _dbPath;
    private readonly SqliteConnection _keepAlive;
    private readonly object _gate;
    private readonly Func<DateOnly> _todayProvider;

    public ProductStore()
        : this(new SqliteDatabase(), ownsDatabase: true)
    {
    }

    public ProductStore(
        SqliteDatabase db,
        bool ownsDatabase = false,
        Func<DateOnly>? todayProvider = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _ownsDatabase = ownsDatabase;
        _dbPath = db.DatabasePath;
        _keepAlive = db.Connection;
        _gate = db.Gate;
        _todayProvider = todayProvider ?? (() => DateOnly.FromDateTime(DateTime.Now));

        lock (_gate)
        {
            EnsureSchema(_keepAlive);
            db.RecordMigration("001_products_baseline");
            SeedSequencesFromExisting(_keepAlive);
            EnsureMigration010();
        }
    }

    public string DatabasePath => _dbPath;

    private static void EnsureSchema(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS products (
              id            TEXT PRIMARY KEY,
              internal_id   TEXT NOT NULL UNIQUE,
              sku           TEXT NOT NULL,
              plu           TEXT NOT NULL,
              name_en       TEXT NOT NULL,
              category      TEXT NOT NULL,
              sell_mode     TEXT NOT NULL,
              is_active     INTEGER NOT NULL DEFAULT 1,
              selling_price REAL NOT NULL DEFAULT 0,
              data          TEXT NOT NULL,
              created_at    TEXT NOT NULL,
              updated_at    TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_products_sku ON products(sku COLLATE NOCASE);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_products_plu ON products(plu);
            CREATE INDEX IF NOT EXISTS ix_products_name ON products(name_en);
            CREATE INDEX IF NOT EXISTS ix_products_category ON products(category);

            CREATE TABLE IF NOT EXISTS product_barcodes (
              barcode     TEXT PRIMARY KEY COLLATE NOCASE,
              product_id  TEXT NOT NULL,
              CONSTRAINT fk_barcode_product FOREIGN KEY (product_id)
                REFERENCES products(id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS ix_barcodes_product ON product_barcodes(product_id);

            CREATE TABLE IF NOT EXISTS meta (
              key   TEXT PRIMARY KEY,
              value TEXT NOT NULL
            );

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

    private void EnsureMigration010()
    {
        _db.Write((conn, tx) =>
        {
            using var check = conn.CreateCommand();
            check.Transaction = tx;
            check.CommandText =
                "SELECT 1 FROM schema_migrations WHERE version = $version;";
            check.Parameters.AddWithValue("$version", MigrationVersion010);
            if (check.ExecuteScalar() is not null)
                return;

            if (!HasColumn(conn, "products", "selling_price_paise", tx))
            {
                using var alter = conn.CreateCommand();
                alter.Transaction = tx;
                alter.CommandText =
                    "ALTER TABLE products ADD COLUMN selling_price_paise INTEGER;";
                alter.ExecuteNonQuery();

                using var constraint = conn.CreateCommand();
                constraint.Transaction = tx;
                constraint.CommandText =
                    """
                    CREATE TRIGGER IF NOT EXISTS trg_products_selling_price_paise_nonnegative
                    BEFORE INSERT ON products
                    WHEN NEW.selling_price_paise IS NOT NULL
                      AND NEW.selling_price_paise < 0
                    BEGIN
                        SELECT RAISE(ABORT, 'INVALID_SELLING_PRICE_PAISE');
                    END;

                    CREATE TRIGGER IF NOT EXISTS trg_products_selling_price_paise_update_nonnegative
                    BEFORE UPDATE OF selling_price_paise ON products
                    WHEN NEW.selling_price_paise IS NOT NULL
                      AND NEW.selling_price_paise < 0
                    BEGIN
                        SELECT RAISE(ABORT, 'INVALID_SELLING_PRICE_PAISE');
                    END;
                    """;
                constraint.ExecuteNonQuery();
            }

            using var rows = conn.CreateCommand();
            rows.Transaction = tx;
            rows.CommandText =
                """
                SELECT id, sku, selling_price, data
                FROM products
                ORDER BY id;
                """;

            var conflicts = new List<string>();
            using (var reader = rows.ExecuteReader())
            {
                while (reader.Read())
                {
                    var productId = reader.GetString(0);
                    var sku = reader.GetString(1);
                    decimal? realPrice = null;
                    if (!reader.IsDBNull(2))
                    {
                        var realText = reader.GetDouble(2).ToString("R", CultureInfo.InvariantCulture);
                        if (!decimal.TryParse(
                                realText,
                                NumberStyles.AllowLeadingSign |
                                NumberStyles.AllowDecimalPoint |
                                NumberStyles.AllowExponent,
                                CultureInfo.InvariantCulture,
                                out var parsedReal))
                        {
                            conflicts.Add($"INVALID_REAL_PRICE:{productId}:{sku}");
                            continue;
                        }
                        realPrice = parsedReal;
                    }

                    long? jsonPaise = null;
                    long? realPaise = null;
                    var jsonPresent = false;
                    var jsonValid = true;

                    try
                    {
                        var dataJson = reader.GetString(3);
                        if (JsonNode.Parse(dataJson) is JsonObject data)
                        {
                            if (data.ContainsKey("sellingPrice"))
                            {
                                jsonPresent = true;
                                var jsonPrice = data["sellingPrice"];
                                if (jsonPrice is JsonValue jsonValue)
                                {
                                    if (jsonValue.TryGetValue<decimal>(out var decimalPrice))
                                    {
                                        if (decimalPrice < 0m)
                                            jsonValid = false;
                                        else
                                        {
                                            try
                                            {
                                                jsonPaise = PurchaseStore.RupeesToPaise(decimalPrice);
                                            }
                                            catch (OverflowException)
                                            {
                                                jsonValid = false;
                                            }
                                        }
                                    }
                                    else if (jsonValue.TryGetValue<double>(out var doublePrice))
                                    {
                                        if (!double.IsFinite(doublePrice) || doublePrice < 0d)
                                            jsonValid = false;
                                        else
                                        {
                                            var decimalText = doublePrice.ToString("R", CultureInfo.InvariantCulture);
                                            if (!decimal.TryParse(
                                                    decimalText,
                                                    NumberStyles.AllowLeadingSign |
                                                    NumberStyles.AllowDecimalPoint |
                                                    NumberStyles.AllowExponent,
                                                    CultureInfo.InvariantCulture,
                                                    out var parsedDoubleDecimal))
                                            {
                                                jsonValid = false;
                                            }
                                            else
                                            {
                                                try
                                                {
                                                    jsonPaise = PurchaseStore.RupeesToPaise(parsedDoubleDecimal);
                                                }
                                                catch (OverflowException)
                                                {
                                                    jsonValid = false;
                                                }
                                            }
                                        }
                                    }
                                    else
                                    {
                                        jsonValid = false;
                                    }
                                }
                                else
                                {
                                    jsonValid = false;
                                }
                            }
                        }
                        else
                        {
                            jsonValid = false;
                        }
                    }
                    catch (Exception ex) when (
                        ex is JsonException ||
                        ex is FormatException ||
                        ex is InvalidOperationException)
                    {
                        jsonValid = false;
                    }

                    if (!jsonValid)
                    {
                        conflicts.Add(
                            $"INVALID_JSON_OR_PRICE:{productId}:{sku}");
                        continue;
                    }

                    if (realPrice.HasValue)
                    {
                        if (realPrice.Value < 0m)
                        {
                            conflicts.Add(
                                $"INVALID_REAL_PRICE:{productId}:{sku}");
                            continue;
                        }

                        try
                        {
                            realPaise = PurchaseStore.RupeesToPaise(realPrice.Value);
                        }
                        catch (OverflowException)
                        {
                            conflicts.Add(
                                $"OVERFLOW_REAL_PRICE:{productId}:{sku}");
                            continue;
                        }
                    }

                    long resolvedPaise;
                    if (jsonPresent && jsonPaise.HasValue && realPaise.HasValue)
                    {
                        if (jsonPaise.Value != realPaise.Value)
                        {
                            conflicts.Add(
                                $"PRICE_CONFLICT:{productId}:{sku}:json={jsonPaise.Value}:real={realPaise.Value}");
                            continue;
                        }
                        resolvedPaise = jsonPaise.Value;
                    }
                    else if (jsonPresent && jsonPaise.HasValue)
                    {
                        resolvedPaise = jsonPaise.Value;
                    }
                    else if (!jsonPresent && realPaise.HasValue)
                    {
                        resolvedPaise = realPaise.Value;
                    }
                    else
                    {
                        conflicts.Add(
                            $"MISSING_PRICE:{productId}:{sku}");
                        continue;
                    }

                    using var update = conn.CreateCommand();
                    update.Transaction = tx;
                    update.CommandText =
                        """
                        UPDATE products
                        SET selling_price_paise = $paise
                        WHERE id = $id
                          AND selling_price_paise IS NULL;
                        """;
                    update.Parameters.AddWithValue("$paise", resolvedPaise);
                    update.Parameters.AddWithValue("$id", productId);
                    update.ExecuteNonQuery();
                }
            }

            if (conflicts.Count > 0)
                throw new InvalidOperationException(
                    $"PRICE_MIGRATION_010_CONFLICT:" +
                    string.Join("|", conflicts));

            using var missing = conn.CreateCommand();
            missing.Transaction = tx;
            missing.CommandText =
                """
                SELECT COUNT(*)
                FROM products
                WHERE selling_price_paise IS NULL;
                """;
            var missingCount = Convert.ToInt64(missing.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (missingCount != 0)
                throw new InvalidOperationException(
                    $"PRICE_MIGRATION_010_CONFLICT:{missingCount} products have no backfilled paise price.");

            _db.RecordMigration(MigrationVersion010, tx);
        });
    }

    /// <summary>
    /// One-time: bump sequences past any codes already in the catalogue so a
    /// migration never reissues a live SKU/PLU. Deleted codes stay burned.
    /// </summary>
    private void SeedSequencesFromExisting(SqliteConnection conn)
    {
        lock (_gate)
        {
            using var tx = conn.BeginTransaction();

            var maxSku = 0;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT sku FROM products;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var m = System.Text.RegularExpressions.Regex.Match(r.GetString(0), @"-(\d+)\s*$");
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > maxSku)
                        maxSku = n;
                }
            }

            var maxPlu = PluMin - 1;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT plu FROM products;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (int.TryParse(r.GetString(0).Trim(), out var n) && n > maxPlu)
                        maxPlu = n;
                }
            }

            UpsertMeta(tx, "sku_seq", Math.Max(maxSku, 0).ToString());
            UpsertMeta(tx, "plu_seq", Math.Max(maxPlu, PluMin - 1).ToString());
            tx.Commit();
        }
    }

    public List<JsonObject> List()
    {
        return _db.Read(conn =>
        {
            var hasVersion = HasColumn(conn, "products", "version");
            var versionCol = hasVersion ? ", p.version" : string.Empty;
            var today = _todayProvider().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var result = new List<JsonObject>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"""
                SELECT
                  p.data,
                  p.selling_price_paise,
                  COALESCE(SUM(sb.quantity_micros), 0) AS total_micros,
                  COALESCE(SUM(CASE
                    WHEN sb.quantity_micros > 0 AND (sb.expiry_date = '' OR (length(sb.expiry_date) = 10 AND sb.expiry_date >= $today))
                    THEN sb.quantity_micros ELSE 0 END), 0) AS sellable_micros,
                  COALESCE(SUM(CASE
                    WHEN sb.quantity_micros > 0 AND sb.expiry_date <> '' AND (length(sb.expiry_date) <> 10 OR sb.expiry_date < $today)
                    THEN sb.quantity_micros ELSE 0 END), 0) AS expired_micros{versionCol}
                FROM products p
                LEFT JOIN stock_balances sb ON sb.product_id = p.id
                GROUP BY p.id, p.data, p.selling_price_paise, p.name_en{versionCol}
                ORDER BY p.name_en COLLATE NOCASE;
                """;
            cmd.Parameters.AddWithValue("$today", today);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var json = reader.GetString(0);
                var sellingPricePaise = reader.GetInt64(1);
                var totalMicros = reader.GetInt64(2);
                var sellableMicros = reader.GetInt64(3);
                var expiredMicros = reader.GetInt64(4);
                var version = hasVersion ? reader.GetInt64(5) : 1L;
                var node = JsonNode.Parse(json) as JsonObject;
                if (node is not null)
                {
                    node["sellingPricePaise"] = sellingPricePaise;
                    node["sellingPrice"] = (decimal)sellingPricePaise / 100m;
                    node["currentStock"] = MicrosToStockDecimal(totalMicros);
                    node["sellableStock"] = MicrosToStockDecimal(sellableMicros);
                    node["expiredStock"] = MicrosToStockDecimal(expiredMicros);
                    node["version"] = version;
                    result.Add(node);
                }
            }
            return result;
        });
    }

    /// <summary>
    /// Counts products at or below their configured minimum alert using the same
    /// sellable-stock rule as the catalogue UI. Products without a minimum alert
    /// are ignored rather than assigned an invented threshold.
    /// </summary>
    public (int LowStockCount, int TrackedCount) CountLowStock()
    {
        var lowStockCount = 0;
        var trackedCount = 0;

        foreach (var product in List())
        {
            var minimum = ReadNullableDecimal(product["minStockAlert"]);
            if (minimum is null)
                continue;

            trackedCount++;
            var sellable = ReadNullableDecimal(product["sellableStock"])
                ?? ReadNullableDecimal(product["currentStock"])
                ?? 0m;
            if (sellable <= minimum.Value)
                lowStockCount++;
        }

        return (lowStockCount, trackedCount);
    }

    private static decimal? ReadNullableDecimal(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;

        if (value.TryGetValue<decimal>(out var decimalValue))
            return decimalValue;
        if (value.TryGetValue<double>(out var doubleValue) && double.IsFinite(doubleValue))
            return (decimal)doubleValue;
        if (value.TryGetValue<long>(out var longValue))
            return longValue;
        return null;
    }

    public JsonObject? Get(string id)
    {
        return _db.Read(conn =>
        {
            var hasVersion = HasColumn(conn, "products", "version");
            var versionCol = hasVersion ? ", p.version" : string.Empty;
            var today = _todayProvider().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"""
                SELECT
                  p.data,
                  p.selling_price_paise,
                  COALESCE(SUM(sb.quantity_micros), 0) AS total_micros,
                  COALESCE(SUM(CASE
                    WHEN sb.quantity_micros > 0 AND (sb.expiry_date = '' OR (length(sb.expiry_date) = 10 AND sb.expiry_date >= $today))
                    THEN sb.quantity_micros ELSE 0 END), 0) AS sellable_micros,
                  COALESCE(SUM(CASE
                    WHEN sb.quantity_micros > 0 AND sb.expiry_date <> '' AND (length(sb.expiry_date) <> 10 OR sb.expiry_date < $today)
                    THEN sb.quantity_micros ELSE 0 END), 0) AS expired_micros{versionCol}
                FROM products p
                LEFT JOIN stock_balances sb ON sb.product_id = p.id
                WHERE p.id = $id
                GROUP BY p.id, p.data, p.selling_price_paise{versionCol};
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$today", today);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var json = reader.GetString(0);
            var sellingPricePaise = reader.GetInt64(1);
            var totalMicros = reader.GetInt64(2);
            var sellableMicros = reader.GetInt64(3);
            var expiredMicros = reader.GetInt64(4);
            var version = hasVersion ? reader.GetInt64(5) : 1L;
            var node = JsonNode.Parse(json) as JsonObject;
            if (node is not null)
            {
                node["sellingPricePaise"] = sellingPricePaise;
                node["sellingPrice"] = (decimal)sellingPricePaise / 100m;
                node["currentStock"] = MicrosToStockDecimal(totalMicros);
                node["sellableStock"] = MicrosToStockDecimal(sellableMicros);
                node["expiredStock"] = MicrosToStockDecimal(expiredMicros);
                node["version"] = version;
            }
            return node;
        });
    }

    private static decimal MicrosToStockDecimal(long totalMicros) =>
        (decimal)totalMicros / PurchaseStore.QtyMicrosPerUnit;

    private (long TotalMicros, long SellableMicros, long ExpiredMicros) ReadProductStockSummary(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string productId)
    {
        var today = _todayProvider().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT
              COALESCE(SUM(quantity_micros), 0) AS total_micros,
              COALESCE(SUM(CASE
                WHEN quantity_micros > 0 AND (expiry_date = '' OR (length(expiry_date) = 10 AND expiry_date >= $today))
                THEN quantity_micros ELSE 0 END), 0) AS sellable_micros,
              COALESCE(SUM(CASE
                WHEN quantity_micros > 0 AND expiry_date <> '' AND (length(expiry_date) <> 10 OR expiry_date < $today)
                THEN quantity_micros ELSE 0 END), 0) AS expired_micros
            FROM stock_balances
            WHERE product_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", productId);
        cmd.Parameters.AddWithValue("$today", today);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (0L, 0L, 0L);
        return (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2));
    }

    public sealed record Conflicts(bool Sku, bool Plu, IReadOnlyList<string> Barcodes);

    public Conflicts CheckConflicts(string? sku, string? plu, IEnumerable<string> barcodeValues, string? excludeId) =>
        _db.Read(conn => CheckConflictsInternal(conn, null, sku, plu, barcodeValues, excludeId));

    private static Conflicts CheckConflictsInternal(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string? sku,
        string? plu,
        IEnumerable<string> barcodeValues,
        string? excludeId)
    {
        var skuHit = false;
        var pluHit = false;
        var barcodeHits = new List<string>();

        if (!string.IsNullOrWhiteSpace(sku))
        {
            using var cmd = conn.CreateCommand();
            if (tx is not null) cmd.Transaction = tx;
            cmd.CommandText =
                "SELECT 1 FROM products WHERE sku = $sku COLLATE NOCASE AND ($ex IS NULL OR id <> $ex) LIMIT 1;";
            cmd.Parameters.AddWithValue("$sku", sku.Trim());
            cmd.Parameters.AddWithValue("$ex", (object?)excludeId ?? DBNull.Value);
            skuHit = cmd.ExecuteScalar() is not null;
        }

        if (!string.IsNullOrWhiteSpace(plu))
        {
            using var cmd = conn.CreateCommand();
            if (tx is not null) cmd.Transaction = tx;
            cmd.CommandText =
                "SELECT 1 FROM products WHERE plu = $plu AND ($ex IS NULL OR id <> $ex) LIMIT 1;";
            cmd.Parameters.AddWithValue("$plu", plu.Trim());
            cmd.Parameters.AddWithValue("$ex", (object?)excludeId ?? DBNull.Value);
            pluHit = cmd.ExecuteScalar() is not null;
        }

        foreach (var raw in barcodeValues)
        {
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value)) continue;
            using var cmd = conn.CreateCommand();
            if (tx is not null) cmd.Transaction = tx;
            cmd.CommandText =
                "SELECT 1 FROM product_barcodes WHERE barcode = $b AND ($ex IS NULL OR product_id <> $ex) LIMIT 1;";
            cmd.Parameters.AddWithValue("$b", value);
            cmd.Parameters.AddWithValue("$ex", (object?)excludeId ?? DBNull.Value);
            if (cmd.ExecuteScalar() is not null) barcodeHits.Add(value);
        }

        return new Conflicts(skuHit, pluHit, barcodeHits);
    }

    /// <summary>
    /// Preview of the next codes for a category (UI only). Final allocation
    /// happens inside <see cref="Save"/> so previews can race safely.
    /// Uses the lowest free sequence so a deleted FRU002 is refilled as FRU002.
    /// </summary>
    public (string Sku, string Plu) PeekNextCodes(string? category) =>
        _db.Read(conn => FindNextFreeCodes(category, null));

    public static string CategoryPrefix(string? category)
    {
        var key = (category ?? string.Empty).Trim();
        if (CategoryPrefixes.TryGetValue(key, out var mapped)) return mapped;

        var letters = new string(key.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (letters.Length >= 3) return letters[..3];
        if (letters.Length > 0) return letters;
        return "PRD";
    }

    public static int CategoryPluBase(string? category)
    {
        var key = (category ?? string.Empty).Trim();
        if (CategoryPluBases.TryGetValue(key, out var b)) return b;
        return 9000;
    }

    /// <summary>SKU format matches the catalogue: FRU003, VEG001 (prefix + 3 digits).</summary>
    public static string FormatSku(string prefix, int sequence) =>
        $"{prefix}{sequence:D3}";

    /// <summary>
    /// Lowest free sequence for the category. Scans existing SKUs so deleted
    /// codes are refilled (FRU001, FRU003 → next is FRU002 when 002 is free).
    /// </summary>
    private (string Sku, string Plu) FindNextFreeCodes(string? category, SqliteTransaction? tx)
    {
        var prefix = CategoryPrefix(category);
        var pluBase = CategoryPluBase(category);

        var used = new HashSet<int>();
        using (var cmd = _keepAlive.CreateCommand())
        {
            if (tx is not null) cmd.Transaction = tx;
            cmd.CommandText = "SELECT sku FROM products;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var m = System.Text.RegularExpressions.Regex.Match(
                    r.GetString(0), @"^" + System.Text.RegularExpressions.Regex.Escape(prefix) + @"-?(\d+)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var n))
                    used.Add(n);
            }
        }

        for (var seq = 1; seq <= 999; seq++)
        {
            if (used.Contains(seq)) continue;
            var sku = FormatSku(prefix, seq);
            var pluNum = pluBase + seq;
            if (pluNum < PluMin || pluNum > PluMax) continue;
            var plu = pluNum.ToString();
            if (PluExists(tx, plu, null)) continue;
            return (sku, plu);
        }

        throw new InvalidOperationException(
            $"No free SKU/PLU slot for category '{category}' ({prefix})");
    }

    /// <summary>Validate a manual PLU against the scale-supported window.</summary>
    public static string? ValidatePlu(string plu)
    {
        var t = plu.Trim();
        if (t.Length == 0) return "PLU is required";
        if (!t.All(char.IsDigit)) return "PLU must be numeric (digits only)";
        if (t.Length < 4 || t.Length > 5)
            return "PLU must be 4 digits (1000–9999) for scale compatibility";
        if (!int.TryParse(t, out var n) || n < PluMin || n > PluMax)
            return "PLU must be between 1000 and 9999 for scale compatibility";
        return null;
    }

    public static string? ValidateSku(string sku)
    {
        var t = sku.Trim();
        if (t.Length == 0) return "SKU is required";
        if (!System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Z0-9]{2,10}\d{3}$"))
            return "SKU format is PREFIX000 (e.g. FRU003)";
        return null;
    }

    /// <summary>Create or update a product. Generates SKU/PLU on create when blank.</summary>
    public JsonObject Save(
        JsonObject product,
        long? expectedVersion = null,
        bool requireVersionOnUpdate = false)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        var id = product["id"]?.GetValue<string>();
        var isCreate = string.IsNullOrWhiteSpace(id);

        var name = product["nameEn"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var category = product["category"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var sellMode = product["sellMode"]?.GetValue<string>() ?? "weight";
        var isActive = product["isActive"]?.GetValue<bool>() ?? true;
        var (pricePaise, price) = ResolveSellingPrice(product);

        var sku = product["sku"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var plu = product["plu"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var skuAuto = isCreate && (product["skuAuto"]?.GetValue<bool>() ?? sku.Length == 0);
        var pluAuto = isCreate && (product["pluAuto"]?.GetValue<bool>() ?? plu.Length == 0);

        // Allocate codes, check conflicts, and persist under one immediate transaction.
        var (savedId, savedSku, savedPlu, savedVersion, totalStockMicros, sellableStockMicros, expiredStockMicros) =
            _db.Write((conn, tx) =>
            {
                var hasVersion = HasColumn(conn, "products", "version", tx);
                var txId = id;
                var txSku = sku;
                var txPlu = plu;
                var txSkuAuto = skuAuto;
                var txPluAuto = pluAuto;
                long currentVersion = 1L;
                string existingSku = string.Empty;
                string existingPlu = string.Empty;
                string createdAt;
                string internalId;

                if (isCreate)
                {
                    txId = "p" + Guid.NewGuid().ToString("N")[..12];
                    product["id"] = txId;
                    createdAt = now;
                    internalId = string.Empty; // allocated in transaction with codes
                }
                else
                {
                    if (requireVersionOnUpdate && !expectedVersion.HasValue)
                        throw new InvalidOperationException("INVALID_VERSION:Expected product version is required for update.");

                    using var existing = conn.CreateCommand();
                    existing.Transaction = tx;
                    existing.CommandText = hasVersion
                        ? "SELECT created_at, internal_id, sku, plu, version FROM products WHERE id = $id;"
                        : "SELECT created_at, internal_id, sku, plu FROM products WHERE id = $id;";
                    existing.Parameters.AddWithValue("$id", txId!);
                    using var reader = existing.ExecuteReader();
                    if (!reader.Read())
                        throw new InvalidOperationException($"Product {txId} not found");
                    createdAt = reader.GetString(0);
                    internalId = reader.GetString(1);
                    existingSku = reader.GetString(2);
                    existingPlu = reader.GetString(3);
                    if (hasVersion)
                        currentVersion = reader.GetInt64(4);
                    product["createdAt"] = createdAt;
                    product["internalId"] = internalId;

                    if (expectedVersion.HasValue && expectedVersion.Value != currentVersion)
                    {
                        throw new InvalidOperationException(
                            $"CONFLICT_VERSION:Product {txId} was modified elsewhere (version {currentVersion}). Reload before saving.");
                    }

                    // Preserve codes when name/category change and admin left codes alone.
                    if (string.Equals(txSku, existingSku, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(txSku))
                    {
                        txSku = existingSku;
                        txSkuAuto = false;
                    }
                    if (string.Equals(txPlu, existingPlu, StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(txPlu))
                    {
                        txPlu = existingPlu;
                        txPluAuto = false;
                    }
                }

                var barcodes = ExtractBarcodes(product);

                // Validate manual codes before touching sequences.
                if (!txSkuAuto)
                {
                    var err = ValidateSku(txSku);
                    if (err is not null) throw new InvalidOperationException($"INVALID_SKU:{err}");
                }
                if (!txPluAuto)
                {
                    var err = ValidatePlu(txPlu);
                    if (err is not null) throw new InvalidOperationException($"INVALID_PLU:{err}");
                }

                if (!txSkuAuto && !txPluAuto && barcodes.Count > 0)
                {
                    var pre = CheckConflictsInternal(conn, tx, txSku, txPlu, barcodes, txId);
                    if (pre.Sku) throw new InvalidOperationException("DUPLICATE_SKU");
                    if (pre.Plu) throw new InvalidOperationException("DUPLICATE_PLU");
                    if (pre.Barcodes.Count > 0)
                        throw new InvalidOperationException($"DUPLICATE_BARCODE:{string.Join(",", pre.Barcodes)}");
                }

                sku = txSku;
                plu = txPlu;
                skuAuto = txSkuAuto;
                pluAuto = txPluAuto;
                id = txId;
                if (isCreate)
                {
                    if (skuAuto && pluAuto)
                    {
                        // Gap-fill: lowest free sequence for this category.
                        var (nextSku, nextPlu) = FindNextFreeCodes(category, tx);
                        sku = nextSku;
                        plu = nextPlu;
                    }
                    else if (skuAuto)
                    {
                        var (nextSku, _) = FindNextFreeCodes(category, tx);
                        sku = nextSku;
                        if (PluExists(tx, plu, null))
                            throw new InvalidOperationException("DUPLICATE_PLU");
                    }
                    else if (pluAuto)
                    {
                        var (_, nextPlu) = FindNextFreeCodes(category, tx);
                        plu = nextPlu;
                        if (SkuExists(tx, sku, id))
                            throw new InvalidOperationException("DUPLICATE_SKU");
                    }
                    else
                    {
                        if (SkuExists(tx, sku, id))
                            throw new InvalidOperationException("DUPLICATE_SKU");
                        if (PluExists(tx, plu, id))
                            throw new InvalidOperationException("DUPLICATE_PLU");
                    }

                    // Keep sequences past any manually chosen codes (migration aid only).
                    if (!skuAuto)
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(sku, @"(\d+)$");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out var manualSku))
                        {
                            var currentSku = ReadMetaTx(tx, "sku_seq");
                            if (manualSku > currentSku)
                                SetMeta(tx, "sku_seq", manualSku.ToString());
                        }
                    }
                    if (!pluAuto && int.TryParse(plu, out var manualPlu))
                    {
                        var currentPlu = ReadMetaTx(tx, "plu_seq");
                        if (manualPlu > currentPlu)
                            SetMeta(tx, "plu_seq", manualPlu.ToString());
                    }

                    if (string.IsNullOrEmpty(internalId))
                    {
                        internalId = NextInternalId(tx);
                        product["internalId"] = internalId;
                    }

                    product["sku"] = sku;
                    product["plu"] = plu;
                    product["createdAt"] = now;
                    product["updatedAt"] = now;
                    product["nameEn"] = name;
                    product["category"] = category;
                    product["sellMode"] = sellMode;
                    product["isActive"] = isActive;
                    product["sellingPricePaise"] = pricePaise;
                    product["sellingPrice"] = price;
                    product.Remove("skuAuto");
                    product.Remove("pluAuto");
                    product.Remove("currentStock");
                    product.Remove("sellableStock");
                    product.Remove("expiredStock");

                    var dataJson = product.ToJsonString(JsonOpts);

                    using (var insert = _keepAlive.CreateCommand())
                    {
                        insert.Transaction = tx;
                        insert.CommandText =
                            """
                            INSERT INTO products
                              (id, internal_id, sku, plu, name_en, category, sell_mode, is_active, selling_price, selling_price_paise, data, created_at, updated_at)
                            VALUES
                              ($id, $iid, $sku, $plu, $name, $cat, $mode, $active, $price, $pricePaise, $data, $created, $updated);
                            """;
                        BindProduct(insert, product, id!, sku, plu, dataJson, now);
                        try
                        {
                            insert.ExecuteNonQuery();
                        }
                        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
                        {
                            // UNIQUE constraint — surface as a clear code error.
                            if (ex.Message.Contains("sku", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("DUPLICATE_SKU");
                            if (ex.Message.Contains("plu", StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("DUPLICATE_PLU");
                            throw new InvalidOperationException("DUPLICATE_CODE");
                        }
                    }
                }
                else
                {
                    if (!skuAuto && SkuExists(tx, sku, id))
                        throw new InvalidOperationException("DUPLICATE_SKU");
                    if (!pluAuto && PluExists(tx, plu, id))
                        throw new InvalidOperationException("DUPLICATE_PLU");

                    product["sku"] = sku;
                    product["plu"] = plu;
                    product["updatedAt"] = now;
                    product["nameEn"] = name;
                    product["category"] = category;
                    product["sellMode"] = sellMode;
                    product["isActive"] = isActive;
                    product["sellingPricePaise"] = pricePaise;
                    product["sellingPrice"] = price;
                    product["createdAt"] = createdAt;
                    product["internalId"] = internalId;
                    product.Remove("skuAuto");
                    product.Remove("pluAuto");
                    product.Remove("expectedVersion");
                    product.Remove("version");
                    product.Remove("currentStock");
                    product.Remove("sellableStock");
                    product.Remove("expiredStock");

                    var dataJson = product.ToJsonString(JsonOpts);

                    using (var update = _keepAlive.CreateCommand())
                    {
                        update.Transaction = tx;
                        update.CommandText = hasVersion
                            ? """
                              UPDATE products SET
                                sku = $sku, plu = $plu, name_en = $name, category = $cat,
                                sell_mode = $mode, is_active = $active, selling_price = $price,
                                selling_price_paise = $pricePaise,
                                data = $data, updated_at = $updated,
                                version = version + 1
                              WHERE id = $id AND version = $expectedVer;
                              """
                            : """
                              UPDATE products SET
                                sku = $sku, plu = $plu, name_en = $name, category = $cat,
                                sell_mode = $mode, is_active = $active, selling_price = $price,
                                selling_price_paise = $pricePaise,
                                data = $data, updated_at = $updated
                              WHERE id = $id;
                              """;
                        BindProduct(update, product, id!, sku, plu, dataJson, now);
                        if (hasVersion)
                            update.Parameters.AddWithValue("$expectedVer", currentVersion);
                        if (update.ExecuteNonQuery() != 1)
                            throw new InvalidOperationException($"CONFLICT_VERSION:Product {id} changed concurrently.");
                    }
                    if (hasVersion)
                        currentVersion += 1;
                }

                // Refresh barcode unique rows for this product.
                using (var del = _keepAlive.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM product_barcodes WHERE product_id = $id;";
                    del.Parameters.AddWithValue("$id", id!);
                    del.ExecuteNonQuery();
                }

                var finalBarcodes = ExtractBarcodes(product);
                foreach (var bc in finalBarcodes)
                {
                    using var check = _keepAlive.CreateCommand();
                    check.Transaction = tx;
                    check.CommandText =
                        "SELECT product_id FROM product_barcodes WHERE barcode = $b COLLATE NOCASE;";
                    check.Parameters.AddWithValue("$b", bc);
                    var owner = check.ExecuteScalar() as string;
                    if (owner is not null && owner != id)
                        throw new InvalidOperationException($"DUPLICATE_BARCODE:{bc}");

                    using var ins = _keepAlive.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText =
                        "INSERT OR REPLACE INTO product_barcodes (barcode, product_id) VALUES ($b, $id);";
                    ins.Parameters.AddWithValue("$b", bc);
                    ins.Parameters.AddWithValue("$id", id!);
                    ins.ExecuteNonQuery();
                }

                var (totMicros, sellMicros, expMicros) =
                    ReadProductStockSummary(conn, tx, txId!);
                return (txId!, sku, plu, currentVersion, totMicros, sellMicros, expMicros);
            });

        // Strip helper flags from the returned document and attach ledger-derived stock counts.
        product["id"] = savedId;
        product.Remove("skuAuto");
        product.Remove("pluAuto");
        product.Remove("expectedVersion");
        product["sku"] = savedSku;
        product["plu"] = savedPlu;
        product["version"] = savedVersion;
        product["currentStock"] = MicrosToStockDecimal(totalStockMicros);
        product["sellableStock"] = MicrosToStockDecimal(sellableStockMicros);
        product["expiredStock"] = MicrosToStockDecimal(expiredStockMicros);
        return product;
    }

    public void SaveMany(IEnumerable<JsonObject> drafts)
    {
        foreach (var draft in drafts) Save(draft);
    }

    public bool Delete(string id, long? expectedVersion = null, bool requireVersion = false)
    {
        return _db.Write((conn, tx) =>
        {
            var hasVersion = HasColumn(conn, "products", "version", tx);
            if (requireVersion && hasVersion && (!expectedVersion.HasValue || expectedVersion.Value < 1))
                throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

            if (expectedVersion.HasValue && expectedVersion.Value < 1)
                throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

            if (hasVersion && expectedVersion.HasValue)
            {
                using var check = conn.CreateCommand();
                check.Transaction = tx;
                check.CommandText = "SELECT version FROM products WHERE id = $id LIMIT 1;";
                check.Parameters.AddWithValue("$id", id);
                var scalar = check.ExecuteScalar();
                if (scalar is null || scalar == DBNull.Value)
                    return false;

                var currentVersion = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
                if (currentVersion != expectedVersion.Value)
                {
                    throw new InvalidOperationException(
                        $"CONFLICT_VERSION:Product {id} was modified elsewhere (version {currentVersion}). Reload before deleting.");
                }

                using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM products WHERE id = $id AND version = $ver;";
                del.Parameters.AddWithValue("$id", id);
                del.Parameters.AddWithValue("$ver", expectedVersion.Value);
                var rows = del.ExecuteNonQuery();
                if (rows == 0)
                {
                    throw new InvalidOperationException(
                        $"CONFLICT_VERSION:Product {id} changed concurrently.");
                }
                return true;
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM products WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            var fallbackRows = cmd.ExecuteNonQuery();
            // Sequences are NOT decremented — deleted codes are never reused.
            return fallbackRows > 0;
        });
    }

    private static bool IsPluInWindow(string plu) =>
        int.TryParse(plu, out var n) && n >= PluMin && n <= PluMax;

    private bool SkuExists(SqliteTransaction? tx, string sku, string? excludeId)
    {
        using var cmd = _keepAlive.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT 1 FROM products WHERE sku = $sku COLLATE NOCASE AND ($ex IS NULL OR id <> $ex) LIMIT 1;";
        cmd.Parameters.AddWithValue("$sku", sku);
        cmd.Parameters.AddWithValue("$ex", (object?)excludeId ?? DBNull.Value);
        return cmd.ExecuteScalar() is not null;
    }

    private bool PluExists(SqliteTransaction? tx, string plu, string? excludeId)
    {
        using var cmd = _keepAlive.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT 1 FROM products WHERE plu = $plu AND ($ex IS NULL OR id <> $ex) LIMIT 1;";
        cmd.Parameters.AddWithValue("$plu", plu);
        cmd.Parameters.AddWithValue("$ex", (object?)excludeId ?? DBNull.Value);
        return cmd.ExecuteScalar() is not null;
    }

    private static void BindProduct(
        SqliteCommand cmd, JsonObject product, string id, string sku, string plu,
        string dataJson, string now)
    {
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$iid", product["internalId"]?.GetValue<string>() ?? "");
        cmd.Parameters.AddWithValue("$sku", sku);
        cmd.Parameters.AddWithValue("$plu", plu);
        cmd.Parameters.AddWithValue("$name", product["nameEn"]?.GetValue<string>() ?? "");
        cmd.Parameters.AddWithValue("$cat", product["category"]?.GetValue<string>() ?? "");
        cmd.Parameters.AddWithValue("$mode", product["sellMode"]?.GetValue<string>() ?? "weight");
        cmd.Parameters.AddWithValue("$active", (product["isActive"]?.GetValue<bool>() ?? true) ? 1 : 0);
        cmd.Parameters.AddWithValue("$price", ReadDouble(product["sellingPrice"]));
        cmd.Parameters.AddWithValue("$pricePaise", ResolveSellingPrice(product).Paise);
        cmd.Parameters.AddWithValue("$data", dataJson);
        cmd.Parameters.AddWithValue("$created", product["createdAt"]?.GetValue<string>() ?? now);
        cmd.Parameters.AddWithValue("$updated", now);
    }

    private static double ReadDouble(JsonNode? node, double fallback = 0d)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<decimal>(out var dec)) return (double)dec;
            if (v.TryGetValue<long>(out var l)) return l;
        }
        return fallback;
    }

    private static (long Paise, decimal Price) ResolveSellingPrice(JsonObject product)
    {
        if (product["sellingPricePaise"] is JsonValue paiseValue &&
            paiseValue.TryGetValue<long>(out var suppliedPaise))
        {
            if (suppliedPaise < 0)
                throw new InvalidOperationException("INVALID_SELLING_PRICE:Selling price cannot be negative.");
            return (suppliedPaise, (decimal)suppliedPaise / 100m);
        }

        decimal price;
        if (product["sellingPrice"] is JsonValue priceValue)
        {
            if (priceValue.TryGetValue<decimal>(out var decimalPrice))
                price = decimalPrice;
            else if (priceValue.TryGetValue<double>(out var doublePrice))
            {
                if (!double.IsFinite(doublePrice))
                    throw new InvalidOperationException("INVALID_SELLING_PRICE:Selling price must be a finite number.");
                var decimalText = doublePrice.ToString("R", CultureInfo.InvariantCulture);
                if (!decimal.TryParse(
                        decimalText,
                        NumberStyles.AllowLeadingSign |
                        NumberStyles.AllowDecimalPoint |
                        NumberStyles.AllowExponent,
                        CultureInfo.InvariantCulture,
                        out price))
                    throw new InvalidOperationException("INVALID_SELLING_PRICE:Selling price must be numeric.");
            }
            else if (priceValue.TryGetValue<long>(out var longPrice))
                price = longPrice;
            else
                throw new InvalidOperationException("INVALID_SELLING_PRICE:Selling price must be numeric.");
        }
        else
        {
            price = 0m;
        }

        if (price < 0m)
            throw new InvalidOperationException("INVALID_SELLING_PRICE:Selling price cannot be negative.");

        try
        {
            var paise = PurchaseStore.RupeesToPaise(price);
            return (paise, (decimal)paise / 100m);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException("INVALID_SELLING_PRICE:Selling price exceeds the supported paise range.");
        }
    }

    private SqliteCommand GetCommand(string text)
    {
        var cmd = _keepAlive.CreateCommand();
        cmd.CommandText = text;
        return cmd;
    }

    private static int ReadMeta(SqliteConnection conn, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        var raw = cmd.ExecuteScalar() as string;
        return raw is not null && int.TryParse(raw, out var n) ? n : 0;
    }

    private int ReadMetaTx(SqliteTransaction? tx, string key)
    {
        using var cmd = _keepAlive.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        var raw = cmd.ExecuteScalar() as string;
        return raw is not null && int.TryParse(raw, out var n) ? n : 0;
    }

    private void UpsertMeta(SqliteTransaction? tx, string key, string value)
    {
        using var cmd = _keepAlive.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            "INSERT INTO meta (key, value) VALUES ($k, $v) " +
            "ON CONFLICT(key) DO UPDATE SET value = $v;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    private void SetMeta(SqliteTransaction? tx, string key, string value) =>
        UpsertMeta(tx, key, value);

    /// <summary>Read-increment-write a sequence inside the caller's transaction.</summary>
    private int NextMeta(SqliteTransaction? tx, string key)
    {
        var current = ReadMetaTx(tx, key);
        var next = current + 1;
        UpsertMeta(tx, key, next.ToString());
        return next;
    }

    private string NextInternalId(SqliteTransaction? tx)
    {
        var n = NextMeta(tx, "internal_seq");
        return $"INT-{n:D4}";
    }

    private static List<string> ExtractBarcodes(JsonObject product)
    {
        var list = new List<string>();
        if (product["barcodes"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var value = (item as JsonObject)?["value"]?.GetValue<string>()?.Trim();
                if (!string.IsNullOrEmpty(value)) list.Add(value);
            }
        }
        return list;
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

    public void Dispose()
    {
        if (_ownsDatabase)
            _db.Dispose();
    }
}
