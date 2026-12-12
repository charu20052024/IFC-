using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Stateful WebView2 host bridge router that owns the active native session binding,
/// enforces authentication and permissions across every bridge domain, and stamps
/// server-resolved actor attribution onto store writes and audit logs.
/// </summary>
public sealed class DesktopBridgeRouter : IBridgeRouter
{
    private readonly ProductStore _products;
    private readonly PurchaseStore _purchases;
    private readonly SaleStore _sales;
    private readonly AuthStore _auth;
    private readonly AuthSessionManager _sessions;
    private readonly DashboardStore? _dashboard;
    private readonly ReportsStore? _reports;
    private readonly object _sessionLock = new();
    private string? _activeWebViewToken;

    public DesktopBridgeRouter(
        ProductStore products,
        PurchaseStore purchases,
        SaleStore sales,
        AuthStore auth,
        AuthSessionManager sessions,
        DashboardStore? dashboard = null,
        ReportsStore? reports = null)
    {
        _products = products ?? throw new ArgumentNullException(nameof(products));
        _purchases = purchases ?? throw new ArgumentNullException(nameof(purchases));
        _sales = sales ?? throw new ArgumentNullException(nameof(sales));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _dashboard = dashboard;
        _reports = reports;
    }

    public AuthenticatedActor? GetCurrentActor()
    {
        string? token;
        lock (_sessionLock)
        {
            token = _activeWebViewToken;
        }

        var snapshot = _sessions.ValidateToken(token);
        if (snapshot is null)
        {
            lock (_sessionLock)
            {
                if (string.Equals(_activeWebViewToken, token, StringComparison.Ordinal))
                    _activeWebViewToken = null;
            }
            return null;
        }

        return snapshot.Actor;
    }

