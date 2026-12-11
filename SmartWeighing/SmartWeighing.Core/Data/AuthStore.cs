using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed record RoleDefinition(
    string Code,
    string Name,
    string Description,
    bool IsSystem,
    IReadOnlyList<string> Permissions);

public sealed record UserRecord(
    string Id,
    string Username,
    string DisplayName,
    bool IsActive,
    int FailedAttempts,
    string? LockedUntilUtc,
    string? LastLoginAtUtc,
    string? PasswordChangedAtUtc,
    string CreatedAt,
    string UpdatedAt,
    IReadOnlyList<string> Roles,
    bool HasPin = false);

public sealed record BootstrapOwnerInput(
    string Username,
    string DisplayName,
    string Password);

public sealed record BootstrapOwnerResult(
    UserRecord User,
    string RecoveryKey);

public sealed record AuthAttemptResult(
    bool Succeeded,
    string Code,
    string Message,
    UserRecord? User,
    IReadOnlyList<string> Permissions,
    int RemainingAttemptsBeforeLockout,
    string? LockedUntilUtc);

public sealed record RecoveryPasswordResetResult(
    bool Succeeded,
    string Code,
    string Message,
    UserRecord? User,
    string? NewRecoveryKey,
    string? LockedUntilUtc);

public sealed record CreateUserInput(
    string Username,
    string DisplayName,
    string Password,
    IReadOnlyList<string> RoleCodes,
    string? Pin = null,
    bool IsActive = true);

public sealed record AuditEventInput(
    string EventType,
    string Outcome,
    string? ActorUserId = null,
    string? ActorUsername = null,
    string? TargetType = null,
    string? TargetId = null,
    string DetailsJson = "{}",
    string? TerminalId = null);

public sealed record AuditEventRecord(
    string Id,
    string OccurredAt,
    string EventType,
    string Outcome,
    string? ActorUserId,
    string? ActorUsername,
    string? TargetType,
    string? TargetId,
    string DetailsJson,
    string? TerminalId = null);

public sealed record AuthenticatedActor(
    string UserId,
    string Username,
    string DisplayName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    string? TerminalId = null,
    bool HasPin = false);

public sealed class AuthStore
{
    public const string MigrationVersion008 = "008_users_roles_audit";
    public const int DefaultPbkdf2Iterations = 310_000;
    public const int MinimumPbkdf2Iterations = 310_000;
    public const int SaltByteLength = 16;
    public const int HashByteLength = 32;
    public const int MinimumPasswordLength = 8;
    public const int DefaultMaxFailedAttempts = 5;
    public static readonly TimeSpan DefaultLockoutDuration = TimeSpan.FromMinutes(15);

    private const string HashAlgorithmPrefix = "pbkdf2-sha256";
    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private static readonly Regex UsernameRegex = new(
        "^[A-Za-z0-9._-]{3,48}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PinRegex = new(
        "^[0-9]{4,8}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly (string Code, string Description)[] SystemPermissions =
    [
        ("users.manage", "Create, update, assign roles, and deactivate non-protected user accounts"),
        ("device.configure", "Configure weighing scale, printer, and terminal hardware settings"),
        ("pricing.write", "Edit product catalogue prices, tax rates, and cost settings"),
        ("weighing.capture", "Capture weight from connected or simulated weighing scale"),
        ("labels.print", "Print product and barcode weight labels"),
        ("pos.sell", "Create and finalize point-of-sale checkout bills"),
        ("pos.discount_override", "Apply line or bill-level discount overrides"),
        ("pos.return_request", "Initiate customer sales return requests"),
        ("pos.return_approve", "Approve sales returns and cash/stock refunds"),
        ("pos.held_reprice", "Reprice held bills to current catalogue prices"),
        ("pos.shift.open", "Open a POS shift with opening cash float"),
        ("pos.shift.close", "Close an active POS shift and record cash count"),
        ("pos.cash_movement", "Record cash paid-in or paid-out movements during a shift"),
        ("pos.variance_approve", "Approve closed-shift cash discrepancies"),
        ("purchases.write", "Create, edit, confirm, and cancel purchase receipts"),
        ("inventory.adjust", "Record opening stock, wastage, and manual stock adjustments"),
        ("reports.read_all", "View all store sales, shift, purchase, and margin reports"),
        ("reports.read_own", "View own shift and operator activity summaries"),
        ("reports.read_stock", "View inventory balance and stock movement reports"),
        ("backup.run", "Create database backups"),
        ("restore.run", "Restore database from backup snapshots"),
        ("audit.read", "Read immutable security and operational audit events"),
    ];

    private static readonly (string Code, string Name, string Description, string[] Permissions)[] SystemRoles =
    [
        (
            "owner",
            "Owner/Admin",
            "Full system administration, user and backup recovery control, and all operational permissions",
            SystemPermissions.Select(p => p.Code).ToArray()
        ),
        (
            "manager",
            "Manager",
            "Store operations supervisor with override, return approval, purchasing, and full reporting access",
            [
                "users.manage",
                "device.configure",
                "pricing.write",
                "weighing.capture",
                "labels.print",
                "pos.sell",
                "pos.discount_override",
                "pos.return_request",
                "pos.return_approve",
                "pos.held_reprice",
                "pos.shift.open",
                "pos.shift.close",
                "pos.cash_movement",
                "pos.variance_approve",
                "purchases.write",
                "inventory.adjust",
                "reports.read_all",
                "backup.run",
                "audit.read",
            ]
        ),
        (
            "cashier",
            "Cashier",
            "Front-counter weighing, label printing, POS checkout, shift float handling, and return intake",
            [
                "weighing.capture",
                "labels.print",
                "pos.sell",
                "pos.return_request",
                "pos.shift.open",
                "pos.shift.close",
                "pos.cash_movement",
                "reports.read_own",
            ]
        ),
        (
            "weighing_operator",
            "Weighing operator",
            "Scale weight capture and label printing without POS checkout or pricing access",
            [
                "weighing.capture",
                "labels.print",
                "reports.read_own",
            ]
        ),
        (
            "inventory_clerk",
            "Inventory clerk",
            "Receiving purchase drafts/confirmations and stock ledger entry without POS checkout access",
            [
                "purchases.write",
                "inventory.adjust",
                "reports.read_stock",
            ]
        ),
        (
            "auditor",
            "Auditor",
            "Read-only visibility across store reports and immutable audit logs",
            [
                "reports.read_all",
                "audit.read",
            ]
        ),
    ];

    private static readonly (string Table, (string Column, string Definition)[] Columns)[] OperationalAttributionColumns =
    [
        (
            "sales",
            [
                ("actor_user_id", "TEXT REFERENCES users(id)"),
                ("actor_name", "TEXT"),
                ("approved_by_user_id", "TEXT REFERENCES users(id)"),
                ("terminal_id", "TEXT"),
            ]
        ),
        (
            "returns",
            [
                ("actor_user_id", "TEXT REFERENCES users(id)"),
                ("actor_name", "TEXT"),
                ("approved_by_user_id", "TEXT REFERENCES users(id)"),
                ("terminal_id", "TEXT"),
            ]
        ),
        (
            "shifts",
            [
                ("opened_by_user_id", "TEXT REFERENCES users(id)"),
                ("closed_by_user_id", "TEXT REFERENCES users(id)"),
                ("variance_approved_by_user_id", "TEXT REFERENCES users(id)"),
            ]
        ),
        (
            "cash_movements",
            [
                ("actor_user_id", "TEXT REFERENCES users(id)"),
                ("actor_name", "TEXT"),
            ]
        ),
        (
            "carts",
            [
                ("actor_user_id", "TEXT REFERENCES users(id)"),
                ("actor_name", "TEXT"),
            ]
        ),
        (
            "purchases",
            [
                ("actor_user_id", "TEXT REFERENCES users(id)"),
                ("actor_name", "TEXT"),
                ("approved_by_user_id", "TEXT REFERENCES users(id)"),
            ]
        ),
        (
            "stock_movements",
            [
                ("actor_user_id", "TEXT REFERENCES users(id)"),
                ("actor_name", "TEXT"),
                ("approved_by_user_id", "TEXT REFERENCES users(id)"),
            ]
        ),
    ];

    private readonly SqliteDatabase _db;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly int _maxFailedAttempts;
    private readonly TimeSpan _lockoutDuration;
    private readonly int _hashIterations;

    public AuthStore(
        SqliteDatabase db,
        Func<DateTimeOffset>? utcNow = null,
        int maxFailedAttempts = DefaultMaxFailedAttempts,
        TimeSpan? lockoutDuration = null,
        int hashIterations = DefaultPbkdf2Iterations)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        if (maxFailedAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(maxFailedAttempts), "Max failed attempts must be at least 1.");
        if (hashIterations < MinimumPbkdf2Iterations)
            throw new ArgumentOutOfRangeException(nameof(hashIterations), $"PBKDF2 iterations must be at least {MinimumPbkdf2Iterations}.");

        _maxFailedAttempts = maxFailedAttempts;
        _lockoutDuration = lockoutDuration ?? DefaultLockoutDuration;
        if (_lockoutDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lockoutDuration), "Lockout duration must be positive.");
        _hashIterations = hashIterations;

