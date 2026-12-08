using Microsoft.EntityFrameworkCore;
using System.IO;
using WeighPOS.Models;

namespace WeighPOS.Data;

/// <summary>
/// SQLite database context for WeighPOS product catalogue.
/// Database file is stored in the user's local application data folder (not hardcoded).
/// </summary>
public class WeighPOSDbContext : DbContext
{
    private static readonly string DbPath;

    public static string DatabasePath => DbPath;

    static WeighPOSDbContext()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appFolder = Path.Combine(appData, "WeighPOS");
        Directory.CreateDirectory(appFolder);
        DbPath = Path.Combine(appFolder, "weighpos.db");
    }

    public WeighPOSDbContext(DbContextOptions<WeighPOSDbContext> options) : base(options) { }

    public DbSet<Product> Products { get; set; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            optionsBuilder.UseSqlite($"Data Source={DbPath}");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasIndex(p => p.SKU).IsUnique();
            entity.HasIndex(p => p.PLU).IsUnique();
            entity.HasIndex(p => p.Category);
            entity.HasIndex(p => p.IsActive);
            entity.HasIndex(p => p.ProductName);
        });
    }
}
