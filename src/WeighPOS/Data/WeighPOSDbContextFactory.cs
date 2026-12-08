using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using WeighPOS.Data;

namespace WeighPOS.Data;

/// <summary>
/// Design-time factory for EF Core tooling (migrations).
/// Provides a DbContext without requiring application startup.
/// </summary>
public class WeighPOSDbContextFactory : IDesignTimeDbContextFactory<WeighPOSDbContext>
{
    public WeighPOSDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<WeighPOSDbContext>();
        optionsBuilder.UseSqlite("Data Source=weighpos-design.db");
        return new WeighPOSDbContext(optionsBuilder.Options);
    }
}
