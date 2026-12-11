using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed record TerminalRecord(
    string Id,
    string Code,
    string Name,
    bool IsActive,
    bool HasSecret,
    int FailedAttempts,
    string? LockedUntilUtc,
    string? LastSeenAtUtc,
    string CreatedAt,
    string UpdatedAt,
    string? CreatedByUserId);

public sealed record EnrollTerminalResult(
    TerminalRecord Terminal,
    string Secret);

public sealed record TerminalVerifyResult(
    bool Succeeded,
    string Code,
    string Message,
    TerminalRecord? Terminal,
    string? LockedUntilUtc = null);

/// <summary>
/// Manages enrolled POS terminals, 256-bit terminal secret hashing/verification,
/// persistent 5-attempt lockout, and migration 009_multi_terminal_enrollment.
/// </summary>
public sealed class TerminalStore
{
    public const string MigrationVersion009 = "009_multi_terminal_enrollment";
    public const string LegacyTerminalId = "term-legacy-pos01";
    public const string LegacyTerminalCode = "POS-01";
    public const int DefaultMaxFailedAttempts = 5;
    public static readonly TimeSpan DefaultLockoutDuration = TimeSpan.FromMinutes(15);

    private static readonly Regex TerminalCodeRegex = new(
        "^[A-Za-z0-9_-]{2,32}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly SqliteDatabase _db;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly int _maxFailedAttempts;
    private readonly TimeSpan _lockoutDuration;

    public TerminalStore(
        SqliteDatabase db,
        Func<DateTimeOffset>? utcNow = null,
        int maxFailedAttempts = DefaultMaxFailedAttempts,
        TimeSpan? lockoutDuration = null,
        bool deferMigration = false)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        if (maxFailedAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(maxFailedAttempts));
        _maxFailedAttempts = maxFailedAttempts;
        _lockoutDuration = lockoutDuration ?? DefaultLockoutDuration;
        if (_lockoutDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lockoutDuration));

