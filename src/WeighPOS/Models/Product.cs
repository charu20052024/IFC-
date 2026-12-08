using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace WeighPOS.Models;

/// <summary>
/// Product entity persisted in SQLite.
/// Fields match the React Product contract so the WebView2 bridge can serialize/deserialize without a mapping layer.
/// Complex nested objects (images, barcodes, supplier mapping, non-scale conversion) are stored as JSON text.
/// </summary>
[Table("Products")]
public class Product
{
    [Key]
    [Column("Id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [MaxLength(100)]
    [Column("ProductName")]
    public string ProductName { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    [Column("SKU")]
    public string SKU { get; set; } = string.Empty;

    [Required]
    [MaxLength(20)]
    [Column("PLU")]
    public string PLU { get; set; } = string.Empty;

[MaxLength(100)]
[Column("Barcode")]
public string? Barcode { get; set; }

[MaxLength(100)]
[Column("Brand")]
public string? Brand { get; set; }

[Required]
[MaxLength(100)]
[Column("Category")]
public string Category { get; set; } = string.Empty;

    [Required]
    [MaxLength(20)]
    [Column("SellingMode")]
    public string SellingMode { get; set; } = "weight";

    [Required]
    [MaxLength(20)]
    [Column("Unit")]
    public string Unit { get; set; } = "kg";

    [Column("PurchasePrice", TypeName = "decimal(18,4)")]
    public decimal PurchasePrice { get; set; }

    [Column("SellingPrice", TypeName = "decimal(18,4)")]
    public decimal SellingPrice { get; set; }

    [Column("TaxPercentage", TypeName = "decimal(5,2)")]
    public decimal TaxPercentage { get; set; }

    [Column("OpeningStock", TypeName = "decimal(18,4)")]
    public decimal? OpeningStock { get; set; }

    [Column("MinimumStockAlert", TypeName = "decimal(18,4)")]
    public decimal? MinimumStockAlert { get; set; }

    [MaxLength(1000)]
    [Column("Description")]
    public string? Description { get; set; }

    [Column("CreatedAt")]
    public string CreatedAt { get; set; } = DateTime.UtcNow.ToString("o");

    [Column("UpdatedAt")]
    public string UpdatedAt { get; set; } = DateTime.UtcNow.ToString("o");

    [Column("IsActive")]
    public bool IsActive { get; set; } = true;

    // ── Additional fields required by the React Product contract ──
    [MaxLength(100)]
    [Column("InternalId")]
    public string? InternalId { get; set; }

    [MaxLength(50)]
    [Column("ShortLabel")]
    public string? ShortLabel { get; set; }

    [MaxLength(100)]
    [Column("NameTamil")]
    public string? NameTamil { get; set; }

    [Column("IsFavorite")]
    public bool IsFavorite { get; set; }

    [Column("ImagesJson", TypeName = "text")]
    public string? ImagesJson { get; set; }

    [Column("BarcodesJson", TypeName = "text")]
    public string? BarcodesJson { get; set; }

    [Column("PricingBaseQty", TypeName = "decimal(18,4)")]
    public decimal PricingBaseQty { get; set; } = 1;

    [Column("MinSaleQty", TypeName = "decimal(18,4)")]
    public decimal? MinSaleQty { get; set; }

    [Column("MaxSaleQty", TypeName = "decimal(18,4)")]
    public decimal? MaxSaleQty { get; set; }

    [Column("WeightModeApprovedTare", TypeName = "decimal(18,4)")]
    public decimal? WeightModeApprovedTare { get; set; }

    [Column("PrepackWeight", TypeName = "decimal(18,4)")]
    public decimal? PrepackWeight { get; set; }

    [MaxLength(20)]
    [Column("PrepackUnit")]
    public string? PrepackUnit { get; set; }

    [Column("PricePerPack", TypeName = "decimal(18,4)")]
    public decimal? PricePerPack { get; set; }

    [Column("NonScaleConversionJson", TypeName = "text")]
    public string? NonScaleConversionJson { get; set; }

    [Column("Mrp", TypeName = "decimal(18,4)")]
    public decimal? Mrp { get; set; }

    [MaxLength(20)]
    [Column("TaxCategory")]
    public string? TaxCategory { get; set; }

    [MaxLength(20)]
    [Column("HsnCode")]
    public string? HsnCode { get; set; }

    [Column("ReorderThreshold", TypeName = "decimal(18,4)")]
    public decimal? ReorderThreshold { get; set; }

    [Column("BatchTracking")]
    public bool BatchTracking { get; set; }

    [Column("ExpiryTracking")]
    public bool ExpiryTracking { get; set; }

    [Column("MaxStockAlert", TypeName = "decimal(18,4)")]
    public decimal? MaxStockAlert { get; set; }

    [Column("SupplierMappingJson", TypeName = "text")]
    public string? SupplierMappingJson { get; set; }

    [Column("CurrentStock", TypeName = "decimal(18,4)")]
    public decimal? CurrentStock { get; set; }

    // ── Helper: deserialize JSON columns ──
    public List<string>? Images => string.IsNullOrEmpty(ImagesJson) ? null : JsonSerializer.Deserialize<List<string>>(ImagesJson);
    public List<string>? BarcodesList => string.IsNullOrEmpty(BarcodesJson) ? null : JsonSerializer.Deserialize<List<string>>(BarcodesJson);
    public Dictionary<string, object>? SupplierMapping => string.IsNullOrEmpty(SupplierMappingJson) ? null : JsonSerializer.Deserialize<Dictionary<string, object>>(SupplierMappingJson);
    public Dictionary<string, object>? NonScaleConversion => string.IsNullOrEmpty(NonScaleConversionJson) ? null : JsonSerializer.Deserialize<Dictionary<string, object>>(NonScaleConversionJson);
}