        EnsureSchema();
    }

    public static string HashSecret(string secret, int iterations = DefaultPbkdf2Iterations)
    {
        if (string.IsNullOrEmpty(secret))
            throw new ArgumentException("Secret cannot be empty.", nameof(secret));
        if (iterations < MinimumPbkdf2Iterations)
            throw new ArgumentOutOfRangeException(nameof(iterations), $"PBKDF2 iterations must be at least {MinimumPbkdf2Iterations}.");

        var salt = RandomNumberGenerator.GetBytes(SaltByteLength);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            secret,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashByteLength);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{HashAlgorithmPrefix}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}");
    }

    public static bool VerifySecret(string secret, string? encodedHash)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrWhiteSpace(encodedHash))
            return false;

        var parts = encodedHash.Split('$');
        if (parts.Length != 4)
            return false;
        if (!string.Equals(parts[0], HashAlgorithmPrefix, StringComparison.Ordinal))
            return false;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var iterations)
            || iterations < MinimumPbkdf2Iterations)
            return false;

        byte[] salt;
        byte[] expectedHash;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expectedHash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length < SaltByteLength || expectedHash.Length != HashByteLength)
            return false;

        var actualHash = Rfc2898DeriveBytes.Pbkdf2(
            secret,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    public void EnsureSchema()
    {
        _db.Write((conn, tx) =>
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS users (
                        id TEXT PRIMARY KEY,
                        username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                        display_name TEXT NOT NULL,
                        password_hash TEXT NOT NULL,
                        pin_hash TEXT,
                        recovery_key_hash TEXT,
                        is_active INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0, 1)),
                        failed_attempts INTEGER NOT NULL DEFAULT 0 CHECK (failed_attempts >= 0),
                        locked_until_utc TEXT,
                        last_login_at_utc TEXT,
                        password_changed_at_utc TEXT,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS roles (
                        code TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        description TEXT NOT NULL,
                        is_system INTEGER NOT NULL DEFAULT 1 CHECK (is_system IN (0, 1))
                    );

                    CREATE TABLE IF NOT EXISTS permissions (
                        code TEXT PRIMARY KEY,
                        description TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS role_permissions (
                        role_code TEXT NOT NULL REFERENCES roles(code) ON DELETE CASCADE,
                        permission_code TEXT NOT NULL REFERENCES permissions(code) ON DELETE CASCADE,
                        PRIMARY KEY (role_code, permission_code)
                    );

                    CREATE TABLE IF NOT EXISTS user_roles (
                        user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                        role_code TEXT NOT NULL REFERENCES roles(code) ON DELETE CASCADE,
                        assigned_at TEXT NOT NULL,
                        assigned_by_user_id TEXT REFERENCES users(id),
                        PRIMARY KEY (user_id, role_code)
                    );
                    CREATE INDEX IF NOT EXISTS idx_user_roles_role ON user_roles(role_code);

                    CREATE TABLE IF NOT EXISTS audit_events (
                        id TEXT PRIMARY KEY,
                        occurred_at TEXT NOT NULL,
                        event_type TEXT NOT NULL,
                        actor_user_id TEXT REFERENCES users(id),
                        actor_username TEXT,
                        target_type TEXT,
                        target_id TEXT,
                        outcome TEXT NOT NULL CHECK (outcome IN ('success', 'failure', 'denied')),
                        details_json TEXT NOT NULL DEFAULT '{}'
                    );
                    CREATE INDEX IF NOT EXISTS idx_audit_events_occurred ON audit_events(occurred_at DESC);
                    CREATE INDEX IF NOT EXISTS idx_audit_events_type ON audit_events(event_type);
                    CREATE INDEX IF NOT EXISTS idx_audit_events_actor ON audit_events(actor_user_id);

                    CREATE TRIGGER IF NOT EXISTS trg_audit_events_no_update
                    BEFORE UPDATE ON audit_events
                    BEGIN
                        SELECT RAISE(ABORT, 'AUDIT_EVENTS_APPEND_ONLY');
                    END;

                    CREATE TRIGGER IF NOT EXISTS trg_audit_events_no_delete
                    BEFORE DELETE ON audit_events
                    BEGIN
                        SELECT RAISE(ABORT, 'AUDIT_EVENTS_APPEND_ONLY');
                    END;
                    """;
                cmd.ExecuteNonQuery();
            }

            SeedRolesAndPermissions(conn, tx);
            EnsureAttributionColumns(conn, tx);
            _db.RecordMigration(MigrationVersion008, tx);
        });
    }

    public static void EnsureAttributionColumns(SqliteConnection conn, SqliteTransaction? tx = null)
    {
        foreach (var (table, columns) in OperationalAttributionColumns)
        {
            if (!TableExists(conn, tx, table))
                continue;

            foreach (var (column, definition) in columns)
            {
                EnsureColumnExists(conn, tx, table, column, definition);
            }
        }
    }

    public static void StampRowAttribution(
        SqliteConnection conn,
        SqliteTransaction tx,
        string tableName,
        string rowId,
        AuthenticatedActor? actor,
        string? approvedByUserId = null)
    {
        if (actor is null || string.IsNullOrWhiteSpace(rowId))
            return;
        if (!TableExists(conn, tx, "users") || !TableExists(conn, tx, tableName))
            return;

        EnsureTableAttributionColumns(conn, tx, tableName);

        var actorDisplay = string.IsNullOrWhiteSpace(actor.DisplayName)
            ? actor.Username
            : $"{actor.DisplayName} ({actor.Username})";

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;

        switch (tableName)
        {
            case "sales":
            case "returns":
                cmd.CommandText = $"""
                    UPDATE {tableName}
                    SET actor_user_id = $uid,
                        actor_name = $uname,
                        approved_by_user_id = $approver,
                        terminal_id = $terminal
                    WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$uid", actor.UserId);
                cmd.Parameters.AddWithValue("$uname", actorDisplay);
                cmd.Parameters.AddWithValue("$approver", string.IsNullOrWhiteSpace(approvedByUserId) ? DBNull.Value : approvedByUserId);
                cmd.Parameters.AddWithValue("$terminal", string.IsNullOrWhiteSpace(actor.TerminalId) ? DBNull.Value : actor.TerminalId);
                cmd.Parameters.AddWithValue("$id", rowId);
                cmd.ExecuteNonQuery();
                break;

            case "purchases":
            case "stock_movements":
                cmd.CommandText = $"""
                    UPDATE {tableName}
                    SET actor_user_id = $uid,
                        actor_name = $uname,
                        approved_by_user_id = $approver
                    WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$uid", actor.UserId);
                cmd.Parameters.AddWithValue("$uname", actorDisplay);
                cmd.Parameters.AddWithValue("$approver", string.IsNullOrWhiteSpace(approvedByUserId) ? DBNull.Value : approvedByUserId);
                cmd.Parameters.AddWithValue("$id", rowId);
                cmd.ExecuteNonQuery();
                break;

            case "carts":
            case "cash_movements":
                cmd.CommandText = $"""
                    UPDATE {tableName}
                    SET actor_user_id = $uid,
                        actor_name = $uname
                    WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$uid", actor.UserId);
                cmd.Parameters.AddWithValue("$uname", actorDisplay);
                cmd.Parameters.AddWithValue("$id", rowId);
                cmd.ExecuteNonQuery();
                break;
        }
    }

    public static void StampStockMovementsByDocument(
        SqliteConnection conn,
        SqliteTransaction tx,
        string sourceType,
        string sourceDocumentId,
        AuthenticatedActor? actor,
        string? approvedByUserId = null)
    {
        if (actor is null || string.IsNullOrWhiteSpace(sourceDocumentId))
            return;
        if (!TableExists(conn, tx, "users") || !TableExists(conn, tx, "stock_movements"))
            return;

        EnsureTableAttributionColumns(conn, tx, "stock_movements");

        var actorDisplay = string.IsNullOrWhiteSpace(actor.DisplayName)
            ? actor.Username
            : $"{actor.DisplayName} ({actor.Username})";

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE stock_movements
            SET actor_user_id = $uid,
                actor_name = $uname,
                approved_by_user_id = $approver
            WHERE source_type = $stype
              AND source_document_id = $docId
            """;
        cmd.Parameters.AddWithValue("$uid", actor.UserId);
        cmd.Parameters.AddWithValue("$uname", actorDisplay);
        cmd.Parameters.AddWithValue("$approver", string.IsNullOrWhiteSpace(approvedByUserId) ? DBNull.Value : approvedByUserId);
        cmd.Parameters.AddWithValue("$stype", sourceType);
        cmd.Parameters.AddWithValue("$docId", sourceDocumentId);
        cmd.ExecuteNonQuery();
    }

    public static void StampShiftAttribution(
        SqliteConnection conn,
        SqliteTransaction tx,
        string shiftId,
        AuthenticatedActor? openedBy,
        AuthenticatedActor? closedBy,
        string? varianceApprovedByUserId = null)
    {
        if ((openedBy is null && closedBy is null && string.IsNullOrWhiteSpace(varianceApprovedByUserId)) ||
            string.IsNullOrWhiteSpace(shiftId))
            return;
        if (!TableExists(conn, tx, "users") || !TableExists(conn, tx, "shifts"))
            return;

        EnsureTableAttributionColumns(conn, tx, "shifts");

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE shifts
            SET opened_by_user_id = COALESCE($openedBy, opened_by_user_id),
                closed_by_user_id = COALESCE($closedBy, closed_by_user_id),
                variance_approved_by_user_id = COALESCE($varApprover, variance_approved_by_user_id)
            WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$openedBy", openedBy is null ? DBNull.Value : openedBy.UserId);
        cmd.Parameters.AddWithValue("$closedBy", closedBy is null ? DBNull.Value : closedBy.UserId);
        cmd.Parameters.AddWithValue("$varApprover", string.IsNullOrWhiteSpace(varianceApprovedByUserId) ? DBNull.Value : varianceApprovedByUserId);
        cmd.Parameters.AddWithValue("$id", shiftId);
        cmd.ExecuteNonQuery();
    }

    private static void EnsureTableAttributionColumns(SqliteConnection conn, SqliteTransaction tx, string tableName)
    {
        foreach (var (table, columns) in OperationalAttributionColumns)
        {
            if (!string.Equals(table, tableName, StringComparison.Ordinal))
                continue;
            foreach (var (column, definition) in columns)
            {
                EnsureColumnExists(conn, tx, table, column, definition);
            }
            return;
        }
    }

    public bool NeedsOwnerBootstrap()
    {
        return _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM users";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
        });
    }

    public bool HasAnyPinConfigured()
    {
        return _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM users WHERE is_active = 1 AND pin_hash IS NOT NULL AND pin_hash <> ''";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        });
    }

    public BootstrapOwnerResult BootstrapOwner(BootstrapOwnerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var username = ValidateUsername(input.Username);
        var displayName = ValidateDisplayName(input.DisplayName);
        ValidatePassword(input.Password);

        var recoveryKey = GenerateRecoveryKey();
        var normalizedRecoveryKey = NormalizeRecoveryKey(recoveryKey);
        var passwordHash = HashSecret(input.Password, _hashIterations);
        var recoveryKeyHash = HashSecret(normalizedRecoveryKey, _hashIterations);
        var nowUtc = FormatUtc(_utcNow());
        var ownerId = Guid.NewGuid().ToString("N");

        var user = _db.Write((conn, tx) =>
        {
            using (var countCmd = conn.CreateCommand())
            {
                countCmd.Transaction = tx;
                countCmd.CommandText = "SELECT COUNT(*) FROM users";
                var userCount = Convert.ToInt64(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (userCount > 0)
                    throw new InvalidOperationException("BOOTSTRAP_ALREADY_COMPLETED: Initial owner bootstrap can only run when no users exist.");
            }

            using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO users (
                        id, username, display_name, password_hash, pin_hash, recovery_key_hash,
                        is_active, failed_attempts, locked_until_utc, last_login_at_utc,
                        password_changed_at_utc, created_at, updated_at
                    ) VALUES (
                        $id, $username, $displayName, $passwordHash, NULL, $recoveryKeyHash,
                        1, 0, NULL, NULL,
                        $nowUtc, $nowUtc, $nowUtc
                    )
                    """;
                insertCmd.Parameters.AddWithValue("$id", ownerId);
                insertCmd.Parameters.AddWithValue("$username", username);
                insertCmd.Parameters.AddWithValue("$displayName", displayName);
                insertCmd.Parameters.AddWithValue("$passwordHash", passwordHash);
                insertCmd.Parameters.AddWithValue("$recoveryKeyHash", recoveryKeyHash);
                insertCmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                insertCmd.ExecuteNonQuery();
            }

            AssignRoleRows(conn, tx, ownerId, ["owner"], nowUtc, ownerId);

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "owner.bootstrapped",
                    Outcome: "success",
                    ActorUserId: ownerId,
                    ActorUsername: username,
                    TargetType: "user",
                    TargetId: ownerId,
                    DetailsJson: """{"role":"owner"}"""),
                nowUtc);

            return ReadUserById(conn, tx, ownerId)
                ?? throw new InvalidOperationException("INTERNAL_ERROR: Bootstrapped owner record missing after insert.");
        });

        return new BootstrapOwnerResult(user, recoveryKey);
    }

    public AuthAttemptResult AuthenticateWithPassword(string username, string password)
    {
        var trimmedUsername = (username ?? string.Empty).Trim();
        var now = _utcNow();
        var nowUtc = FormatUtc(now);

        if (string.IsNullOrEmpty(trimmedUsername) || string.IsNullOrEmpty(password))
        {
            return new AuthAttemptResult(
                false,
                "INVALID_CREDENTIALS",
                "Username and password are required.",
                null,
                [],
                0,
                null);
        }

        return _db.Write((conn, tx) =>
        {
            var userRow = ReadAuthUserRowByUsername(conn, tx, trimmedUsername);
            if (userRow is null)
            {
                // Keep verification timing balanced when probing non-existent usernames.
                HashSecret("dummy-timing-guard", _hashIterations);
                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventInput(
                        EventType: "auth.login_failed",
                        Outcome: "failure",
                        ActorUsername: trimmedUsername,
                        TargetType: "user",
                        TargetId: trimmedUsername,
                        DetailsJson: """{"reason":"unknown_user"}"""),
                    nowUtc);

                return new AuthAttemptResult(
                    false,
                    "INVALID_CREDENTIALS",
                    "Invalid username or password.",
                    null,
                    [],
                    0,
                    null);
            }

            if (TryGetActiveLockout(userRow.LockedUntilUtc, now, out var lockedUntilText))
            {
                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventInput(
                        EventType: "auth.login_blocked_locked",
                        Outcome: "denied",
                        ActorUserId: userRow.Id,
                        ActorUsername: userRow.Username,
                        TargetType: "user",
                        TargetId: userRow.Id,
                        DetailsJson: $"{{\"lockedUntilUtc\":\"{EscapeJsonString(lockedUntilText)}\"}}"),
                    nowUtc);

                return new AuthAttemptResult(
                    false,
                    "ACCOUNT_LOCKED",
                    $"Account is locked until {lockedUntilText}.",
                    null,
                    [],
                    0,
                    lockedUntilText);
            }

            if (!userRow.IsActive)
            {
                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventInput(
                        EventType: "auth.login_denied_inactive",
                        Outcome: "denied",
                        ActorUserId: userRow.Id,
                        ActorUsername: userRow.Username,
                        TargetType: "user",
                        TargetId: userRow.Id,
                        DetailsJson: """{"reason":"inactive_user"}"""),
                    nowUtc);

                return new AuthAttemptResult(
                    false,
                    "USER_INACTIVE",
                    "User account is inactive.",
                    null,
                    [],
                    0,
                    null);
            }

            if (!VerifySecret(password, userRow.PasswordHash))
            {
                var (newFailed, newLockedUntilUtc) = RecordFailedAttempt(conn, tx, userRow, now, nowUtc);
                var remaining = Math.Max(0, _maxFailedAttempts - newFailed);
                var locked = newLockedUntilUtc is not null;

                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventInput(
                        EventType: locked ? "auth.account_locked" : "auth.login_failed",
                        Outcome: locked ? "denied" : "failure",
                        ActorUserId: userRow.Id,
                        ActorUsername: userRow.Username,
                        TargetType: "user",
                        TargetId: userRow.Id,
                        DetailsJson: locked
                            ? $"{{\"failedAttempts\":{newFailed},\"lockedUntilUtc\":\"{EscapeJsonString(newLockedUntilUtc!)}\"}}"
                            : $"{{\"failedAttempts\":{newFailed}}}"),
                    nowUtc);

                return new AuthAttemptResult(
                    false,
                    locked ? "ACCOUNT_LOCKED" : "INVALID_CREDENTIALS",
                    locked
                        ? $"Too many failed attempts. Account locked until {newLockedUntilUtc}."
                        : "Invalid username or password.",
                    null,
                    [],
                    remaining,
                    newLockedUntilUtc);
            }

            ResetLockoutAndStampLogin(conn, tx, userRow.Id, nowUtc);

            var updatedUser = ReadUserById(conn, tx, userRow.Id)!;
            var permissions = ResolveUserPermissions(conn, tx, userRow.Id);

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "auth.login_succeeded",
                    Outcome: "success",
                    ActorUserId: updatedUser.Id,
                    ActorUsername: updatedUser.Username,
                    TargetType: "user",
                    TargetId: updatedUser.Id,
                    DetailsJson: """{"method":"password"}"""),
                nowUtc);

            return new AuthAttemptResult(
                true,
                "AUTHENTICATED",
                "Authenticated.",
                updatedUser,
                permissions,
                _maxFailedAttempts,
                null);
        });
    }

    public AuthAttemptResult VerifyPin(string username, string pin)
    {
        var trimmedUsername = (username ?? string.Empty).Trim();
        var now = _utcNow();
        var nowUtc = FormatUtc(now);

        if (string.IsNullOrEmpty(trimmedUsername) || string.IsNullOrEmpty(pin))
        {
            return new AuthAttemptResult(false, "INVALID_CREDENTIALS", "Username and PIN are required.", null, [], 0, null);
        }

        return _db.Write((conn, tx) =>
        {
            var userRow = ReadAuthUserRowByUsername(conn, tx, trimmedUsername);
            if (userRow is null || string.IsNullOrWhiteSpace(userRow.PinHash))
            {
                if (userRow is null)
                    HashSecret("000000", _hashIterations);

                return new AuthAttemptResult(false, "INVALID_CREDENTIALS", "Invalid username or PIN.", null, [], 0, null);
            }

            if (TryGetActiveLockout(userRow.LockedUntilUtc, now, out var lockedUntilText))
            {
                return new AuthAttemptResult(false, "ACCOUNT_LOCKED", $"Account is locked until {lockedUntilText}.", null, [], 0, lockedUntilText);
            }

            if (!userRow.IsActive)
            {
                return new AuthAttemptResult(false, "USER_INACTIVE", "User account is inactive.", null, [], 0, null);
            }

            if (!VerifySecret(pin, userRow.PinHash))
            {
                var (newFailed, newLockedUntilUtc) = RecordFailedAttempt(conn, tx, userRow, now, nowUtc);
                var remaining = Math.Max(0, _maxFailedAttempts - newFailed);
                var locked = newLockedUntilUtc is not null;

                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventInput(
                        EventType: locked ? "auth.account_locked" : "auth.pin_failed",
                        Outcome: locked ? "denied" : "failure",
                        ActorUserId: userRow.Id,
                        ActorUsername: userRow.Username,
                        TargetType: "user",
                        TargetId: userRow.Id,
                        DetailsJson: $"{{\"failedAttempts\":{newFailed}}}"),
                    nowUtc);

                return new AuthAttemptResult(
                    false,
                    locked ? "ACCOUNT_LOCKED" : "INVALID_CREDENTIALS",
                    locked ? $"Too many failed attempts. Account locked until {newLockedUntilUtc}." : "Invalid username or PIN.",
                    null,
                    [],
                    remaining,
                    newLockedUntilUtc);
            }

            ResetLockoutAndStampLogin(conn, tx, userRow.Id, nowUtc);
            var updatedUser = ReadUserById(conn, tx, userRow.Id)!;
            var permissions = ResolveUserPermissions(conn, tx, userRow.Id);

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "auth.pin_succeeded",
                    Outcome: "success",
                    ActorUserId: updatedUser.Id,
                    ActorUsername: updatedUser.Username,
                    TargetType: "user",
                    TargetId: updatedUser.Id,
                    DetailsJson: """{"method":"pin"}"""),
                nowUtc);

            return new AuthAttemptResult(true, "AUTHENTICATED", "PIN verified.", updatedUser, permissions, _maxFailedAttempts, null);
        });
    }

    public bool VerifyOwnerRecoveryKey(string username, string recoveryKey)
    {
        var trimmedUsername = (username ?? string.Empty).Trim();
        var normalizedKey = NormalizeRecoveryKey(recoveryKey);
        if (string.IsNullOrEmpty(trimmedUsername) || string.IsNullOrEmpty(normalizedKey))
            return false;

        return _db.Read(conn =>
        {
            var userRow = ReadAuthUserRowByUsername(conn, null, trimmedUsername);
            if (userRow is null || !userRow.IsActive || string.IsNullOrWhiteSpace(userRow.RecoveryKeyHash))
                return false;

            var roles = ReadUserRoles(conn, null, userRow.Id);
            if (!roles.Contains("owner", StringComparer.Ordinal))
                return false;

            return VerifySecret(normalizedKey, userRow.RecoveryKeyHash);
        });
    }

    public RecoveryPasswordResetResult ResetOwnerPasswordWithRecoveryKey(
        string username,
        string recoveryKey,
        string newPassword)
    {
        var trimmedUsername = (username ?? string.Empty).Trim();
        var normalizedKey = NormalizeRecoveryKey(recoveryKey);
        ValidatePassword(newPassword);

        var now = _utcNow();
        var nowUtc = FormatUtc(now);

        return _db.Write((conn, tx) =>
        {
            var userRow = ReadAuthUserRowByUsername(conn, tx, trimmedUsername);
            if (userRow is null || !userRow.IsActive || string.IsNullOrWhiteSpace(userRow.RecoveryKeyHash))
            {
                return new RecoveryPasswordResetResult(
                    false,
                    "INVALID_RECOVERY_KEY",
                    "Recovery key is invalid or not configured for this account.",
                    null,
                    null,
                    null);
            }

            var roles = ReadUserRoles(conn, tx, userRow.Id);
            if (!roles.Contains("owner", StringComparer.Ordinal))
            {
                return new RecoveryPasswordResetResult(
                    false,
                    "OWNER_ROLE_REQUIRED",
                    "Only active owner accounts support recovery-key reset.",
                    null,
                    null,
                    null);
            }

            if (TryGetActiveLockout(userRow.LockedUntilUtc, now, out var lockedUntilText))
            {
                return new RecoveryPasswordResetResult(
                    false,
                    "ACCOUNT_LOCKED",
                    $"Account is locked until {lockedUntilText}.",
                    null,
                    null,
                    lockedUntilText);
            }

            if (!VerifySecret(normalizedKey, userRow.RecoveryKeyHash))
            {
                var (newFailed, newLockedUntilUtc) = RecordFailedAttempt(conn, tx, userRow, now, nowUtc);
                var locked = newLockedUntilUtc is not null;

                InsertAuditEvent(
                    conn,
                    tx,
                    new AuditEventInput(
                        EventType: locked ? "owner.recovery_locked" : "owner.recovery_failed",
                        Outcome: locked ? "denied" : "failure",
                        ActorUserId: userRow.Id,
                        ActorUsername: userRow.Username,
                        TargetType: "user",
                        TargetId: userRow.Id,
                        DetailsJson: $"{{\"failedAttempts\":{newFailed}}}"),
                    nowUtc);

                return new RecoveryPasswordResetResult(
                    false,
                    locked ? "ACCOUNT_LOCKED" : "INVALID_RECOVERY_KEY",
                    locked
                        ? $"Too many failed attempts. Account locked until {newLockedUntilUtc}."
                        : "Invalid owner recovery key.",
                    null,
                    null,
                    newLockedUntilUtc);
            }

            var newPasswordHash = HashSecret(newPassword, _hashIterations);
            var rotatedRecoveryKey = GenerateRecoveryKey();
            var rotatedRecoveryHash = HashSecret(NormalizeRecoveryKey(rotatedRecoveryKey), _hashIterations);

            using (var updateCmd = conn.CreateCommand())
            {
                updateCmd.Transaction = tx;
                updateCmd.CommandText = """
                    UPDATE users
                    SET password_hash = $passwordHash,
                        recovery_key_hash = $recoveryKeyHash,
                        failed_attempts = 0,
                        locked_until_utc = NULL,
                        password_changed_at_utc = $nowUtc,
                        updated_at = $nowUtc
                    WHERE id = $id
                    """;
                updateCmd.Parameters.AddWithValue("$passwordHash", newPasswordHash);
                updateCmd.Parameters.AddWithValue("$recoveryKeyHash", rotatedRecoveryHash);
                updateCmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                updateCmd.Parameters.AddWithValue("$id", userRow.Id);
                updateCmd.ExecuteNonQuery();
            }

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "owner.password_reset_recovery",
                    Outcome: "success",
                    ActorUserId: userRow.Id,
                    ActorUsername: userRow.Username,
                    TargetType: "user",
                    TargetId: userRow.Id,
                    DetailsJson: """{"recoveryKeyRotated":true}"""),
                nowUtc);

            var updatedUser = ReadUserById(conn, tx, userRow.Id)!;
            return new RecoveryPasswordResetResult(
                true,
                "PASSWORD_RESET",
                "Owner password reset and recovery key rotated.",
                updatedUser,
                rotatedRecoveryKey,
                null);
        });
    }

    public UserRecord CreateUser(CreateUserInput input, string? actorUserId = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var username = ValidateUsername(input.Username);
        var displayName = ValidateDisplayName(input.DisplayName);
        ValidatePassword(input.Password);
        var normalizedRoles = NormalizeAndValidateRoles(input.RoleCodes);

        string? pinHash = null;
        if (!string.IsNullOrWhiteSpace(input.Pin))
        {
            var trimmedPin = input.Pin.Trim();
            if (!PinRegex.IsMatch(trimmedPin))
                throw new InvalidOperationException("INVALID_PIN: PIN must be 4 to 8 digits.");
            pinHash = HashSecret(trimmedPin, _hashIterations);
        }

        var passwordHash = HashSecret(input.Password, _hashIterations);
        var userId = Guid.NewGuid().ToString("N");
        var nowUtc = FormatUtc(_utcNow());

        return _db.Write((conn, tx) =>
        {
            EnsureRolesExist(conn, tx, normalizedRoles);

            using (var dupCmd = conn.CreateCommand())
            {
                dupCmd.Transaction = tx;
                dupCmd.CommandText = "SELECT COUNT(*) FROM users WHERE username = $username";
                dupCmd.Parameters.AddWithValue("$username", username);
                if (Convert.ToInt64(dupCmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException($"DUPLICATE_USERNAME: Username '{username}' already exists.");
            }

            using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO users (
                        id, username, display_name, password_hash, pin_hash, recovery_key_hash,
                        is_active, failed_attempts, locked_until_utc, last_login_at_utc,
                        password_changed_at_utc, created_at, updated_at
                    ) VALUES (
                        $id, $username, $displayName, $passwordHash, $pinHash, NULL,
                        $isActive, 0, NULL, NULL,
                        $nowUtc, $nowUtc, $nowUtc
                    )
                    """;
                insertCmd.Parameters.AddWithValue("$id", userId);
                insertCmd.Parameters.AddWithValue("$username", username);
                insertCmd.Parameters.AddWithValue("$displayName", displayName);
                insertCmd.Parameters.AddWithValue("$passwordHash", passwordHash);
                insertCmd.Parameters.AddWithValue("$pinHash", (object?)pinHash ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$isActive", input.IsActive ? 1 : 0);
                insertCmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                insertCmd.ExecuteNonQuery();
            }

            AssignRoleRows(conn, tx, userId, normalizedRoles, nowUtc, actorUserId);

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "user.created",
                    Outcome: "success",
                    ActorUserId: actorUserId,
                    ActorUsername: ResolveActorUsername(conn, tx, actorUserId),
                    TargetType: "user",
                    TargetId: userId,
                    DetailsJson: $"{{\"username\":\"{EscapeJsonString(username)}\",\"roles\":[{string.Join(",", normalizedRoles.Select(r => $"\"{EscapeJsonString(r)}\""))}]}}"),
                nowUtc);

            return ReadUserById(conn, tx, userId)!;
        });
    }

    public UserRecord SetUserActive(string targetUserId, bool isActive, string? actorUserId = null)
    {
        if (string.IsNullOrWhiteSpace(targetUserId))
            throw new InvalidOperationException("INVALID_USER_ID: Target user id is required.");

        var nowUtc = FormatUtc(_utcNow());
        return _db.Write((conn, tx) =>
        {
            var existing = ReadUserById(conn, tx, targetUserId)
                ?? throw new InvalidOperationException($"USER_NOT_FOUND: User '{targetUserId}' was not found.");

            if (!isActive && existing.IsActive && existing.Roles.Contains("owner", StringComparer.Ordinal))
            {
                var otherOwners = CountOtherActiveOwners(conn, tx, targetUserId);
                if (otherOwners == 0)
                    throw new InvalidOperationException("LAST_OWNER_PROTECTED: Cannot deactivate the last active owner account.");
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE users SET is_active = $isActive, updated_at = $nowUtc WHERE id = $id";
                cmd.Parameters.AddWithValue("$isActive", isActive ? 1 : 0);
                cmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                cmd.Parameters.AddWithValue("$id", targetUserId);
                cmd.ExecuteNonQuery();
            }

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: isActive ? "user.activated" : "user.deactivated",
                    Outcome: "success",
                    ActorUserId: actorUserId,
                    ActorUsername: ResolveActorUsername(conn, tx, actorUserId),
                    TargetType: "user",
                    TargetId: targetUserId,
                    DetailsJson: $"{{\"username\":\"{EscapeJsonString(existing.Username)}\"}}"),
                nowUtc);

            return ReadUserById(conn, tx, targetUserId)!;
        });
    }

    public UserRecord SetUserRoles(string targetUserId, IReadOnlyList<string> roleCodes, string? actorUserId = null)
    {
        if (string.IsNullOrWhiteSpace(targetUserId))
            throw new InvalidOperationException("INVALID_USER_ID: Target user id is required.");
        var normalizedRoles = NormalizeAndValidateRoles(roleCodes);

        var nowUtc = FormatUtc(_utcNow());
        return _db.Write((conn, tx) =>
        {
            var existing = ReadUserById(conn, tx, targetUserId)
                ?? throw new InvalidOperationException($"USER_NOT_FOUND: User '{targetUserId}' was not found.");

            EnsureRolesExist(conn, tx, normalizedRoles);

            var hadOwner = existing.Roles.Contains("owner", StringComparer.Ordinal);
            var willHaveOwner = normalizedRoles.Contains("owner", StringComparer.Ordinal);
            if (existing.IsActive && hadOwner && !willHaveOwner)
            {
                var otherOwners = CountOtherActiveOwners(conn, tx, targetUserId);
                if (otherOwners == 0)
                    throw new InvalidOperationException("LAST_OWNER_PROTECTED: Cannot remove the owner role from the last active owner account.");
            }

            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM user_roles WHERE user_id = $userId";
                delCmd.Parameters.AddWithValue("$userId", targetUserId);
                delCmd.ExecuteNonQuery();
            }

            AssignRoleRows(conn, tx, targetUserId, normalizedRoles, nowUtc, actorUserId);

            using (var touchCmd = conn.CreateCommand())
            {
                touchCmd.Transaction = tx;
                touchCmd.CommandText = "UPDATE users SET updated_at = $nowUtc WHERE id = $id";
                touchCmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                touchCmd.Parameters.AddWithValue("$id", targetUserId);
                touchCmd.ExecuteNonQuery();
            }

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "user.roles_updated",
                    Outcome: "success",
                    ActorUserId: actorUserId,
                    ActorUsername: ResolveActorUsername(conn, tx, actorUserId),
                    TargetType: "user",
                    TargetId: targetUserId,
                    DetailsJson: $"{{\"roles\":[{string.Join(",", normalizedRoles.Select(r => $"\"{EscapeJsonString(r)}\""))}]}}"),
                nowUtc);

            return ReadUserById(conn, tx, targetUserId)!;
        });
    }

    public UserRecord ResetPassword(string targetUserId, string newPassword, string? actorUserId = null)
    {
        if (string.IsNullOrWhiteSpace(targetUserId))
            throw new InvalidOperationException("INVALID_USER_ID: Target user id is required.");
        ValidatePassword(newPassword);

        var passwordHash = HashSecret(newPassword, _hashIterations);
        var nowUtc = FormatUtc(_utcNow());

        return _db.Write((conn, tx) =>
        {
            var existing = ReadUserById(conn, tx, targetUserId)
                ?? throw new InvalidOperationException($"USER_NOT_FOUND: User '{targetUserId}' was not found.");

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE users
                    SET password_hash = $passwordHash,
                        failed_attempts = 0,
                        locked_until_utc = NULL,
                        password_changed_at_utc = $nowUtc,
                        updated_at = $nowUtc
                    WHERE id = $id
                    """;
                cmd.Parameters.AddWithValue("$passwordHash", passwordHash);
                cmd.Parameters.AddWithValue("$nowUtc", nowUtc);
                cmd.Parameters.AddWithValue("$id", targetUserId);
                cmd.ExecuteNonQuery();
            }

            InsertAuditEvent(
                conn,
                tx,
                new AuditEventInput(
                    EventType: "user.password_reset",
                    Outcome: "success",
                    ActorUserId: actorUserId,
                    ActorUsername: ResolveActorUsername(conn, tx, actorUserId),
                    TargetType: "user",
                    TargetId: targetUserId,
                    DetailsJson: $"{{\"username\":\"{EscapeJsonString(existing.Username)}\"}}"),
                nowUtc);

            return ReadUserById(conn, tx, targetUserId)!;
        });
    }

    public UserRecord? GetUserById(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;

        return _db.Read(conn => ReadUserById(conn, null, userId));
    }

    public IReadOnlyList<UserRecord> ListUsers()
    {
        return _db.Read(conn =>
        {
            var ids = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id FROM users ORDER BY created_at ASC, username ASC";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }

            var users = new List<UserRecord>(ids.Count);
            foreach (var id in ids)
            {
                var user = ReadUserById(conn, null, id);
                if (user is not null)
                    users.Add(user);
            }

            return (IReadOnlyList<UserRecord>)users;
        });
    }

    public IReadOnlyList<RoleDefinition> ListRoles()
    {
        return _db.Read(conn =>
        {
            var roles = new List<(string Code, string Name, string Description, bool IsSystem)>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT code, name, description, is_system FROM roles ORDER BY code ASC";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    roles.Add((
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetInt64(3) == 1));
                }
            }

            var result = new List<RoleDefinition>(roles.Count);
            foreach (var role in roles)
            {
                var perms = new List<string>();
                using var permCmd = conn.CreateCommand();
                permCmd.CommandText = """
                    SELECT permission_code
                    FROM role_permissions
                    WHERE role_code = $roleCode
                    ORDER BY permission_code ASC
                    """;
                permCmd.Parameters.AddWithValue("$roleCode", role.Code);
                using var permReader = permCmd.ExecuteReader();
                while (permReader.Read())
                {
                    perms.Add(permReader.GetString(0));
                }

                result.Add(new RoleDefinition(role.Code, role.Name, role.Description, role.IsSystem, perms));
            }

            return (IReadOnlyList<RoleDefinition>)result;
        });
    }

    public IReadOnlyList<string> GetUserPermissions(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return [];

        return _db.Read(conn => ResolveUserPermissions(conn, null, userId));
    }

    public bool HasPermission(string userId, string permissionCode)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(permissionCode))
            return false;

        return _db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM users u
                JOIN user_roles ur ON ur.user_id = u.id
                JOIN role_permissions rp ON rp.role_code = ur.role_code
                WHERE u.id = $userId
                  AND u.is_active = 1
                  AND rp.permission_code = $permissionCode
                """;
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$permissionCode", permissionCode.Trim());
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        });
    }

    public AuditEventRecord AppendAuditEvent(AuditEventInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var nowUtc = FormatUtc(_utcNow());
        return _db.Write((conn, tx) => InsertAuditEvent(conn, tx, input, nowUtc));
    }

    public IReadOnlyList<AuditEventRecord> ListAuditEvents(int limit = 100, string? eventType = null, string? actorUserId = null)
    {
        var clampedLimit = Math.Clamp(limit, 1, 1000);
        return _db.Read(conn =>
        {
            var hasTerminalCol = HasColumn(conn, "audit_events", "terminal_id");
            var selectTerminal = hasTerminalCol ? ", terminal_id" : string.Empty;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT id, occurred_at, event_type, outcome, actor_user_id, actor_username,
                       target_type, target_id, details_json{selectTerminal}
                FROM audit_events
                WHERE ($eventType IS NULL OR event_type = $eventType)
                  AND ($actorUserId IS NULL OR actor_user_id = $actorUserId)
                ORDER BY occurred_at DESC, rowid DESC
                LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$eventType", string.IsNullOrWhiteSpace(eventType) ? DBNull.Value : eventType.Trim());
            cmd.Parameters.AddWithValue("$actorUserId", string.IsNullOrWhiteSpace(actorUserId) ? DBNull.Value : actorUserId.Trim());
            cmd.Parameters.AddWithValue("$limit", clampedLimit);

            var events = new List<AuditEventRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                events.Add(new AuditEventRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8),
                    hasTerminalCol && !reader.IsDBNull(9) ? reader.GetString(9) : null));
            }

            return (IReadOnlyList<AuditEventRecord>)events;
        });
    }

    private (int FailedAttempts, string? LockedUntilUtc) RecordFailedAttempt(
        SqliteConnection conn,
        SqliteTransaction tx,
        AuthUserRow userRow,
        DateTimeOffset now,
        string nowUtc)
    {
        // Reset expired lockout counter cleanly before counting the new failure.
        var baseAttempts = userRow.LockedUntilUtc is not null ? 0 : userRow.FailedAttempts;
        var nextAttempts = baseAttempts + 1;
        string? lockedUntilUtc = null;
        if (nextAttempts >= _maxFailedAttempts)
        {
            lockedUntilUtc = FormatUtc(now.Add(_lockoutDuration));
        }

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE users
            SET failed_attempts = $failedAttempts,
                locked_until_utc = $lockedUntilUtc,
                updated_at = $nowUtc
            WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$failedAttempts", nextAttempts);
        cmd.Parameters.AddWithValue("$lockedUntilUtc", (object?)lockedUntilUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$nowUtc", nowUtc);
        cmd.Parameters.AddWithValue("$id", userRow.Id);
        cmd.ExecuteNonQuery();

        return (nextAttempts, lockedUntilUtc);
    }

    private static void ResetLockoutAndStampLogin(SqliteConnection conn, SqliteTransaction tx, string userId, string nowUtc)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE users
            SET failed_attempts = 0,
                locked_until_utc = NULL,
                last_login_at_utc = $nowUtc,
                updated_at = $nowUtc
            WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$nowUtc", nowUtc);
        cmd.Parameters.AddWithValue("$id", userId);
        cmd.ExecuteNonQuery();
    }

    private static bool TryGetActiveLockout(string? lockedUntilUtc, DateTimeOffset now, out string lockedUntilText)
    {
        if (!string.IsNullOrWhiteSpace(lockedUntilUtc)
            && DateTimeOffset.TryParse(
                lockedUntilUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var lockedUntil)
            && lockedUntil > now)
        {
            lockedUntilText = FormatUtc(lockedUntil);
            return true;
        }

        lockedUntilText = string.Empty;
        return false;
    }

    private static void SeedRolesAndPermissions(SqliteConnection conn, SqliteTransaction tx)
    {
        foreach (var (code, description) in SystemPermissions)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO permissions (code, description)
                VALUES ($code, $description)
                ON CONFLICT(code) DO UPDATE SET description = excluded.description
                """;
            cmd.Parameters.AddWithValue("$code", code);
            cmd.Parameters.AddWithValue("$description", description);
            cmd.ExecuteNonQuery();
        }

        foreach (var (code, name, description, permissions) in SystemRoles)
        {
            using (var roleCmd = conn.CreateCommand())
            {
                roleCmd.Transaction = tx;
                roleCmd.CommandText = """
                    INSERT INTO roles (code, name, description, is_system)
                    VALUES ($code, $name, $description, 1)
                    ON CONFLICT(code) DO UPDATE SET
                        name = excluded.name,
                        description = excluded.description,
                        is_system = 1
                    """;
                roleCmd.Parameters.AddWithValue("$code", code);
                roleCmd.Parameters.AddWithValue("$name", name);
                roleCmd.Parameters.AddWithValue("$description", description);
                roleCmd.ExecuteNonQuery();
            }

            foreach (var permission in permissions)
            {
                using var mapCmd = conn.CreateCommand();
                mapCmd.Transaction = tx;
                mapCmd.CommandText = """
                    INSERT OR IGNORE INTO role_permissions (role_code, permission_code)
                    VALUES ($roleCode, $permissionCode)
                    """;
                mapCmd.Parameters.AddWithValue("$roleCode", code);
                mapCmd.Parameters.AddWithValue("$permissionCode", permission);
                mapCmd.ExecuteNonQuery();
            }
        }
    }

    private static void EnsureRolesExist(SqliteConnection conn, SqliteTransaction tx, IReadOnlyList<string> roleCodes)
    {
        foreach (var roleCode in roleCodes)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT COUNT(*) FROM roles WHERE code = $code";
            cmd.Parameters.AddWithValue("$code", roleCode);
            if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                throw new InvalidOperationException($"UNKNOWN_ROLE: Role '{roleCode}' does not exist.");
        }
    }

    private static void AssignRoleRows(
        SqliteConnection conn,
        SqliteTransaction tx,
        string userId,
        IReadOnlyList<string> roleCodes,
        string nowUtc,
        string? assignedByUserId)
    {
        foreach (var roleCode in roleCodes)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO user_roles (user_id, role_code, assigned_at, assigned_by_user_id)
                VALUES ($userId, $roleCode, $assignedAt, $assignedByUserId)
                """;
            cmd.Parameters.AddWithValue("$userId", userId);
            cmd.Parameters.AddWithValue("$roleCode", roleCode);
            cmd.Parameters.AddWithValue("$assignedAt", nowUtc);
            cmd.Parameters.AddWithValue("$assignedByUserId", string.IsNullOrWhiteSpace(assignedByUserId) ? DBNull.Value : assignedByUserId);
            cmd.ExecuteNonQuery();
        }
    }

    private static long CountOtherActiveOwners(SqliteConnection conn, SqliteTransaction tx, string excludedUserId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COUNT(DISTINCT u.id)
            FROM users u
            JOIN user_roles ur ON ur.user_id = u.id
            WHERE u.is_active = 1
              AND ur.role_code = 'owner'
              AND u.id <> $excludedUserId
            """;
        cmd.Parameters.AddWithValue("$excludedUserId", excludedUserId);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string? ResolveActorUsername(SqliteConnection conn, SqliteTransaction tx, string? actorUserId)
    {
        if (string.IsNullOrWhiteSpace(actorUserId))
            return null;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT username FROM users WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", actorUserId);
        return cmd.ExecuteScalar() as string;
    }

    private static AuditEventRecord InsertAuditEvent(
        SqliteConnection conn,
        SqliteTransaction tx,
        AuditEventInput input,
        string nowUtc)
    {
        if (string.IsNullOrWhiteSpace(input.EventType))
            throw new InvalidOperationException("INVALID_AUDIT_EVENT: eventType is required.");

        var normalizedOutcome = (input.Outcome ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedOutcome is not ("success" or "failure" or "denied"))
            throw new InvalidOperationException("INVALID_AUDIT_OUTCOME: outcome must be success, failure, or denied.");

        var id = Guid.NewGuid().ToString("N");
        var eventType = input.EventType.Trim();
        var detailsJson = string.IsNullOrWhiteSpace(input.DetailsJson) ? "{}" : input.DetailsJson.Trim();

        var hasTerminalCol = HasColumn(conn, "audit_events", "terminal_id", tx);
        var terminalId = string.IsNullOrWhiteSpace(input.TerminalId) ? null : input.TerminalId.Trim();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = hasTerminalCol
            ? """
              INSERT INTO audit_events (
                  id, occurred_at, event_type, actor_user_id, actor_username,
                  target_type, target_id, outcome, details_json, terminal_id
              ) VALUES (
                  $id, $occurredAt, $eventType, $actorUserId, $actorUsername,
                  $targetType, $targetId, $outcome, $detailsJson, $terminalId
              )
              """
            : """
              INSERT INTO audit_events (
                  id, occurred_at, event_type, actor_user_id, actor_username,
                  target_type, target_id, outcome, details_json
              ) VALUES (
                  $id, $occurredAt, $eventType, $actorUserId, $actorUsername,
                  $targetType, $targetId, $outcome, $detailsJson
              )
              """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$occurredAt", nowUtc);
        cmd.Parameters.AddWithValue("$eventType", eventType);
        cmd.Parameters.AddWithValue("$actorUserId", string.IsNullOrWhiteSpace(input.ActorUserId) ? DBNull.Value : input.ActorUserId.Trim());
        cmd.Parameters.AddWithValue("$actorUsername", string.IsNullOrWhiteSpace(input.ActorUsername) ? DBNull.Value : input.ActorUsername.Trim());
        cmd.Parameters.AddWithValue("$targetType", string.IsNullOrWhiteSpace(input.TargetType) ? DBNull.Value : input.TargetType.Trim());
        cmd.Parameters.AddWithValue("$targetId", string.IsNullOrWhiteSpace(input.TargetId) ? DBNull.Value : input.TargetId.Trim());
        cmd.Parameters.AddWithValue("$outcome", normalizedOutcome);
        cmd.Parameters.AddWithValue("$detailsJson", detailsJson);
        if (hasTerminalCol)
            cmd.Parameters.AddWithValue("$terminalId", (object?)terminalId ?? DBNull.Value);
        cmd.ExecuteNonQuery();

        return new AuditEventRecord(
            id,
            nowUtc,
            eventType,
            normalizedOutcome,
            string.IsNullOrWhiteSpace(input.ActorUserId) ? null : input.ActorUserId.Trim(),
            string.IsNullOrWhiteSpace(input.ActorUsername) ? null : input.ActorUsername.Trim(),
            string.IsNullOrWhiteSpace(input.TargetType) ? null : input.TargetType.Trim(),
            string.IsNullOrWhiteSpace(input.TargetId) ? null : input.TargetId.Trim(),
            detailsJson,
            terminalId);
    }

    private static bool HasColumn(SqliteConnection conn, string tableName, string columnName, SqliteTransaction? tx = null)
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

    private static AuthUserRow? ReadAuthUserRowByUsername(SqliteConnection conn, SqliteTransaction? tx, string username)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, username, password_hash, pin_hash, recovery_key_hash,
                   is_active, failed_attempts, locked_until_utc
            FROM users
            WHERE username = $username
            """;
        cmd.Parameters.AddWithValue("$username", username);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        return new AuthUserRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt64(5) == 1,
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    private static UserRecord? ReadUserById(SqliteConnection conn, SqliteTransaction? tx, string userId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, username, display_name, is_active, failed_attempts,
                   locked_until_utc, last_login_at_utc, password_changed_at_utc,
                   created_at, updated_at,
                   (pin_hash IS NOT NULL AND pin_hash <> '') AS has_pin
            FROM users
            WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$id", userId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        var id = reader.GetString(0);
        var username = reader.GetString(1);
        var displayName = reader.GetString(2);
        var isActive = reader.GetInt64(3) == 1;
        var failedAttempts = reader.GetInt32(4);
        var lockedUntilUtc = reader.IsDBNull(5) ? null : reader.GetString(5);
        var lastLoginAtUtc = reader.IsDBNull(6) ? null : reader.GetString(6);
        var passwordChangedAtUtc = reader.IsDBNull(7) ? null : reader.GetString(7);
        var createdAt = reader.GetString(8);
        var updatedAt = reader.GetString(9);
        var hasPin = reader.GetInt64(10) == 1;

        var roles = ReadUserRoles(conn, tx, id);
        return new UserRecord(
            id,
            username,
            displayName,
            isActive,
            failedAttempts,
            lockedUntilUtc,
            lastLoginAtUtc,
            passwordChangedAtUtc,
            createdAt,
            updatedAt,
            roles,
            hasPin);
    }

    private static IReadOnlyList<string> ReadUserRoles(SqliteConnection conn, SqliteTransaction? tx, string userId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT role_code
            FROM user_roles
            WHERE user_id = $userId
            ORDER BY role_code ASC
            """;
        cmd.Parameters.AddWithValue("$userId", userId);
        var roles = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            roles.Add(reader.GetString(0));
        }

        return roles;
    }

    private static IReadOnlyList<string> ResolveUserPermissions(SqliteConnection conn, SqliteTransaction? tx, string userId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT DISTINCT rp.permission_code
            FROM users u
            JOIN user_roles ur ON ur.user_id = u.id
            JOIN role_permissions rp ON rp.role_code = ur.role_code
            WHERE u.id = $userId
              AND u.is_active = 1
            ORDER BY rp.permission_code ASC
            """;
        cmd.Parameters.AddWithValue("$userId", userId);
        var permissions = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            permissions.Add(reader.GetString(0));
        }

        return permissions;
    }

    private static bool TableExists(SqliteConnection conn, SqliteTransaction? tx, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        cmd.Parameters.AddWithValue("$name", tableName);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static void EnsureColumnExists(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string tableName,
        string columnName,
        string definition)
    {
        using var checkCmd = conn.CreateCommand();
        checkCmd.Transaction = tx;
        checkCmd.CommandText = $"PRAGMA table_info({tableName})";
        using var reader = checkCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }

        using var alterCmd = conn.CreateCommand();
        alterCmd.Transaction = tx;
        alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {definition}";
        alterCmd.ExecuteNonQuery();
    }

    private static string ValidateUsername(string? username)
    {
        var trimmed = (username ?? string.Empty).Trim();
        if (!UsernameRegex.IsMatch(trimmed))
            throw new InvalidOperationException("INVALID_USERNAME: Username must be 3-48 characters using letters, numbers, '.', '_', or '-'.");
        return trimmed;
    }

    private static string ValidateDisplayName(string? displayName)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 80)
            throw new InvalidOperationException("INVALID_DISPLAY_NAME: Display name must be 1-80 characters.");
        return trimmed;
    }

    private static void ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinimumPasswordLength)
            throw new InvalidOperationException($"INVALID_PASSWORD: Password must be at least {MinimumPasswordLength} characters.");
    }

    private static IReadOnlyList<string> NormalizeAndValidateRoles(IReadOnlyList<string>? roleCodes)
    {
        if (roleCodes is null || roleCodes.Count == 0)
            throw new InvalidOperationException("ROLE_REQUIRED: At least one role must be assigned.");

        var normalized = roleCodes
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length == 0)
            throw new InvalidOperationException("ROLE_REQUIRED: At least one role must be assigned.");

        return normalized;
    }

    private static string GenerateRecoveryKey()
    {
        var groups = new string[5];
        Span<char> buf = stackalloc char[5];
        for (var g = 0; g < groups.Length; g++)
        {
            for (var i = 0; i < 5; i++)
            {
                buf[i] = RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)];
            }

            groups[g] = new string(buf);
        }

        return "GWPOS-" + string.Join("-", groups);
    }

    private static string NormalizeRecoveryKey(string? recoveryKey)
    {
        if (string.IsNullOrWhiteSpace(recoveryKey))
            return string.Empty;

        var chars = recoveryKey
            .Trim()
            .ToUpperInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray();

        return new string(chars);
    }

    private static string FormatUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string EscapeJsonString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal);

    private sealed record AuthUserRow(
        string Id,
        string Username,
        string PasswordHash,
        string? PinHash,
        string? RecoveryKeyHash,
        bool IsActive,
        int FailedAttempts,
        string? LockedUntilUtc);
}
