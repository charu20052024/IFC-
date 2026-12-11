using System.Security.Cryptography;
using System.Text;

namespace SmartWeighing.Desktop.Data;

public sealed record NativeSessionSnapshot(
    AuthenticatedActor Actor,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset IdleExpiresAtUtc,
    DateTimeOffset AbsoluteExpiresAtUtc,
    string ClientKind);

public sealed record SessionIssueResult(
    bool Succeeded,
    string Code,
    string Message,
    string? AccessToken,
    AuthenticatedActor? Actor,
    DateTimeOffset? ExpiresAtUtc,
    int RemainingAttemptsBeforeLockout,
    string? LockedUntilUtc);

public sealed record BootstrapSessionIssueResult(
    UserRecord User,
    string RecoveryKey,
    string AccessToken,
    AuthenticatedActor Actor,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Authoritative in-memory native session store and shared security policy gate
/// used by both the WebView2 bridge and the localhost HTTP API.
/// </summary>
public sealed class AuthSessionManager
{
    public static readonly TimeSpan DefaultSessionLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromHours(4);

    private readonly AuthStore _auth;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _sessionLifetime;
    private readonly TimeSpan _idleTimeout;
    private readonly string _terminalId;
    private readonly object _lock = new();
    private readonly Dictionary<string, StoredSession> _sessionsByTokenHash = new(StringComparer.Ordinal);

    public AuthSessionManager(
        AuthStore auth,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? sessionLifetime = null,
        TimeSpan? idleTimeout = null,
        string terminalId = "POS-01")
    {
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _sessionLifetime = sessionLifetime ?? DefaultSessionLifetime;
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
        if (_sessionLifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(sessionLifetime), "Session lifetime must be positive.");
        if (_idleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleTimeout), "Idle timeout must be positive.");

        _terminalId = string.IsNullOrWhiteSpace(terminalId) ? "POS-01" : terminalId.Trim();
    }

    public AuthStore Store => _auth;

    public BootstrapSessionIssueResult BootstrapOwnerAndCreateSession(
        BootstrapOwnerInput input,
        string clientKind = "desktop")
    {
        var bootstrap = _auth.BootstrapOwner(input);
        var permissions = _auth.GetUserPermissions(bootstrap.User.Id);
        var (token, snapshot) = IssueSession(bootstrap.User, permissions, clientKind, "bootstrap");
        return new BootstrapSessionIssueResult(
            bootstrap.User,
            bootstrap.RecoveryKey,
            token,
            snapshot.Actor,
            snapshot.AbsoluteExpiresAtUtc);
    }

    public SessionIssueResult CreateSessionWithPassword(
        string username,
        string password,
        string clientKind = "desktop",
        string? terminalId = null)
    {
        var attempt = _auth.AuthenticateWithPassword(username, password);
        if (!attempt.Succeeded || attempt.User is null || !attempt.User.IsActive)
        {
            return new SessionIssueResult(
                false,
                attempt.Code,
                attempt.Message,
                null,
                null,
                null,
                attempt.RemainingAttemptsBeforeLockout,
                attempt.LockedUntilUtc);
        }

        var (token, snapshot) = IssueSession(attempt.User, attempt.Permissions, clientKind, "password", terminalId);
        return new SessionIssueResult(
            true,
            attempt.Code,
            attempt.Message,
            token,
            snapshot.Actor,
            snapshot.AbsoluteExpiresAtUtc,
            attempt.RemainingAttemptsBeforeLockout,
            null);
    }

    public SessionIssueResult CreateSessionWithPin(
        string username,
        string pin,
        string clientKind = "desktop",
        string? terminalId = null)
    {
        var attempt = _auth.VerifyPin(username, pin);
        if (!attempt.Succeeded || attempt.User is null || !attempt.User.IsActive)
        {
            return new SessionIssueResult(
                false,
                attempt.Code,
                attempt.Message,
                null,
                null,
                null,
                attempt.RemainingAttemptsBeforeLockout,
                attempt.LockedUntilUtc);
        }

        var (token, snapshot) = IssueSession(attempt.User, attempt.Permissions, clientKind, "pin", terminalId);
        return new SessionIssueResult(
            true,
            attempt.Code,
            attempt.Message,
            token,
            snapshot.Actor,
            snapshot.AbsoluteExpiresAtUtc,
            attempt.RemainingAttemptsBeforeLockout,
            null);
    }

    public NativeSessionSnapshot? ValidateToken(string? rawToken, string? expectedTerminalId = null)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return null;

        var tokenHash = HashToken(rawToken.Trim());
        var now = _utcNow();
        StoredSession? entry;

        lock (_lock)
        {
            PurgeExpiredLocked(now);
            if (!_sessionsByTokenHash.TryGetValue(tokenHash, out entry))
                return null;
        }

        if (!string.IsNullOrWhiteSpace(expectedTerminalId) &&
            !string.Equals(entry.TerminalId, expectedTerminalId.Trim(), StringComparison.Ordinal))
        {
            return null;
        }

        // Re-verify live SQLite user state so deactivated accounts or updated roles take effect immediately.
        var liveUser = _auth.GetUserById(entry.UserId);
        if (liveUser is null || !liveUser.IsActive)
        {
            InvalidateUserSessions(entry.UserId, "inactive_or_missing_user");
            return null;
        }

        var livePermissions = _auth.GetUserPermissions(liveUser.Id);
        var actor = new AuthenticatedActor(
            liveUser.Id,
            liveUser.Username,
            liveUser.DisplayName,
            liveUser.Roles,
            livePermissions,
            entry.TerminalId,
            liveUser.HasPin);

        lock (_lock)
        {
            if (!_sessionsByTokenHash.TryGetValue(tokenHash, out var current))
                return null;

            var candidateIdle = now.Add(_idleTimeout);
            var nextIdle = candidateIdle < current.AbsoluteExpiresAtUtc
                ? candidateIdle
                : current.AbsoluteExpiresAtUtc;

            current = current with { IdleExpiresAtUtc = nextIdle };
            _sessionsByTokenHash[tokenHash] = current;

            return new NativeSessionSnapshot(
                actor,
                current.CreatedAtUtc,
                current.IdleExpiresAtUtc,
                current.AbsoluteExpiresAtUtc,
                current.ClientKind);
        }
    }

    public bool RevokeToken(string? rawToken, string reason = "logout")
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return false;

        var tokenHash = HashToken(rawToken.Trim());
        StoredSession? removed;
        lock (_lock)
        {
            if (!_sessionsByTokenHash.Remove(tokenHash, out removed))
                return false;
        }

        _auth.AppendAuditEvent(new AuditEventInput(
            EventType: "auth.session_revoked",
            Outcome: "success",
            ActorUserId: removed.UserId,
            ActorUsername: removed.Username,
            TargetType: "session",
            TargetId: removed.SessionId,
            DetailsJson: $"{{\"clientKind\":\"{EscapeJson(removed.ClientKind)}\",\"reason\":\"{EscapeJson(reason)}\"}}",
            TerminalId: removed.TerminalId));
        return true;
    }

    public int InvalidateTerminalSessions(string terminalId, string reason = "terminal_revoked")
    {
        if (string.IsNullOrWhiteSpace(terminalId))
            return 0;

        var key = terminalId.Trim();
        List<StoredSession> removed = [];
        lock (_lock)
        {
            var keysToRemove = _sessionsByTokenHash
                .Where(kv => string.Equals(kv.Value.TerminalId, key, StringComparison.Ordinal))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var k in keysToRemove)
            {
                if (_sessionsByTokenHash.Remove(k, out var item))
                    removed.Add(item);
            }
        }

        if (removed.Count > 0)
        {
            _auth.AppendAuditEvent(new AuditEventInput(
                EventType: "auth.terminal_sessions_invalidated",
                Outcome: "success",
                TargetType: "terminal",
                TargetId: key,
                DetailsJson: $"{{\"count\":{removed.Count},\"reason\":\"{EscapeJson(reason)}\"}}",
                TerminalId: key));
        }

        return removed.Count;
    }

    public int InvalidateUserSessions(string userId, string reason = "security_change")
    {
        if (string.IsNullOrWhiteSpace(userId))
            return 0;

        List<StoredSession> removed = [];
        lock (_lock)
        {
            var keysToRemove = _sessionsByTokenHash
                .Where(kv => string.Equals(kv.Value.UserId, userId, StringComparison.Ordinal))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in keysToRemove)
            {
                if (_sessionsByTokenHash.Remove(key, out var item))
                    removed.Add(item);
            }
        }

        if (removed.Count > 0)
        {
            _auth.AppendAuditEvent(new AuditEventInput(
                EventType: "auth.user_sessions_invalidated",
                Outcome: "success",
                ActorUserId: userId,
                ActorUsername: removed[0].Username,
                TargetType: "user",
                TargetId: userId,
                DetailsJson: $"{{\"count\":{removed.Count},\"reason\":\"{EscapeJson(reason)}\"}}"));
        }

        return removed.Count;
    }

    public int InvalidateAllSessions(string reason = "lock_all")
    {
        int count;
        lock (_lock)
        {
            count = _sessionsByTokenHash.Count;
            _sessionsByTokenHash.Clear();
        }

        if (count > 0)
        {
            _auth.AppendAuditEvent(new AuditEventInput(
                EventType: "auth.all_sessions_invalidated",
                Outcome: "success",
                TargetType: "system",
                TargetId: "sessions",
                DetailsJson: $"{{\"count\":{count},\"reason\":\"{EscapeJson(reason)}\"}}"));
        }

        return count;
    }

    public RecoveryPasswordResetResult ResetOwnerPasswordWithRecoveryKeyAndInvalidate(
        string username,
        string recoveryKey,
        string newPassword)
    {
        var result = _auth.ResetOwnerPasswordWithRecoveryKey(username, recoveryKey, newPassword);
        if (result.Succeeded && result.User is not null)
        {
            InvalidateUserSessions(result.User.Id, "recovery_password_reset");
        }
        return result;
    }

    public void EnsureAnyPermission(
        AuthenticatedActor actor,
        IReadOnlyList<string> anyOfPermissions,
        string targetType,
        string targetId,
        string action)
    {
        ArgumentNullException.ThrowIfNull(actor);
        foreach (var perm in anyOfPermissions)
        {
            if (actor.Permissions.Contains(perm, StringComparer.Ordinal))
                return;
        }

        var requiredSummary = string.Join("|", anyOfPermissions);
        RecordPermissionDenied(actor, requiredSummary, targetType, targetId, action);
        throw new InvalidOperationException($"FORBIDDEN_PERMISSION:Missing required permission ({requiredSummary}).");
    }

    public void EnsurePermission(
        AuthenticatedActor actor,
        string permission,
        string targetType,
        string targetId,
        string action)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Permissions.Contains(permission, StringComparer.Ordinal))
            return;

        RecordPermissionDenied(actor, permission, targetType, targetId, action);
        throw new InvalidOperationException($"FORBIDDEN_PERMISSION:Missing required permission '{permission}'.");
    }

    public UserRecord CreateUserAuthorized(AuthenticatedActor actor, CreateUserInput input)
    {
        EnsurePermission(actor, "users.manage", "user", input.Username ?? string.Empty, "user.create");
        var normalizedRoles = input.RoleCodes
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim().ToLowerInvariant())
            .ToArray();

        if (normalizedRoles.Contains("owner", StringComparer.Ordinal) &&
            !actor.Roles.Contains("owner", StringComparer.Ordinal))
        {
            RecordRoleEscalationDenied(actor, "user.create_denied", input.Username ?? string.Empty, "Non-owner cannot assign owner role.");
            throw new InvalidOperationException("OWNER_ROLE_REQUIRED:Only an active owner can create an owner account.");
        }

        return _auth.CreateUser(input, actor.UserId);
    }

    public UserRecord SetUserActiveAuthorized(AuthenticatedActor actor, string targetUserId, bool isActive)
    {
        EnsurePermission(actor, "users.manage", "user", targetUserId, isActive ? "user.activate" : "user.deactivate");
        var target = _auth.GetUserById(targetUserId)
            ?? throw new InvalidOperationException($"USER_NOT_FOUND: User '{targetUserId}' was not found.");

        if (target.Roles.Contains("owner", StringComparer.Ordinal) &&
            !actor.Roles.Contains("owner", StringComparer.Ordinal))
        {
            RecordRoleEscalationDenied(actor, "user.status_denied", targetUserId, "Non-owner cannot change owner account status.");
            throw new InvalidOperationException("OWNER_ROLE_REQUIRED:Only an active owner can activate or deactivate an owner account.");
        }

        var updated = _auth.SetUserActive(targetUserId, isActive, actor.UserId);
        if (!isActive)
        {
            InvalidateUserSessions(targetUserId, "user_deactivated");
        }
        return updated;
    }

    public UserRecord SetUserRolesAuthorized(AuthenticatedActor actor, string targetUserId, IReadOnlyList<string> roleCodes)
    {
        EnsurePermission(actor, "users.manage", "user", targetUserId, "user.set_roles");
        var target = _auth.GetUserById(targetUserId)
            ?? throw new InvalidOperationException($"USER_NOT_FOUND: User '{targetUserId}' was not found.");

        var normalizedNewRoles = roleCodes
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim().ToLowerInvariant())
            .ToArray();

        var involvesOwner = target.Roles.Contains("owner", StringComparer.Ordinal) ||
                            normalizedNewRoles.Contains("owner", StringComparer.Ordinal);

        if (involvesOwner && !actor.Roles.Contains("owner", StringComparer.Ordinal))
        {
            RecordRoleEscalationDenied(actor, "user.roles_denied", targetUserId, "Non-owner cannot grant or modify owner role.");
            throw new InvalidOperationException("OWNER_ROLE_REQUIRED:Only an active owner can grant or modify the owner role.");
        }

        var updated = _auth.SetUserRoles(targetUserId, roleCodes, actor.UserId);
        InvalidateUserSessions(targetUserId, "roles_updated");
        return updated;
    }

    public UserRecord ResetPasswordAuthorized(AuthenticatedActor actor, string targetUserId, string newPassword)
    {
        EnsurePermission(actor, "users.manage", "user", targetUserId, "user.reset_password");
        var target = _auth.GetUserById(targetUserId)
            ?? throw new InvalidOperationException($"USER_NOT_FOUND: User '{targetUserId}' was not found.");

        if (target.Roles.Contains("owner", StringComparer.Ordinal) &&
            !actor.Roles.Contains("owner", StringComparer.Ordinal))
        {
            RecordRoleEscalationDenied(actor, "user.password_reset_denied", targetUserId, "Non-owner cannot reset owner password.");
            throw new InvalidOperationException("OWNER_ROLE_REQUIRED:Only an active owner can reset an owner password.");
        }

        var updated = _auth.ResetPassword(targetUserId, newPassword, actor.UserId);
        InvalidateUserSessions(targetUserId, "password_reset");
        return updated;
    }

    public void RecordUnauthorizedAttempt(string channel, string action, string targetId, string reason)
    {
        _auth.AppendAuditEvent(new AuditEventInput(
            EventType: "auth.unauthorized_access",
            Outcome: "denied",
            TargetType: channel,
            TargetId: targetId,
            DetailsJson: $"{{\"action\":\"{EscapeJson(action)}\",\"reason\":\"{EscapeJson(reason)}\"}}"));
    }

    public void RecordPermissionDenied(
        AuthenticatedActor actor,
        string missingPermission,
        string targetType,
        string targetId,
        string action)
    {
        _auth.AppendAuditEvent(new AuditEventInput(
            EventType: "auth.permission_denied",
            Outcome: "denied",
            ActorUserId: actor.UserId,
            ActorUsername: actor.Username,
            TargetType: targetType,
            TargetId: targetId,
            DetailsJson: $"{{\"action\":\"{EscapeJson(action)}\",\"requiredPermission\":\"{EscapeJson(missingPermission)}\"}}",
            TerminalId: actor.TerminalId));
    }

    public void RecordSensitiveOperationSuccess(
        AuthenticatedActor actor,
        string eventType,
        string targetType,
        string targetId,
        string detailsJson = "{}")
    {
        _auth.AppendAuditEvent(new AuditEventInput(
            EventType: eventType,
            Outcome: "success",
            ActorUserId: actor.UserId,
            ActorUsername: actor.Username,
            TargetType: targetType,
            TargetId: targetId,
            DetailsJson: string.IsNullOrWhiteSpace(detailsJson) ? "{}" : detailsJson,
            TerminalId: actor.TerminalId));
    }

    private void RecordRoleEscalationDenied(
        AuthenticatedActor actor,
        string eventType,
        string targetId,
        string reason)
    {
        _auth.AppendAuditEvent(new AuditEventInput(
            EventType: eventType,
            Outcome: "denied",
            ActorUserId: actor.UserId,
            ActorUsername: actor.Username,
            TargetType: "user",
            TargetId: targetId,
            DetailsJson: $"{{\"reason\":\"{EscapeJson(reason)}\"}}"));
    }

    private (string RawToken, NativeSessionSnapshot Snapshot) IssueSession(
        UserRecord user,
        IReadOnlyList<string> permissions,
        string clientKind,
        string method,
        string? terminalIdOverride = null)
    {
        var token = GenerateToken();
        var tokenHash = HashToken(token);
        var sessionId = "ses-" + Guid.NewGuid().ToString("N")[..12];
        var now = _utcNow();
        var absExp = now.Add(_sessionLifetime);
        var idleExp = now.Add(_idleTimeout) < absExp ? now.Add(_idleTimeout) : absExp;
        var resolvedTerminalId = string.IsNullOrWhiteSpace(terminalIdOverride)
            ? _terminalId
            : terminalIdOverride.Trim();

        var stored = new StoredSession(
            sessionId,
            user.Id,
            user.Username,
            now,
            idleExp,
            absExp,
            string.IsNullOrWhiteSpace(clientKind) ? "desktop" : clientKind.Trim(),
            resolvedTerminalId);

        lock (_lock)
        {
            PurgeExpiredLocked(now);
            _sessionsByTokenHash[tokenHash] = stored;
        }

        var actor = new AuthenticatedActor(
            user.Id,
            user.Username,
            user.DisplayName,
            user.Roles,
            permissions,
            resolvedTerminalId,
            user.HasPin);

        _auth.AppendAuditEvent(new AuditEventInput(
            EventType: "auth.session_created",
            Outcome: "success",
            ActorUserId: actor.UserId,
            ActorUsername: actor.Username,
            TargetType: "session",
            TargetId: sessionId,
            DetailsJson: $"{{\"clientKind\":\"{EscapeJson(stored.ClientKind)}\",\"method\":\"{EscapeJson(method)}\"}}",
            TerminalId: resolvedTerminalId));

        return (token, new NativeSessionSnapshot(actor, now, idleExp, absExp, stored.ClientKind));
    }

    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        var expired = _sessionsByTokenHash
            .Where(kv => now >= kv.Value.AbsoluteExpiresAtUtc || now >= kv.Value.IdleExpiresAtUtc)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in expired)
            _sessionsByTokenHash.Remove(k);
    }

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashToken(string rawToken)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(digest);
    }

    private static string EscapeJson(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal);

    private sealed record StoredSession(
        string SessionId,
        string UserId,
        string Username,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset IdleExpiresAtUtc,
        DateTimeOffset AbsoluteExpiresAtUtc,
        string ClientKind,
        string TerminalId);
}
