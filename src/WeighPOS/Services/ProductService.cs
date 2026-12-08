using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using WeighPOS.Data;
using WeighPOS.Models;

namespace WeighPOS.Services;

/// <summary>
/// Product data access backed by SQLite (Entity Framework Core).
/// All methods operate on the local database; results are returned as
/// camelCase-keyed dictionaries ready for JSON serialisation over the WebView2 bridge.
/// </summary>
public class ProductService
{
    private readonly WeighPOSDbContext _db;
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public ProductService(WeighPOSDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Returns all products (active and inactive) from SQLite.
    /// React performs client-side filtering/sorting/pagination on the full list.
    /// </summary>
    public Dictionary<string, object?> ListAll()
    {
        var products = _db.Products
            .OrderByDescending(p => p.UpdatedAt)
            .ToList();
        return new Dictionary<string, object?>
        {
            ["products"] = products.Select(ToDictionary).ToList<object?>()
        };
    }

    /// <summary>
    /// Create or update a product. Validates uniqueness of SKU/PLU/barcode.
    /// </summary>
    public Dictionary<string, object?> Save(Dictionary<string, object?> payload)
    {
        if (!payload.TryGetValue("product", out var productVal) || productVal == null)
            throw new ArgumentException("Missing 'product' in payload");

        var productJson = productVal.ToString() ?? "{}";
        using var doc = JsonDocument.Parse(productJson);
        var product = BuildProductFromJson(doc.RootElement, out var isNew, out var existingId);

        // Validate required fields
        if (string.IsNullOrWhiteSpace(product.ProductName))
            throw new ArgumentException("Product name is required");
        if (string.IsNullOrWhiteSpace(product.Category))
            throw new ArgumentException("Category is required");
        if (product.SellingPrice <= 0)
            throw new ArgumentException("Selling price must be greater than 0");
        if (product.PurchasePrice < 0)
            throw new ArgumentException("Purchase cost cannot be negative");

        // Validate uniqueness (excluding current product on edit)
        var conflicts = CheckConflictsInternal(product.SKU, product.PLU, product.BarcodesList ?? new List<string>(), existingId);
        if (conflicts.ContainsKey("sku") && (bool)conflicts["sku"]!)
            throw new ArgumentException("SKU already used by another product");
        if (conflicts.ContainsKey("plu") && (bool)conflicts["plu"]!)
            throw new ArgumentException("PLU already used by another product");
        if (conflicts.ContainsKey("barcodes") && conflicts["barcodes"] is List<string> bcList && bcList.Count > 0)
            throw new ArgumentException($"Barcode already used: {string.Join(", ", bcList)}");

        if (isNew)
        {
            product.Id = Guid.NewGuid();
            product.InternalId = $"INT-{_db.Products.Count() + 1:D4}";
            product.CreatedAt = DateTime.UtcNow.ToString("o");
            product.UpdatedAt = product.CreatedAt;
            _db.Products.Add(product);
        }
        else
        {
            var existing = _db.Products.FirstOrDefault(p => p.Id == product.Id);
            if (existing == null)
                throw new ArgumentException("Product not found");

            UpdateProductFrom(entity: existing, source: product);
            existing.UpdatedAt = DateTime.UtcNow.ToString("o");
            _db.Products.Update(existing);
        }

        _db.SaveChanges();
        var saved = isNew ? product : _db.Products.First(p => p.Id == product.Id);
        return new Dictionary<string, object?> { ["product"] = ToDictionary(saved) };
    }

    /// <summary>
    /// Soft-delete a product by setting IsActive = false.
    /// </summary>
    public Dictionary<string, object> Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new Dictionary<string, object> { ["deleted"] = false };

        var product = _db.Products.FirstOrDefault(p => p.Id.ToString() == id || p.InternalId == id);
        if (product == null)
            return new Dictionary<string, object> { ["deleted"] = false };

        product.IsActive = false;
        product.UpdatedAt = DateTime.UtcNow.ToString("o");
        _db.Products.Update(product);
        _db.SaveChanges();

        return new Dictionary<string, object> { ["deleted"] = true };
    }

    /// <summary>
    /// Generate the next available SKU/PLU for a category.
    /// </summary>
    public Dictionary<string, object?> NextCodes(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("Category is required");

var existing = _db.Products
            .Where(p => p.Category == category)
            .AsEnumerable()
            .Select(p => (SKU: p.SKU, PLU: p.PLU))
            .ToList();

        var result = NextFreeCodes(category, existing);
        return new Dictionary<string, object?>
        {
            ["sku"] = result.sku,
            ["plu"] = result.plu
        };
    }

