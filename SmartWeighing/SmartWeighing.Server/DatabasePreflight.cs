using Microsoft.Data.Sqlite;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Server;

/// <summary>
/// Verifies that an existing production database is present and contains the
/// expected schema/migrations before opening it for writes. Prevents silently
/// creating a blank replacement database when a path is missing or corrupt.
/// </summary>
public static class DatabasePreflight
{
    private static readonly string[] RequiredTables =
    [
        "schema_migrations",
        "products",
        "suppliers",
        "purchases",
        "stock_movements",
        "stock_balances",
        "sales",
        "users",
    ];

    private static readonly string[] RequiredMigrations =
    [
        "001_products_baseline",
        "002_purchases_draft_schema",
        "003_purchases_confirmation_stock",
        "004_pos_sales_fefo",
        "005_pos_sales_returns",
        "006_pos_held_bills",
        "007_pos_shifts_cash",
        "008_users_roles_audit",
    ];

    public static void VerifyExistingDatabaseIfRequired(DatabaseOptions dbOptions, bool allowCreateDatabase)
    {
        ArgumentNullException.ThrowIfNull(dbOptions);
        if (allowCreateDatabase)
            return;

        if (!File.Exists(dbOptions.DatabasePath))
        {
            throw new InvalidOperationException(
                $"DATABASE_NOT_FOUND:Configured database does not exist at '{dbOptions.DatabasePath}'. Refusing to create a blank replacement database.");
        }

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbOptions.DatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();

        using var conn = new SqliteConnection(cs);
        try
        {
            conn.Open();
        }
        catch (SqliteException ex)
        {
            throw new InvalidOperationException(
                $"DATABASE_INVALID:Cannot open database at '{dbOptions.DatabasePath}': {ex.Message}",
                ex);
        }

        foreach (var table in RequiredTables)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
            cmd.Parameters.AddWithValue("$name", table);
            if (cmd.ExecuteScalar() is null)
            {
                throw new InvalidOperationException(
                    $"DATABASE_SCHEMA_INVALID:Database at '{dbOptions.DatabasePath}' is missing required table '{table}'.");
            }
        }

        var applied = new HashSet<string>(StringComparer.Ordinal);
        using (var migCmd = conn.CreateCommand())
        {
            migCmd.CommandText = "SELECT version FROM schema_migrations;";
            using var reader = migCmd.ExecuteReader();
            while (reader.Read())
                applied.Add(reader.GetString(0));
        }

        foreach (var mig in RequiredMigrations)
        {
            if (!applied.Contains(mig))
            {
                throw new InvalidOperationException(
                    $"DATABASE_SCHEMA_INVALID:Database at '{dbOptions.DatabasePath}' is missing required migration '{mig}'.");
            }
        }
    }
}
