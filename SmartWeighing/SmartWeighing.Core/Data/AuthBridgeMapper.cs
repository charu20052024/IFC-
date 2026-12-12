using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Shared auth/permission policy definitions, JSON parsers, and safe DTO mappers
/// used by both DesktopBridgeRouter (WebView2) and LocalPurchaseApiServer (HTTP).
/// Never exposes password hashes, PIN hashes, recovery keys, or session tokens in DTOs.
/// </summary>
public static class AuthBridgeMapper
{
    private static readonly string[] ProductReadPermissions =
    [
        "pricing.write",
        "pos.sell",
        "weighing.capture",
        "purchases.write",
        "inventory.adjust",
        "reports.read_stock",
        "reports.read_all",
    ];

    private static readonly string[] PurchaseReadPermissions =
    [
        "purchases.write",
        "reports.read_stock",
        "reports.read_all",
    ];

    private static readonly string[] InventoryReadPermissions =
    [
        "inventory.adjust",
        "reports.read_stock",
        "reports.read_all",
    ];

    private static readonly string[] OrdersReadPermissions =
    [
        "pos.sell",
        "pos.return_request",
        "pos.return_approve",
        "reports.read_all",
        "reports.read_own",
    ];

    private static readonly string[] ShiftReadPermissions =
    [
        "pos.shift.open",
        "pos.shift.close",
        "pos.cash_movement",
        "pos.sell",
        "reports.read_all",
        "reports.read_own",
    ];

    private static readonly string[] TerminalReadPermissions =
    [
        "device.configure",
        "users.manage",
        "reports.read_all",
    ];

    private static readonly string[] DashboardReadPermissions =
    [
        .. OrdersReadPermissions,
        .. InventoryReadPermissions,
        .. ProductReadPermissions,
        "users.manage",
        "audit.read",
    ];

    private static readonly string[] ReportsAllPermissions = ["reports.read_all"];
    private static readonly string[] ReportsStockPermissions = ["reports.read_stock", "reports.read_all"];
    private static readonly string[] ReportsOwnPermissions = ["reports.read_own", "reports.read_all"];

    public static void AuthorizeOperation(
        AuthSessionManager sessions,
        AuthenticatedActor actor,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(actor);

        switch (operation)
        {
            case "product.list":
            case "product.nextCodes":
            case "product.checkConflicts":
                sessions.EnsureAnyPermission(actor, ProductReadPermissions, "product", operation, operation);
                break;

            case "product.save":
            case "product.delete":
                sessions.EnsurePermission(actor, "pricing.write", "product", operation, operation);
                break;

            case "supplier.list":
            case "purchase.list":
            case "purchase.get":
            case "purchase.getReturnContext":
                sessions.EnsureAnyPermission(actor, PurchaseReadPermissions, "purchase", operation, operation);
                break;

            case "supplier.save":
            case "purchase.saveDraft":
            case "purchase.cancelDraft":
            case "purchase.confirm":
            case "purchase.postReturn":
                sessions.EnsurePermission(actor, "purchases.write", "purchase", operation, operation);
                break;

            case "inventory.listOpeningMovements":
            case "inventory.listMovements":
            case "inventory.listBalances":
                sessions.EnsureAnyPermission(actor, InventoryReadPermissions, "inventory", operation, operation);
                break;

            case "inventory.postOpeningStock":
            case "inventory.postAdjustment":
                sessions.EnsurePermission(actor, "inventory.adjust", "inventory", operation, operation);
                break;

            case "pos.listSales":
            case "pos.getSale":
                sessions.EnsureAnyPermission(actor, OrdersReadPermissions, "sale", operation, operation);
                break;

            case "pos.checkout":
            case "pos.holdBill":
            case "pos.listHeldBills":
            case "pos.getHeldBill":
            case "pos.discardHeldBill":
                sessions.EnsurePermission(actor, "pos.sell", "pos", operation, operation);
                break;

            case "pos.postReturn":
                sessions.EnsurePermission(actor, "pos.return_approve", "sale_return", operation, operation);
                break;

            case "pos.getActiveShift":
            case "pos.listShifts":
            case "pos.getShift":
                sessions.EnsureAnyPermission(actor, ShiftReadPermissions, "shift", operation, operation);
                break;

            case "pos.openShift":
                sessions.EnsurePermission(actor, "pos.shift.open", "shift", operation, operation);
                break;

            case "pos.recordCashMovement":
                sessions.EnsurePermission(actor, "pos.cash_movement", "cash_movement", operation, operation);
                break;

            case "pos.closeShift":
                sessions.EnsurePermission(actor, "pos.shift.close", "shift", operation, operation);
                break;

            case "auth.listRoles":
            case "auth.listUsers":
            case "auth.createUser":
            case "auth.setUserActive":
            case "auth.setUserRoles":
            case "auth.resetPassword":
                sessions.EnsurePermission(actor, "users.manage", "user", operation, operation);
                break;

            case "auth.listAuditEvents":
                sessions.EnsurePermission(actor, "audit.read", "audit", operation, operation);
                break;

            case "terminal.list":
                sessions.EnsureAnyPermission(actor, TerminalReadPermissions, "terminal", operation, operation);
                break;

            case "terminal.enroll":
            case "terminal.setActive":
            case "terminal.rotateSecret":
                sessions.EnsurePermission(actor, "device.configure", "terminal", operation, operation);
                break;

            case "dashboard.get":
                sessions.EnsureAnyPermission(actor, DashboardReadPermissions, "dashboard", operation, operation);
                break;

            default:
                sessions.RecordPermissionDenied(actor, "unknown_operation", "system", operation, operation);
                throw new InvalidOperationException($"FORBIDDEN_PERMISSION:Operation '{operation}' is not permitted.");
        }
    }