    /// <summary>
    /// Check whether SKU, PLU or barcode values are already in use by another product.
    /// </summary>
    public Dictionary<string, object?> CheckConflicts(string sku, string plu, List<string> barcodeValues, string? excludeId)
    {
        return CheckConflictsInternal(sku ?? string.Empty, plu ?? string.Empty, barcodeValues ?? new List<string>(), excludeId);
    }

    private Dictionary<string, object?> CheckConflictsInternal(string sku, string plu, List<string> barcodeValues, string? excludeId)
    {
        var excludeGuid = Guid.TryParse(excludeId, out var g) ? g : (Guid?)null;
        var query = _db.Products.AsQueryable();
        if (excludeGuid.HasValue)
            query = query.Where(p => p.Id != excludeGuid.Value);

        var skuConflict = query.Any(p => p.SKU.Trim().ToLower() == sku.Trim().ToLower());
        var pluConflict = query.Any(p => p.PLU.Trim() == plu.Trim());
        var barcodeConflicts = new List<string>();

        foreach (var value in barcodeValues.Where(v => !string.IsNullOrWhiteSpace(v)))
        {
            var trimmed = value.Trim();
            var used = query.Any(p =>
                (p.Barcode != null && p.Barcode.Trim() == trimmed) ||
                (p.BarcodesJson != null && p.BarcodesJson.Contains(trimmed)));
            if (used)
                barcodeConflicts.Add(trimmed);
        }

        return new Dictionary<string, object?>
        {
            ["sku"] = skuConflict,
            ["plu"] = pluConflict,
            ["barcodes"] = barcodeConflicts
        };
    }