        if (!deferMigration)
            EnsureMigration009();
    }

    public static string GenerateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32); // 256-bit cryptographically random secret
        return "gwt_" + Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string HashSecret(string secret)
    {
        if (string.IsNullOrEmpty(secret))
            throw new ArgumentException("Terminal secret cannot be empty.", nameof(secret));

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(digest);
    }

    public static bool VerifySecretHash(string? secret, string? storedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(storedSha256Hex))
            return false;

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(storedSha256Hex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (expectedBytes.Length != 32)
            return false;

        var actualBytes = SHA256.HashData(Encoding.UTF8.GetBytes(secret.Trim()));
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    public void EnsureMigration009(Action<SqliteConnection, SqliteTransaction>? beforeCommitHook = null)
    {
        _db.Write((conn, tx) =>
        {
            if (IsMigrationApplied(conn, tx, MigrationVersion009))
                return;

            var nowUtc = _utcNow().ToString("O", CultureInfo.InvariantCulture);

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS terminals (
                        id                 TEXT PRIMARY KEY,
                        code               TEXT NOT NULL UNIQUE COLLATE NOCASE,
                        name               TEXT NOT NULL,
                        secret_hash        TEXT,
                        is_active          INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0, 1)),
                        failed_attempts    INTEGER NOT NULL DEFAULT 0 CHECK (failed_attempts >= 0),
                        locked_until_utc   TEXT,
                        last_seen_at_utc   TEXT,
                        created_at         TEXT NOT NULL,
                        updated_at         TEXT NOT NULL,
                        created_by_user_id TEXT REFERENCES users(id)
                    );

                    INSERT OR IGNORE INTO terminals (
                        id, code, name, secret_hash, is_active, failed_attempts, locked_until_utc, created_at, updated_at
                    ) VALUES (
                        $legacyId, $legacyCode, 'Primary Counter (POS-01)', NULL, 1, 0, NULL, $nowUtc, $nowUtc
                    );
                    """;
                cmd.Parameters.AddWithValue("$legacyId", LegacyTerminalId);
                cmd.Parameters.AddWithValue("$legacyCode", LegacyTerminalCode);
                cmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                cmd.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "shifts"))
            {
                // Note: shifts.terminal_id is nullable at the SQLite DDL level because SQLite
                // forbids ADD COLUMN ... NOT NULL DEFAULT '...' REFERENCES when PRAGMA foreign_keys=ON.
                // Historical rows are backfilled to 'term-legacy-pos01' below, and BEFORE INSERT /
                // BEFORE UPDATE triggers enforce non-null, non-empty terminal_id on all new writes.
                EnsureColumnExists(conn, tx, "shifts", "terminal_id", "TEXT REFERENCES terminals(id)");

                using var updShifts = conn.CreateCommand();
                updShifts.Transaction = tx;
                updShifts.CommandText =
                    """
                    UPDATE shifts
                    SET terminal_id = $legacyId
                    WHERE terminal_id IS NULL OR trim(terminal_id) = '';

                    CREATE TRIGGER IF NOT EXISTS trg_shifts_require_terminal_insert
                    BEFORE INSERT ON shifts
                    WHEN NEW.terminal_id IS NULL OR trim(NEW.terminal_id) = ''
                    BEGIN
                        SELECT RAISE(ABORT, 'SHIFT_TERMINAL_ID_REQUIRED');
                    END;

                    CREATE TRIGGER IF NOT EXISTS trg_shifts_require_terminal_update
                    BEFORE UPDATE OF terminal_id ON shifts
                    WHEN NEW.terminal_id IS NULL OR trim(NEW.terminal_id) = ''
                    BEGIN
                        SELECT RAISE(ABORT, 'SHIFT_TERMINAL_ID_REQUIRED');
                    END;

                    DROP INDEX IF EXISTS ux_shifts_single_open;
                    CREATE UNIQUE INDEX IF NOT EXISTS ux_shifts_open_per_terminal ON shifts(terminal_id) WHERE status = 'open';
                    CREATE INDEX IF NOT EXISTS ix_shifts_terminal_status ON shifts(terminal_id, status);
                    """;
                updShifts.Parameters.AddWithValue("$legacyId", LegacyTerminalId);
                updShifts.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "products"))
            {
                EnsureColumnExists(conn, tx, "products", "version", "INTEGER NOT NULL DEFAULT 1");
            }

            if (TableExists(conn, tx, "purchases"))
            {
                EnsureColumnExists(conn, tx, "purchases", "version", "INTEGER NOT NULL DEFAULT 1");
                EnsureColumnExists(conn, tx, "purchases", "idempotency_key", "TEXT");
                using var idxPur = conn.CreateCommand();
                idxPur.Transaction = tx;
                idxPur.CommandText =
                    "CREATE UNIQUE INDEX IF NOT EXISTS ux_purchases_idempotency ON purchases(idempotency_key) WHERE idempotency_key IS NOT NULL;";
                idxPur.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "suppliers"))
            {
                EnsureColumnExists(conn, tx, "suppliers", "idempotency_key", "TEXT");
                using var idxSup = conn.CreateCommand();
                idxSup.Transaction = tx;
                idxSup.CommandText =
                    "CREATE UNIQUE INDEX IF NOT EXISTS ux_suppliers_idempotency ON suppliers(idempotency_key) WHERE idempotency_key IS NOT NULL;";
                idxSup.ExecuteNonQuery();
            }

            if (TableExists(conn, tx, "audit_events"))
            {
                EnsureColumnExists(conn, tx, "audit_events", "terminal_id", "TEXT");
            }

            beforeCommitHook?.Invoke(conn, tx);

            _db.RecordMigration(MigrationVersion009, tx);
        });
    }

    public IReadOnlyList<TerminalRecord> ListTerminals()
    {
        return _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, code, name, is_active,
                       (secret_hash IS NOT NULL AND secret_hash <> '') AS has_secret,
                       failed_attempts, locked_until_utc, last_seen_at_utc,
                       created_at, updated_at, created_by_user_id
                FROM terminals
                ORDER BY code COLLATE NOCASE ASC;
                """;
            var list = new List<TerminalRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(MapTerminal(r));
            return list;
        });
    }

    public TerminalRecord? GetTerminalByIdOrCode(string idOrCode)
    {
        if (string.IsNullOrWhiteSpace(idOrCode))
            return null;
        var key = idOrCode.Trim();
        return _db.Read(conn => ReadTerminalByIdOrCode(conn, null, key));
    }

    public EnrollTerminalResult EnrollTerminal(string code, string? name, string? actorUserId, string? actorUsername = null)
    {
        var normalizedCode = ValidateCode(code);
        var displayName = string.IsNullOrWhiteSpace(name) ? normalizedCode : name.Trim();
        var secret = GenerateSecret();
        var secretHash = HashSecret(secret);
        var nowUtc = _utcNow().ToString("O", CultureInfo.InvariantCulture);

        var terminal = _db.Write((conn, tx) =>
        {
            var existing = ReadTerminalRowByCode(conn, tx, normalizedCode);
            string terminalId;

            if (existing is not null)
            {
                if (!string.IsNullOrEmpty(existing.SecretHash))
                {
                    throw new InvalidOperationException(
                        $"DUPLICATE_TERMINAL:Terminal '{existing.Code}' is already enrolled. Use secret rotation if re-issuing credentials.");
                }

                // Upgrade legacy unenrolled POS-01 record in place, preserving its permanent internal ID.
                terminalId = existing.Id;
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText =
                    """
                    UPDATE terminals
                    SET name = $name,
                        secret_hash = $hash,
                        is_active = 1,
                        failed_attempts = 0,
                        locked_until_utc = NULL,
                        updated_at = $now,
                        created_by_user_id = COALESCE(created_by_user_id, $actorId)
                    WHERE id = $id;
                    """;
                upd.Parameters.AddWithValue("$name", displayName);
                upd.Parameters.AddWithValue("$hash", secretHash);
                upd.Parameters.AddWithValue("$now", nowUtc);
                upd.Parameters.AddWithValue("$actorId", (object?)actorUserId ?? DBNull.Value);
                upd.Parameters.AddWithValue("$id", terminalId);
                upd.ExecuteNonQuery();
            }
            else
            {
                terminalId = "term-" + Guid.NewGuid().ToString("N")[..12];
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText =
                    """
                    INSERT INTO terminals (
                        id, code, name, secret_hash, is_active, failed_attempts,
                        locked_until_utc, last_seen_at_utc, created_at, updated_at, created_by_user_id
                    ) VALUES (
                        $id, $code, $name, $hash, 1, 0,
                        NULL, NULL, $now, $now, $actorId
                    );
                    """;
                ins.Parameters.AddWithValue("$id", terminalId);
                ins.Parameters.AddWithValue("$code", normalizedCode);
                ins.Parameters.AddWithValue("$name", displayName);
                ins.Parameters.AddWithValue("$hash", secretHash);
                ins.Parameters.AddWithValue("$now", nowUtc);
                ins.Parameters.AddWithValue("$actorId", (object?)actorUserId ?? DBNull.Value);
                ins.ExecuteNonQuery();
            }

            InsertAudit(
                conn, tx, nowUtc,
                eventType: "terminal.enrolled",
                outcome: "success",
                actorUserId: actorUserId,
                actorUsername: actorUsername,
                terminalId: terminalId,
                targetId: terminalId,
                detailsJson: $"{{\"code\":\"{EscapeJson(normalizedCode)}\"}}");

            return ReadTerminalByIdOrCode(conn, tx, terminalId)!;
        });

        return new EnrollTerminalResult(terminal, secret);
    }

    public EnrollTerminalResult RotateTerminalSecret(string idOrCode, string? actorUserId, string? actorUsername = null)
    {
        var key = (idOrCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("TERMINAL_NOT_FOUND:Terminal identifier is required.");

        var newSecret = GenerateSecret();
        var newHash = HashSecret(newSecret);
        var nowUtc = _utcNow().ToString("O", CultureInfo.InvariantCulture);

        var terminal = _db.Write((conn, tx) =>
        {
            var existing = ReadTerminalByIdOrCode(conn, tx, key)
                ?? throw new InvalidOperationException($"TERMINAL_NOT_FOUND:Terminal '{key}' was not found.");

            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText =
                """
                UPDATE terminals
                SET secret_hash = $hash,
                    failed_attempts = 0,
                    locked_until_utc = NULL,
                    updated_at = $now
                WHERE id = $id;
                """;
            upd.Parameters.AddWithValue("$hash", newHash);
            upd.Parameters.AddWithValue("$now", nowUtc);
            upd.Parameters.AddWithValue("$id", existing.Id);
            upd.ExecuteNonQuery();

            InsertAudit(
                conn, tx, nowUtc,
                eventType: "terminal.secret_rotated",
                outcome: "success",
                actorUserId: actorUserId,
                actorUsername: actorUsername,
                terminalId: existing.Id,
                targetId: existing.Id,
                detailsJson: $"{{\"code\":\"{EscapeJson(existing.Code)}\"}}");

            return ReadTerminalByIdOrCode(conn, tx, existing.Id)!;
        });

        return new EnrollTerminalResult(terminal, newSecret);
    }

    public TerminalRecord SetTerminalActive(string idOrCode, bool isActive, string? actorUserId, string? actorUsername = null)
    {
        var key = (idOrCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("TERMINAL_NOT_FOUND:Terminal identifier is required.");

        var nowUtc = _utcNow().ToString("O", CultureInfo.InvariantCulture);

        return _db.Write((conn, tx) =>
        {
            var existing = ReadTerminalByIdOrCode(conn, tx, key)
                ?? throw new InvalidOperationException($"TERMINAL_NOT_FOUND:Terminal '{key}' was not found.");

            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText =
                """
                UPDATE terminals
                SET is_active = $active,
                    updated_at = $now
                WHERE id = $id;
                """;
            upd.Parameters.AddWithValue("$active", isActive ? 1 : 0);
            upd.Parameters.AddWithValue("$now", nowUtc);
            upd.Parameters.AddWithValue("$id", existing.Id);
            upd.ExecuteNonQuery();

            InsertAudit(
                conn, tx, nowUtc,
                eventType: isActive ? "terminal.activated" : "terminal.revoked",
                outcome: "success",
                actorUserId: actorUserId,
                actorUsername: actorUsername,
                terminalId: existing.Id,
                targetId: existing.Id,
                detailsJson: $"{{\"code\":\"{EscapeJson(existing.Code)}\",\"isActive\":{(isActive ? "true" : "false")}}}");

            return ReadTerminalByIdOrCode(conn, tx, existing.Id)!;
        });
    }

    public TerminalVerifyResult VerifyTerminalCredentials(string idOrCode, string secret)
    {
        var key = (idOrCode ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(secret))
        {
            return new TerminalVerifyResult(false, "INVALID_TERMINAL_CREDENTIALS", "Terminal ID and secret are required.", null);
        }

        var now = _utcNow();
        var nowUtc = now.ToString("O", CultureInfo.InvariantCulture);

        return _db.Write((conn, tx) =>
        {
            var row = ReadTerminalRowByIdOrCode(conn, tx, key);
            if (row is null)
            {
                _ = VerifySecretHash(secret, null);
                InsertAudit(conn, tx, nowUtc, "terminal.auth_failed", "failure", null, null, null, key, """{"reason":"unknown_terminal"}""");
                return new TerminalVerifyResult(false, "INVALID_TERMINAL_CREDENTIALS", "Invalid terminal credentials.", null);
            }

            if (TryGetActiveLockout(row.LockedUntilUtc, now, out var lockedUntilText))
            {
                InsertAudit(conn, tx, nowUtc, "terminal.auth_blocked_locked", "denied", null, null, row.Id, row.Id,
                    $"{{\"lockedUntilUtc\":\"{EscapeJson(lockedUntilText)}\"}}");
                return new TerminalVerifyResult(false, "TERMINAL_LOCKED", $"Terminal '{row.Code}' is locked until {lockedUntilText}.", null, lockedUntilText);
            }

            if (!row.IsActive)
            {
                InsertAudit(conn, tx, nowUtc, "terminal.auth_denied_revoked", "denied", null, null, row.Id, row.Id, """{"reason":"revoked"}""");
                return new TerminalVerifyResult(false, "TERMINAL_REVOKED", $"Terminal '{row.Code}' has been revoked.", null);
            }

            if (string.IsNullOrWhiteSpace(row.SecretHash))
            {
                InsertAudit(conn, tx, nowUtc, "terminal.auth_denied_unenrolled", "denied", null, null, row.Id, row.Id, """{"reason":"unenrolled"}""");
                return new TerminalVerifyResult(false, "TERMINAL_NOT_ENROLLED", $"Terminal '{row.Code}' is not enrolled.", null);
            }

            if (!VerifySecretHash(secret, row.SecretHash))
            {
                var nextFailed = row.FailedAttempts + 1;
                string? newLockedUntil = null;
                if (nextFailed >= _maxFailedAttempts)
                    newLockedUntil = now.Add(_lockoutDuration).ToString("O", CultureInfo.InvariantCulture);

                using var failUpd = conn.CreateCommand();
                failUpd.Transaction = tx;
                failUpd.CommandText =
                    """
                    UPDATE terminals
                    SET failed_attempts = $failed,
                        locked_until_utc = $lockedUntil,
                        updated_at = $now
                    WHERE id = $id;
                    """;
                failUpd.Parameters.AddWithValue("$failed", nextFailed);
                failUpd.Parameters.AddWithValue("$lockedUntil", (object?)newLockedUntil ?? DBNull.Value);
                failUpd.Parameters.AddWithValue("$now", nowUtc);
                failUpd.Parameters.AddWithValue("$id", row.Id);
                failUpd.ExecuteNonQuery();

                var locked = newLockedUntil is not null;
                InsertAudit(
                    conn, tx, nowUtc,
                    locked ? "terminal.locked" : "terminal.auth_failed",
                    locked ? "denied" : "failure",
                    null, null, row.Id, row.Id,
                    locked
                        ? $"{{\"failedAttempts\":{nextFailed},\"lockedUntilUtc\":\"{EscapeJson(newLockedUntil!)}\"}}"
                        : $"{{\"failedAttempts\":{nextFailed}}}");

                return new TerminalVerifyResult(
                    false,
                    locked ? "TERMINAL_LOCKED" : "INVALID_TERMINAL_CREDENTIALS",
                    locked
                        ? $"Too many failed terminal attempts. Terminal '{row.Code}' locked until {newLockedUntil}."
                        : "Invalid terminal credentials.",
                    null,
                    newLockedUntil);
            }

            using (var okUpd = conn.CreateCommand())
            {
                okUpd.Transaction = tx;
                okUpd.CommandText =
                    """
                    UPDATE terminals
                    SET failed_attempts = 0,
                        locked_until_utc = NULL,
                        last_seen_at_utc = $now,
                        updated_at = $now
                    WHERE id = $id;
                    """;
                okUpd.Parameters.AddWithValue("$now", nowUtc);
                okUpd.Parameters.AddWithValue("$id", row.Id);
                okUpd.ExecuteNonQuery();
            }

            var verified = ReadTerminalByIdOrCode(conn, tx, row.Id)!;
            return new TerminalVerifyResult(true, "TERMINAL_VERIFIED", "Terminal verified.", verified);
        });
    }

    private static string ValidateCode(string code)
    {
        var trimmed = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (!TerminalCodeRegex.IsMatch(trimmed))
            throw new InvalidOperationException("INVALID_TERMINAL_CODE:Terminal code must be 2-32 characters of A-Z, 0-9, '-', or '_'.");
        return trimmed;
    }

    private static bool TryGetActiveLockout(string? lockedUntilUtc, DateTimeOffset now, out string lockedUntilText)
    {
        lockedUntilText = string.Empty;
        if (string.IsNullOrWhiteSpace(lockedUntilUtc))
            return false;
        if (!DateTimeOffset.TryParse(lockedUntilUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var until))
            return false;
        if (now >= until)
            return false;
        lockedUntilText = until.ToString("O", CultureInfo.InvariantCulture);
        return true;
    }

    private static TerminalRecord? ReadTerminalByIdOrCode(SqliteConnection conn, SqliteTransaction? tx, string key)
    {
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT id, code, name, is_active,
                   (secret_hash IS NOT NULL AND secret_hash <> '') AS has_secret,
                   failed_attempts, locked_until_utc, last_seen_at_utc,
                   created_at, updated_at, created_by_user_id
            FROM terminals
            WHERE id = $k OR code = $k COLLATE NOCASE
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        using var r = cmd.ExecuteReader();
        return r.Read() ? MapTerminal(r) : null;
    }

    private static RawTerminalRow? ReadTerminalRowByCode(SqliteConnection conn, SqliteTransaction? tx, string code)
    {
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT id, code, name, secret_hash, is_active, failed_attempts, locked_until_utc
            FROM terminals
            WHERE code = $c COLLATE NOCASE
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$c", code);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new RawTerminalRow(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.GetInt64(4) == 1,
            r.GetInt32(5),
            r.IsDBNull(6) ? null : r.GetString(6));
    }

    private static RawTerminalRow? ReadTerminalRowByIdOrCode(SqliteConnection conn, SqliteTransaction? tx, string key)
    {
        using var cmd = conn.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            """
            SELECT id, code, name, secret_hash, is_active, failed_attempts, locked_until_utc
            FROM terminals
            WHERE id = $k OR code = $k COLLATE NOCASE
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new RawTerminalRow(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.GetInt64(4) == 1,
            r.GetInt32(5),
            r.IsDBNull(6) ? null : r.GetString(6));
    }

    private static TerminalRecord MapTerminal(SqliteDataReader r) =>
        new(
            Id: r.GetString(0),
            Code: r.GetString(1),
            Name: r.GetString(2),
            IsActive: r.GetInt64(3) == 1,
            HasSecret: r.GetInt64(4) == 1,
            FailedAttempts: r.GetInt32(5),
            LockedUntilUtc: r.IsDBNull(6) ? null : r.GetString(6),
            LastSeenAtUtc: r.IsDBNull(7) ? null : r.GetString(7),
            CreatedAt: r.GetString(8),
            UpdatedAt: r.GetString(9),
            CreatedByUserId: r.IsDBNull(10) ? null : r.GetString(10));

    private static void InsertAudit(
        SqliteConnection conn,
        SqliteTransaction tx,
        string occurredAt,
        string eventType,
        string outcome,
        string? actorUserId,
        string? actorUsername,
        string? terminalId,
        string? targetId,
        string detailsJson)
    {
        if (!TableExists(conn, tx, "audit_events"))
            return;

        EnsureColumnExists(conn, tx, "audit_events", "terminal_id", "TEXT");

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO audit_events (
                id, occurred_at, event_type, actor_user_id, actor_username,
                target_type, target_id, outcome, details_json, terminal_id
            ) VALUES (
                $id, $occ, $type, $actorId, $actorName,
                'terminal', $targetId, $outcome, $details, $termId
            );
            """;
        cmd.Parameters.AddWithValue("$id", "aud-" + Guid.NewGuid().ToString("N")[..12]);
        cmd.Parameters.AddWithValue("$occ", occurredAt);
        cmd.Parameters.AddWithValue("$type", eventType);
        cmd.Parameters.AddWithValue("$actorId", (object?)actorUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$actorName", (object?)actorUsername ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$targetId", (object?)targetId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$details", detailsJson);
        cmd.Parameters.AddWithValue("$termId", (object?)terminalId ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static bool IsMigrationApplied(SqliteConnection conn, SqliteTransaction tx, string version)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM schema_migrations WHERE version = $v LIMIT 1;";
        cmd.Parameters.AddWithValue("$v", version);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool TableExists(SqliteConnection conn, SqliteTransaction tx, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $t LIMIT 1;";
        cmd.Parameters.AddWithValue("$t", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static void EnsureColumnExists(
        SqliteConnection conn,
        SqliteTransaction tx,
        string tableName,
        string columnName,
        string columnTypeSql)
    {
        using var check = conn.CreateCommand();
        check.Transaction = tx;
        check.CommandText = $"PRAGMA table_info({tableName});";
        using var r = check.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }
        r.Close();

        using var alter = conn.CreateCommand();
        alter.Transaction = tx;
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnTypeSql};";
        alter.ExecuteNonQuery();
    }

    private static string EscapeJson(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal);

    private sealed record RawTerminalRow(
        string Id,
        string Code,
        string Name,
        string? SecretHash,
        bool IsActive,
        int FailedAttempts,
        string? LockedUntilUtc);
}
