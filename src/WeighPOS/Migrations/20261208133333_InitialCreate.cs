using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WeighPOS.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Products",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProductName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SKU = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    PLU = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Barcode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Category = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SellingMode = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    PurchasePrice = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    SellingPrice = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    TaxPercentage = table.Column<decimal>(type: "decimal(5,2)", nullable: false),
                    OpeningStock = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    MinimumStockAlert = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    InternalId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ShortLabel = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    NameTamil = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    IsFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    ImagesJson = table.Column<string>(type: "text", nullable: true),
                    BarcodesJson = table.Column<string>(type: "text", nullable: true),
                    PricingBaseQty = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    MinSaleQty = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    MaxSaleQty = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    WeightModeApprovedTare = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    PrepackWeight = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    PrepackUnit = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    PricePerPack = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    NonScaleConversionJson = table.Column<string>(type: "text", nullable: true),
                    Mrp = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    TaxCategory = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    HsnCode = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    ReorderThreshold = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    BatchTracking = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExpiryTracking = table.Column<bool>(type: "INTEGER", nullable: false),
                    MaxStockAlert = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    SupplierMappingJson = table.Column<string>(type: "text", nullable: true),
                    CurrentStock = table.Column<decimal>(type: "decimal(18,4)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Products", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Products_Category",
                table: "Products",
                column: "Category");

            migrationBuilder.CreateIndex(
                name: "IX_Products_IsActive",
                table: "Products",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_Products_PLU",
                table: "Products",
                column: "PLU",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Products_ProductName",
                table: "Products",
                column: "ProductName");

            migrationBuilder.CreateIndex(
                name: "IX_Products_SKU",
                table: "Products",
                column: "SKU",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Products");
        }
    }
}