    public static ReportsScope AuthorizeReports(
        AuthSessionManager sessions,
        AuthenticatedActor actor,
        string reportType)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(actor);

        var type = (reportType ?? string.Empty).Trim().ToLowerInvariant();
        var required = type switch
        {
            "stock" or "expiry" => ReportsStockPermissions,
            "sales" or "shifts" or "returns" or "discounts" => ReportsOwnPermissions,
            "purchases" => ReportsAllPermissions,
            _ => null,
        };

        if (required is null)
        {
            sessions.RecordPermissionDenied(actor, "reports.read_all", "reports", type, "reports.get");
            throw new InvalidOperationException($"INVALID_REPORT_TYPE:Unknown report type '{type}'.");
        }

        sessions.EnsureAnyPermission(actor, required, "reports", type, "reports.get");

        return new ReportsScope(
            actor.Permissions.Contains("reports.read_all", StringComparer.Ordinal),
            actor.Permissions.Contains("reports.read_stock", StringComparer.Ordinal),
            actor.Permissions.Contains("reports.read_own", StringComparer.Ordinal),
            actor.UserId);
    }

    public static BootstrapOwnerInput ParseBootstrapOwnerInput(JsonElement el) =>
        new(
            Username: GetString(el, "username"),
            DisplayName: GetString(el, "displayName"),
            Password: GetString(el, "password"));

    public static CreateUserInput ParseCreateUserInput(JsonElement el)
    {
        var roleCodes = ParseRoleCodes(el);
        string? pin = null;
        if (el.TryGetProperty("pin", out var pinEl) && pinEl.ValueKind == JsonValueKind.String)
        {
            pin = pinEl.GetString();
        }
        var isActive = !el.TryGetProperty("isActive", out var actEl) || actEl.ValueKind != JsonValueKind.False;

        return new CreateUserInput(
            Username: GetString(el, "username"),
            DisplayName: GetString(el, "displayName"),
            Password: GetString(el, "password"),
            RoleCodes: roleCodes,
            Pin: pin,
            IsActive: isActive);
    }

    public static IReadOnlyList<string> ParseRoleCodes(JsonElement el)
    {
        var list = new List<string>();
        if (el.TryGetProperty("roleCodes", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
            }
        }
        else if (el.TryGetProperty("roles", out var altArr) && altArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in altArr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
            }
        }

        return list;
    }

    public static object ToSafeActorDto(AuthenticatedActor actor) => new
    {
        id = actor.UserId,
        username = actor.Username,
        displayName = actor.DisplayName,
        roles = actor.Roles,
        terminalId = actor.TerminalId,
        hasPin = actor.HasPin,
    };

    public static object ToSafeUserDto(UserRecord user) => new
    {
        id = user.Id,
        username = user.Username,
        displayName = user.DisplayName,
        isActive = user.IsActive,
        failedAttempts = user.FailedAttempts,
        lockedUntilUtc = user.LockedUntilUtc,
        lastLoginAtUtc = user.LastLoginAtUtc,
        passwordChangedAtUtc = user.PasswordChangedAtUtc,
        createdAt = user.CreatedAt,
        updatedAt = user.UpdatedAt,
        roles = user.Roles,
        hasPin = user.HasPin,
    };

    public static object ToRoleDto(RoleDefinition role) => new
    {
        code = role.Code,
        name = role.Name,
        description = role.Description,
        isSystem = role.IsSystem,
        permissions = role.Permissions,
    };

    public static object ToAuditEventDto(AuditEventRecord ev) => new
    {
        id = ev.Id,
        occurredAt = ev.OccurredAt,
        eventType = ev.EventType,
        outcome = ev.Outcome,
        actorUserId = ev.ActorUserId,
        actorUsername = ev.ActorUsername,
        targetType = ev.TargetType,
        targetId = ev.TargetId,
        detailsJson = ev.DetailsJson,
        terminalId = ev.TerminalId,
    };

    public static string GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;
}
