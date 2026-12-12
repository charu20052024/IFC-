namespace SmartWeighing.Desktop.Data;

public sealed record InitializedDatabaseContext(
    SqliteDatabase Database,
    ProductStore Products,
    PurchaseStore Purchases,
    SaleStore Sales,
    AuthStore Auth,
    TerminalStore Terminals,
    AuthSessionManager Sessions,
    DashboardStore Dashboard,
    ReportsStore Reports) : IDisposable
{
    public void Dispose() => Database.Dispose();
}

/// <summary>
/// Single authoritative orchestrator that initializes SQLite schema/migrations
/// (001 through 010) in their required dependency order without rewriting
/// existing migration history or silently replacing failed databases.
/// </summary>
public static class DatabaseInitializer
{
    public static InitializedDatabaseContext Initialize(
        DatabaseOptions? options = null,
        Func<DateOnly>? todayProvider = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        string terminalId = TerminalStore.LegacyTerminalId)
    {
        var db = new SqliteDatabase(options ?? new DatabaseOptions());
        try
        {
            var products = new ProductStore(db, ownsDatabase: false, todayProvider: todayProvider);
            var purchases = new PurchaseStore(db);
            var sales = new SaleStore(db, todayProvider: todayProvider);
            var auth = new AuthStore(db, utcNow: utcNowProvider);
            var terminals = new TerminalStore(db, utcNow: utcNowProvider);
            DatabaseIntegrityMigration.EnsureMigration011(db);
            var sessions = new AuthSessionManager(auth, utcNow: utcNowProvider, terminalId: terminalId);
            var dashboard = new DashboardStore(db, products, todayProvider);
            var reports = new ReportsStore(db, todayProvider);

            return new InitializedDatabaseContext(
                db,
                products,
                purchases,
                sales,
                auth,
                terminals,
                sessions,
                dashboard,
                reports);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
}