    public Task<object> DispatchAsync(string type, JsonElement payload, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Dispatch(type, payload));
    }

    public object Dispatch(string type, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        if (type.StartsWith("auth.", StringComparison.Ordinal))
            return DispatchAuth(type, payload);

        var actor = RequireAuthenticatedActor(type);

        return type switch
        {
            var t when t.StartsWith("product.", StringComparison.Ordinal) => DispatchProduct(t, payload, actor),
            var t when t.StartsWith("purchase.", StringComparison.Ordinal) ||
                            t.StartsWith("supplier.", StringComparison.Ordinal) => DispatchPurchase(t, payload, actor),
            var t when t.StartsWith("inventory.", StringComparison.Ordinal) => DispatchInventory(t, payload, actor),
            var t when t.StartsWith("pos.", StringComparison.Ordinal) => DispatchPos(t, payload, actor),
            var t when t.StartsWith("dashboard.", StringComparison.Ordinal) => DispatchDashboard(t, payload, actor),
            var t when t.StartsWith("reports.", StringComparison.Ordinal) => DispatchReports(t, payload, actor),
            _ => throw new InvalidOperationException($"Unhandled message type: {type}"),
        };
    }

    private object DispatchAuth(string type, JsonElement payload)
    {
        switch (type)
        {
            case "auth.status":
            {
                var actor = GetCurrentActor();
                return new
                {
                    needsBootstrap = _auth.NeedsOwnerBootstrap(),
                    authenticated = actor is not null,
                    hasPin = actor?.HasPin ?? false,
                    pinLoginAvailable = _auth.HasAnyPinConfigured(),
                    user = actor is null ? null : AuthBridgeMapper.ToSafeActorDto(actor),
                    permissions = actor?.Permissions ?? Array.Empty<string>(),
                };
            }

            case "auth.bootstrapOwner":
            {
                var input = AuthBridgeMapper.ParseBootstrapOwnerInput(payload);
                var result = _sessions.BootstrapOwnerAndCreateSession(input, clientKind: "desktop-webview");
                lock (_sessionLock)
                {
                    _activeWebViewToken = result.AccessToken;
                }

                // Never return raw token or hashes to WebView storage.
                return new
                {
                    authenticated = true,
                    user = AuthBridgeMapper.ToSafeActorDto(result.Actor),
                    permissions = result.Actor.Permissions,
                    recoveryKey = result.RecoveryKey,
                    expiresAtUtc = result.ExpiresAtUtc.ToString("O"),
                };
            }

            case "auth.login":
            {
                var username = AuthBridgeMapper.GetString(payload, "username");
                var password = AuthBridgeMapper.GetString(payload, "password");
                var result = _sessions.CreateSessionWithPassword(username, password, clientKind: "desktop-webview");
                if (!result.Succeeded || result.Actor is null || string.IsNullOrEmpty(result.AccessToken))
                {
                    throw new InvalidOperationException($"{result.Code}:{result.Message}");
                }

                ReplaceActiveToken(result.AccessToken);
                return new
                {
                    authenticated = true,
                    user = AuthBridgeMapper.ToSafeActorDto(result.Actor),
                    permissions = result.Actor.Permissions,
                    expiresAtUtc = result.ExpiresAtUtc?.ToString("O"),
                };
            }

            case "auth.verifyPin":
            {
                var username = AuthBridgeMapper.GetString(payload, "username");
                var pin = AuthBridgeMapper.GetString(payload, "pin");
                var result = _sessions.CreateSessionWithPin(username, pin, clientKind: "desktop-webview");
                if (!result.Succeeded || result.Actor is null || string.IsNullOrEmpty(result.AccessToken))
                {
                    throw new InvalidOperationException($"{result.Code}:{result.Message}");
                }

                ReplaceActiveToken(result.AccessToken);
                return new
                {
                    authenticated = true,
                    user = AuthBridgeMapper.ToSafeActorDto(result.Actor),
                    permissions = result.Actor.Permissions,
                    expiresAtUtc = result.ExpiresAtUtc?.ToString("O"),
                };
            }

            case "auth.logout":
            {
                string? prevToken;
                lock (_sessionLock)
                {
                    prevToken = _activeWebViewToken;
                    _activeWebViewToken = null;
                }

                var revoked = _sessions.RevokeToken(prevToken, "webview_logout");
                return new { authenticated = false, loggedOut = revoked };
            }

            case "auth.resetOwnerPassword":
            {
                var username = AuthBridgeMapper.GetString(payload, "username");
                var recoveryKey = AuthBridgeMapper.GetString(payload, "recoveryKey");
                var newPassword = AuthBridgeMapper.GetString(payload, "newPassword");
                var reset = _sessions.ResetOwnerPasswordWithRecoveryKeyAndInvalidate(username, recoveryKey, newPassword);
                if (!reset.Succeeded)
                    throw new InvalidOperationException($"{reset.Code}:{reset.Message}");

                // Clear active WebView session if the reset invalidated it.
                _ = GetCurrentActor();

                return new
                {
                    ok = true,
                    code = reset.Code,
                    message = reset.Message,
                    newRecoveryKey = reset.NewRecoveryKey,
                };
            }

            case "auth.listRoles":
            {
                var actor = RequireAuthenticatedActor(type);
                AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);
                return new
                {
                    roles = _auth.ListRoles().Select(AuthBridgeMapper.ToRoleDto).ToList(),
                };
            }

            case "auth.listUsers":
            {
                var actor = RequireAuthenticatedActor(type);
                AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);
                return new
                {
                    users = _auth.ListUsers().Select(AuthBridgeMapper.ToSafeUserDto).ToList(),
                };
            }

            case "auth.createUser":
            {
                var actor = RequireAuthenticatedActor(type);
                var userEl = payload.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object ? u : payload;
                var input = AuthBridgeMapper.ParseCreateUserInput(userEl);
                var created = _sessions.CreateUserAuthorized(actor, input);
                return new { user = AuthBridgeMapper.ToSafeUserDto(created) };
            }

            case "auth.setUserActive":
            {
                var actor = RequireAuthenticatedActor(type);
                var targetId = AuthBridgeMapper.GetString(payload, "userId");
                var isActive = payload.TryGetProperty("isActive", out var actEl) && actEl.ValueKind == JsonValueKind.True;
                var updated = _sessions.SetUserActiveAuthorized(actor, targetId, isActive);
                return new { user = AuthBridgeMapper.ToSafeUserDto(updated) };
            }

            case "auth.setUserRoles":
            {
                var actor = RequireAuthenticatedActor(type);
                var targetId = AuthBridgeMapper.GetString(payload, "userId");
                var roleCodes = AuthBridgeMapper.ParseRoleCodes(payload);
                var updated = _sessions.SetUserRolesAuthorized(actor, targetId, roleCodes);
                return new { user = AuthBridgeMapper.ToSafeUserDto(updated) };
            }

            case "auth.resetPassword":
            {
                var actor = RequireAuthenticatedActor(type);
                var targetId = AuthBridgeMapper.GetString(payload, "userId");
                var newPassword = AuthBridgeMapper.GetString(payload, "newPassword");
                var updated = _sessions.ResetPasswordAuthorized(actor, targetId, newPassword);
                return new { user = AuthBridgeMapper.ToSafeUserDto(updated) };
            }

            case "auth.listAuditEvents":
            {
                var actor = RequireAuthenticatedActor(type);
                AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);
                var limit = 100;
                if (payload.TryGetProperty("limit", out var lim) &&
                    lim.ValueKind == JsonValueKind.Number &&
                    lim.TryGetInt32(out var parsedLimit) &&
                    parsedLimit is > 0 and <= 1000)
                {
                    limit = parsedLimit;
                }
                var eventType = payload.TryGetProperty("eventType", out var et) && et.ValueKind == JsonValueKind.String
                    ? et.GetString()
                    : null;
                return new
                {
                    events = _auth.ListAuditEvents(limit, eventType).Select(AuthBridgeMapper.ToAuditEventDto).ToList(),
                };
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private object DispatchProduct(string type, JsonElement payload, AuthenticatedActor actor)
    {
        AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);

        switch (type)
        {
            case "product.list":
                return new { products = _products.List() };

            case "product.nextCodes":
            {
                var category = payload.TryGetProperty("category", out var c)
                    ? c.GetString()
                    : null;
                var (sku, plu) = _products.PeekNextCodes(category);
                return new { sku, plu };
            }

            case "product.checkConflicts":
            {
                var sku = payload.GetProperty("sku").GetString();
                var plu = payload.GetProperty("plu").GetString();
                var excludeId = payload.TryGetProperty("excludeId", out var ex) ? ex.GetString() : null;
                var barcodes = new List<string>();
                if (payload.TryGetProperty("barcodeValues", out var arr) &&
                    arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var b in arr.EnumerateArray())
                    {
                        var v = b.GetString();
                        if (!string.IsNullOrEmpty(v)) barcodes.Add(v);
                    }
                }
                var c = _products.CheckConflicts(sku, plu, barcodes, excludeId);
                return new { sku = c.Sku, plu = c.Plu, barcodes = c.Barcodes };
            }

            case "product.save":
            {
                var productEl = payload.GetProperty("product");
                var product = JsonNode.Parse(productEl.GetRawText()) as JsonObject
                    ?? throw new InvalidOperationException("Missing product payload");
                var saved = _products.Save(product);
                var pid = saved["id"]?.GetValue<string>() ?? string.Empty;
                _sessions.RecordSensitiveOperationSuccess(actor, "product.saved", "product", pid);
                return new { product = saved };
            }

            case "product.delete":
            {
                var id = payload.GetProperty("id").GetString()!;
                var deleted = _products.Delete(id);
                _sessions.RecordSensitiveOperationSuccess(actor, "product.deleted", "product", id);
                return new { deleted };
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private object DispatchPurchase(string type, JsonElement payload, AuthenticatedActor actor)
    {
        AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);

        switch (type)
        {
            case "supplier.list":
                return new
                {
                    suppliers = _purchases.ListSuppliers()
                        .Select(PurchaseBridgeMapper.ToSupplierDto)
                        .ToList(),
                };

            case "supplier.save":
            {
                var supEl = payload.GetProperty("supplier");
                var input = PurchaseBridgeMapper.ParseSupplierInput(supEl);
                var saved = _purchases.SaveSupplier(input);
                _sessions.RecordSensitiveOperationSuccess(actor, "supplier.saved", "supplier", saved.Id);
                return new { supplier = PurchaseBridgeMapper.ToSupplierDto(saved) };
            }

            case "purchase.list":
            {
                var filter = payload.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.Object
                    ? PurchaseBridgeMapper.ParsePurchaseFilter(f)
                    : null;
                return new
                {
                    receipts = _purchases.List(filter)
                        .Select(PurchaseBridgeMapper.ToReceiptDto)
                        .ToList(),
                };
            }

            case "purchase.get":
            {
                var id = payload.GetProperty("id").GetString()
                    ?? throw new InvalidOperationException("RECEIPT_NOT_FOUND");
                var rec = _purchases.Get(id);
                return new { receipt = rec is null ? null : PurchaseBridgeMapper.ToReceiptDto(rec) };
            }

            case "purchase.saveDraft":
            {
                var draftEl = payload.GetProperty("draft");
                var input = PurchaseBridgeMapper.ParseDraftInput(draftEl);
                var saved = _purchases.SaveDraft(input, actor);
                return new { receipt = PurchaseBridgeMapper.ToReceiptDto(saved) };
            }

            case "purchase.cancelDraft":
            {
                var id = payload.GetProperty("id").GetString()
                    ?? throw new InvalidOperationException("RECEIPT_NOT_FOUND");
                var cancelled = _purchases.CancelDraft(id, actor);
                _sessions.RecordSensitiveOperationSuccess(actor, "purchase.cancelled", "purchase", cancelled.Id);
                return new { receipt = PurchaseBridgeMapper.ToReceiptDto(cancelled) };
            }

            case "purchase.confirm":
            {
                var id = payload.GetProperty("id").GetString()
                    ?? throw new InvalidOperationException("RECEIPT_NOT_FOUND");
                var confirmed = _purchases.Confirm(id, actor);
                _sessions.RecordSensitiveOperationSuccess(actor, "purchase.confirmed", "purchase", confirmed.Id);
                return new { receipt = PurchaseBridgeMapper.ToReceiptDto(confirmed) };
            }

            case "purchase.getReturnContext":
            {
                var id = payload.GetProperty("id").GetString()
                    ?? throw new InvalidOperationException("RECEIPT_NOT_FOUND");
                var context = _purchases.GetPurchaseReturnContext(id);
                object? contextDto = context is null
                    ? null
                    : PurchaseBridgeMapper.ToPurchaseReturnContextDto(context);
                return new { context = contextDto };
            }

            case "purchase.postReturn":
            {
                var inputEl = payload.TryGetProperty("purchaseReturn", out var nested) &&
                              nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : throw new InvalidOperationException("Missing purchaseReturn payload");
                var input = PurchaseBridgeMapper.ParsePostPurchaseReturnInput(inputEl);
                var result = _purchases.PostPurchaseReturn(input, actor);
                _sessions.RecordSensitiveOperationSuccess(actor, "purchase.postReturn", "purchase_return", result.ReturnRecord.Id);
                var freshContext = _purchases.GetPurchaseReturnContext(result.ReturnRecord.PurchaseId)!;
                return new
                {
                    result = new
                    {
                        returnRecord = PurchaseBridgeMapper.ToPurchaseReturnDto(result.ReturnRecord),
                        alreadyCommitted = result.AlreadyCommitted,
                        context = PurchaseBridgeMapper.ToPurchaseReturnContextDto(freshContext),
                    },
                };
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private object DispatchInventory(string type, JsonElement payload, AuthenticatedActor actor)
    {
        AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);
        var result = InventoryBridgeDispatcher.Dispatch(type, payload, _products, _purchases, actor);

        if (type is "inventory.postOpeningStock" or "inventory.postAdjustment")
        {
            _sessions.RecordSensitiveOperationSuccess(actor, type, "inventory", type);
        }

        return result;
    }

    private object DispatchPos(string type, JsonElement payload, AuthenticatedActor actor)
    {
        AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);
        var result = PosBridgeDispatcher.Dispatch(type, payload, _products, _sales, actor, _sessions);

        if (type is "pos.postReturn" or "pos.openShift" or "pos.recordCashMovement" or "pos.closeShift" or "pos.discardHeldBill")
        {
            _sessions.RecordSensitiveOperationSuccess(actor, type, "pos", type);
        }

        return result;
    }

    private object DispatchDashboard(string type, JsonElement payload, AuthenticatedActor actor)
    {
        AuthBridgeMapper.AuthorizeOperation(_sessions, actor, type);
        var dashboard = _dashboard
            ?? throw new InvalidOperationException("DASHBOARD_UNAVAILABLE:Dashboard data is not available in this host.");
        return DashboardBridgeDispatcher.Dispatch(type, dashboard);
    }

    private object DispatchReports(string type, JsonElement payload, AuthenticatedActor actor)
    {
        var reports = _reports
            ?? throw new InvalidOperationException("REPORTS_UNAVAILABLE:Report data is not available in this host.");
        var query = ReportsBridgeDispatcher.ParseQuery(payload);
        var scope = AuthBridgeMapper.AuthorizeReports(_sessions, actor, query.Type);
        return ReportsBridgeDispatcher.Dispatch(type, payload, reports, scope);
    }

    private AuthenticatedActor RequireAuthenticatedActor(string operation)
    {
        var actor = GetCurrentActor();
        if (actor is not null)
            return actor;

        _sessions.RecordUnauthorizedAttempt("webview_bridge", operation, operation, "Missing, expired, or invalidated native session.");
        throw new InvalidOperationException("AUTH_REQUIRED:Authenticated session is required.");
    }

    private void ReplaceActiveToken(string newToken)
    {
        string? prevToken;
        lock (_sessionLock)
        {
            prevToken = _activeWebViewToken;
            _activeWebViewToken = newToken;
        }

        if (!string.IsNullOrWhiteSpace(prevToken) && !string.Equals(prevToken, newToken, StringComparison.Ordinal))
        {
            _sessions.RevokeToken(prevToken, "session_switched");
        }
    }
}