    private Product BuildProductFromJson(JsonElement json, out bool isNew, out string? existingId)
    {
        isNew = true;
        existingId = null;

        var idStr = string.Empty;
        if (json.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
        {
            idStr = idEl.GetString() ?? string.Empty;
            if (Guid.TryParse(idStr, out _))
            {
                isNew = false;
                existingId = idStr;
            }
        }

        var product = new Product
        {
            Id = isNew ? Guid.NewGuid() : Guid.Parse(idStr),
            ProductName = GetString(json, "nameEn") ?? string.Empty,
            NameTamil = GetStringOrNull(json, "nameTamil"),
            ShortLabel = GetStringOrNull(json, "shortLabel"),
            SKU = GetString(json, "sku") ?? string.Empty,
            PLU = GetString(json, "plu") ?? string.Empty,
            Barcode = GetStringOrNull(json, "barcode"),
            Brand = GetStringOrNull(json, "brand"),
            Category = GetString(json, "category") ?? string.Empty,
            Description = GetStringOrNull(json, "description"),
            IsFavorite = GetBool(json, "isFavorite"),
            IsActive = GetBool(json, "isActive", true),
            SellingMode = GetString(json, "sellMode") ?? "weight",
            Unit = GetString(json, "unit") ?? "kg",
            PricingBaseQty = GetDecimal(json, "pricingBaseQty", 1m),
            MinSaleQty = GetDecimalOrNull(json, "minSaleQty"),
            MaxSaleQty = GetDecimalOrNull(json, "maxSaleQty"),
            WeightModeApprovedTare = GetDecimalOrNull(json, "weightModeApprovedTare"),
            PrepackWeight = GetDecimalOrNull(json, "prepackWeight"),
            PrepackUnit = GetStringOrNull(json, "prepackUnit"),
            PricePerPack = GetDecimalOrNull(json, "pricePerPack"),
            PurchasePrice = GetDecimal(json, "purchaseCost", 0m),
            SellingPrice = GetDecimal(json, "sellingPrice", 0m),
            Mrp = GetDecimalOrNull(json, "mrp"),
            TaxCategory = GetStringOrNull(json, "taxCategory") ?? "inclusive",
            HsnCode = GetStringOrNull(json, "hsnCode"),
            TaxPercentage = GetDecimal(json, "taxPercentage", 0m),
            ReorderThreshold = GetIntOrNull(json, "reorderThreshold"),
            OpeningStock = GetDecimalOrNull(json, "openingStock"),
            BatchTracking = GetBool(json, "batchTracking"),
            ExpiryTracking = GetBool(json, "expiryTracking"),
            MinimumStockAlert = GetDecimalOrNull(json, "minStockAlert"),
            MaxStockAlert = GetDecimalOrNull(json, "maxStockAlert"),
            CurrentStock = GetDecimalOrNull(json, "currentStock"),
            CreatedAt = GetString(json, "createdAt") ?? DateTime.UtcNow.ToString("o"),
            UpdatedAt = DateTime.UtcNow.ToString("o"),
        };

        // Serialize complex nested objects to JSON columns
        if (json.TryGetProperty("images", out var imagesEl) && imagesEl.ValueKind == JsonValueKind.Array)
            product.ImagesJson = imagesEl.GetRawText();
        if (json.TryGetProperty("barcodes", out var barcodesEl) && barcodesEl.ValueKind == JsonValueKind.Array)
            product.BarcodesJson = barcodesEl.GetRawText();
        else
        {
            var primaryBarcode = product.Barcode ?? product.PLU;
            product.BarcodesJson = JsonSerializer.Serialize(new List<string> { primaryBarcode });
        }
        if (json.TryGetProperty("nonScaleConversion", out var nscEl) && nscEl.ValueKind == JsonValueKind.Object)
            product.NonScaleConversionJson = nscEl.GetRawText();
        if (json.TryGetProperty("supplierMapping", out var smEl) && smEl.ValueKind == JsonValueKind.Object)
            product.SupplierMappingJson = smEl.GetRawText();

        return product;
    }

    private static void UpdateProductFrom(Product entity, Product source)
    {
        entity.ProductName = source.ProductName;
        entity.NameTamil = source.NameTamil;
        entity.ShortLabel = source.ShortLabel;
        entity.SKU = source.SKU;
        entity.PLU = source.PLU;
        entity.Barcode = source.Barcode;
        entity.BarcodesJson = source.BarcodesJson;
        entity.Brand = source.Brand;
        entity.Category = source.Category;
        entity.Description = source.Description;
        entity.IsFavorite = source.IsFavorite;
        entity.IsActive = source.IsActive;
        entity.ImagesJson = source.ImagesJson;
        entity.SellingMode = source.SellingMode;
        entity.Unit = source.Unit;
        entity.PricingBaseQty = source.PricingBaseQty;
        entity.MinSaleQty = source.MinSaleQty;
        entity.MaxSaleQty = source.MaxSaleQty;
        entity.WeightModeApprovedTare = source.WeightModeApprovedTare;
        entity.PrepackWeight = source.PrepackWeight;
        entity.PrepackUnit = source.PrepackUnit;
        entity.PricePerPack = source.PricePerPack;
        entity.NonScaleConversionJson = source.NonScaleConversionJson;
        entity.PurchasePrice = source.PurchasePrice;
        entity.SellingPrice = source.SellingPrice;
        entity.Mrp = source.Mrp;
        entity.TaxCategory = source.TaxCategory;
        entity.HsnCode = source.HsnCode;
        entity.TaxPercentage = source.TaxPercentage;
        entity.ReorderThreshold = source.ReorderThreshold;
        entity.OpeningStock = source.OpeningStock;
        entity.BatchTracking = source.BatchTracking;
        entity.ExpiryTracking = source.ExpiryTracking;
        entity.MinimumStockAlert = source.MinimumStockAlert;
        entity.MaxStockAlert = source.MaxStockAlert;
        entity.SupplierMappingJson = source.SupplierMappingJson;
        entity.CurrentStock = source.CurrentStock;
    }

    private static string GetString(JsonElement json, string name) =>
        json.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private static string? GetStringOrNull(JsonElement json, string name) =>
        json.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static decimal GetDecimal(JsonElement json, string name, decimal defaultValue) =>
        json.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number
            ? el.GetDecimal()
            : defaultValue;

    private static decimal? GetDecimalOrNull(JsonElement json, string name) =>
        json.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number
            ? el.GetDecimal()
            : null;

    private static int? GetIntOrNull(JsonElement json, string name) =>
        json.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number
            ? el.GetInt32()
            : null;

    private static bool GetBool(JsonElement json, string name, bool defaultValue = false) =>
        json.TryGetProperty(name, out var el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean()
            : defaultValue;

    private static Dictionary<string, object?> ToDictionary(Product p) =>
        new()
        {
            ["id"] = p.Id.ToString(),
            ["internalId"] = p.InternalId,
            ["nameEn"] = p.ProductName,
            ["nameTamil"] = p.NameTamil,
            ["shortLabel"] = p.ShortLabel,
            ["sku"] = p.SKU,
            ["plu"] = p.PLU,
            ["brand"] = p.Brand,
            ["category"] = p.Category,
            ["description"] = p.Description,
            ["isFavorite"] = p.IsFavorite,
            ["isActive"] = p.IsActive,
            ["images"] = p.Images != null ? p.Images.Select(i => new { url = i, alt = i, isPrimary = true }) : null,
            ["barcodes"] = p.BarcodesList?.Select((b, i) => new { id = $"bc-{i}", type = "plu", value = b, isPrimary = i == 0 }).ToList<object>() ?? new List<object>(),
            ["sellMode"] = p.SellingMode,
            ["unit"] = p.Unit,
            ["pricingBaseQty"] = (double)p.PricingBaseQty,
            ["minSaleQty"] = p.MinSaleQty.HasValue ? (double)p.MinSaleQty.Value : null,
            ["maxSaleQty"] = p.MaxSaleQty.HasValue ? (double)p.MaxSaleQty.Value : null,
            ["weightModeApprovedTare"] = p.WeightModeApprovedTare.HasValue ? (double)p.WeightModeApprovedTare.Value : null,
            ["prepackWeight"] = p.PrepackWeight.HasValue ? (double)p.PrepackWeight.Value : null,
            ["prepackUnit"] = p.PrepackUnit,
            ["pricePerPack"] = p.PricePerPack.HasValue ? (double)p.PricePerPack.Value : null,
            ["nonScaleConversion"] = p.NonScaleConversion,
            ["purchaseCost"] = (double)p.PurchasePrice,
            ["sellingPrice"] = (double)p.SellingPrice,
            ["mrp"] = p.Mrp.HasValue ? (double)p.Mrp.Value : null,
            ["taxCategory"] = p.TaxCategory,
            ["hsnCode"] = p.HsnCode,
            ["taxPercentage"] = (double)p.TaxPercentage,
            ["reorderThreshold"] = p.ReorderThreshold.HasValue ? (double)p.ReorderThreshold.Value : null,
            ["openingStock"] = p.OpeningStock.HasValue ? (double)p.OpeningStock.Value : null,
            ["batchTracking"] = p.BatchTracking,
            ["expiryTracking"] = p.ExpiryTracking,
            ["minStockAlert"] = p.MinimumStockAlert.HasValue ? (double)p.MinimumStockAlert.Value : null,
            ["maxStockAlert"] = p.MaxStockAlert.HasValue ? (double)p.MaxStockAlert.Value : null,
            ["supplierMapping"] = p.SupplierMapping,
            ["currentStock"] = p.CurrentStock.HasValue ? (double)p.CurrentStock.Value : null,
            ["createdAt"] = p.CreatedAt,
            ["updatedAt"] = p.UpdatedAt,
        };

    /// <summary>
    /// Generate the next free SKU/PLU sequence for a category.
    /// Mirrors the logic in the React mock-data layer.
    /// </summary>
    private static (string sku, string plu) NextFreeCodes(string category, List<(string SKU, string PLU)> existing)
    {
        var prefix = CategoryPrefix(category);
        var pluBase = CategoryPluBase(category);
        var used = new HashSet<int>();
        var usedPlu = new HashSet<string>(existing.Select(e => e.PLU));

        foreach (var p in existing)
        {
            var m = System.Text.RegularExpressions.Regex.Match(p.SKU, $"^{prefix}-?(\\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n))
                used.Add(n);
        }

        for (var seq = 1; seq <= 999; seq++)
        {
            if (used.Contains(seq)) continue;
            var plu = (pluBase + seq).ToString();
            if (pluBase + seq < 1000 || pluBase + seq > 9999) continue;
            if (usedPlu.Contains(plu)) continue;
            return ($"{prefix}{seq:D3}", plu);
        }
        throw new InvalidOperationException($"No free SKU/PLU slot for category '{category}'");
    }

    private static string CategoryPrefix(string category)
    {
        var map = new Dictionary<string, string>
        {
            ["Vegetables"] = "VEG", ["Fruits"] = "FRU", ["Groceries"] = "GRC",
            ["Dairy"] = "DAI", ["Dry Fruits"] = "DRY", ["Beverages"] = "BEV"
        };
        if (map.TryGetValue(category.Trim(), out var mapped)) return mapped;
        var letters = string.Concat(category.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return letters.Length >= 3 ? letters[..3] : letters.Length > 0 ? letters : "PRD";
    }

    private static int CategoryPluBase(string category)
    {
        var map = new Dictionary<string, int>
        {
            ["Vegetables"] = 1000, ["Fruits"] = 2000, ["Groceries"] = 3000,
            ["Dry Fruits"] = 4000, ["Dairy"] = 5000, ["Bakery"] = 6000,
            ["Meat"] = 7000, ["Beverages"] = 8000
        };
        return map.TryGetValue(category.Trim(), out var b) ? b : 9000;
    }
}
