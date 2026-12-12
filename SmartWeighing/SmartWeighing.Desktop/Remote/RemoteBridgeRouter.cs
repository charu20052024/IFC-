using System.Text;
using System.Text.Json;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Remote;

/// <summary>
/// Maps WebView2 host bridge commands (auth.*, product.*, purchase.*, supplier.*,
/// inventory.*, pos.*, terminal.*) to authenticated HTTPS calls against
/// SmartWeighing.Server via RemoteApiClient while preserving existing UI contracts.
/// </summary>
public sealed class RemoteBridgeRouter : IBridgeRouter
{
    private readonly RemoteApiClient _api;

    public RemoteBridgeRouter(RemoteApiClient api)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
    }

    public async Task<object> DispatchAsync(
        string type,
        JsonElement payload,
        CancellationToken cancellationToken = default)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        if (type.StartsWith("auth.", StringComparison.Ordinal))
            return await DispatchAuthAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("terminal.", StringComparison.Ordinal))
            return await DispatchTerminalAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("product.", StringComparison.Ordinal))
            return await DispatchProductAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("supplier.", StringComparison.Ordinal) ||
            type.StartsWith("purchase.", StringComparison.Ordinal))
            return await DispatchPurchaseAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("inventory.", StringComparison.Ordinal))
            return await DispatchInventoryAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("pos.", StringComparison.Ordinal))
            return await DispatchPosAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("dashboard.", StringComparison.Ordinal))
            return await DispatchDashboardAsync(type, payload, cancellationToken).ConfigureAwait(false);

        if (type.StartsWith("reports.", StringComparison.Ordinal))
            return await DispatchReportsAsync(type, payload, cancellationToken).ConfigureAwait(false);

        throw new InvalidOperationException($"Unhandled message type: {type}");
    }

    private async Task<object> DispatchAuthAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "auth.status":
                return await _api.GetAuthStatusAsync(ct).ConfigureAwait(false);

            case "auth.bootstrapOwner":
            {
                var res = await _api.PostAsync("/api/auth/bootstrap-owner", payload, includeBearer: false, ct).ConfigureAwait(false);
                if (TryGetString(res, "accessToken", out var token))
                    _api.SetAccessToken(token);

                return new
                {
                    authenticated = true,
                    user = res.GetProperty("user"),
                    permissions = res.GetProperty("permissions"),
                    recoveryKey = res.GetProperty("recoveryKey").GetString(),
                    expiresAtUtc = res.GetProperty("expiresAtUtc").GetString(),
                };
            }

            case "auth.login":
            {
                var res = await _api.PostAsync("/api/auth/login", payload, includeBearer: false, ct).ConfigureAwait(false);
                if (TryGetString(res, "accessToken", out var token))
                    _api.SetAccessToken(token);

                return new
                {
                    authenticated = true,
                    user = res.GetProperty("user"),
                    permissions = res.GetProperty("permissions"),
                    expiresAtUtc = TryGetString(res, "expiresAtUtc", out var exp) ? exp : null,
                };
            }

            case "auth.verifyPin":
            {
                var res = await _api.PostAsync("/api/auth/verify-pin", payload, includeBearer: false, ct).ConfigureAwait(false);
                if (TryGetString(res, "accessToken", out var token))
                    _api.SetAccessToken(token);

                return new
                {
                    authenticated = true,
                    user = res.GetProperty("user"),
                    permissions = res.GetProperty("permissions"),
                    expiresAtUtc = TryGetString(res, "expiresAtUtc", out var exp) ? exp : null,
                };
            }

            case "auth.logout":
            {
                if (!_api.HasSession)
                    return new { authenticated = false, loggedOut = false };

                try
                {
                    var res = await _api.PostAsync("/api/auth/logout", new { }, includeBearer: true, ct).ConfigureAwait(false);
                    var loggedOut = res.TryGetProperty("loggedOut", out var lo) && lo.ValueKind == JsonValueKind.True;
                    return new { authenticated = false, loggedOut };
                }
                finally
                {
                    _api.ClearAccessToken();
                }
            }

            case "auth.resetOwnerPassword":
            {
                var res = await _api.PostAsync("/api/auth/reset-owner-password", payload, includeBearer: false, ct).ConfigureAwait(false);
                _api.ClearAccessToken();
                return res;
            }

            case "auth.listRoles":
                return await _api.GetAsync("/api/auth/roles", includeBearer: true, ct).ConfigureAwait(false);

            case "auth.listUsers":
                return await _api.GetAsync("/api/auth/users", includeBearer: true, ct).ConfigureAwait(false);

            case "auth.createUser":
                return await _api.PostAsync("/api/auth/users", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "auth.setUserActive":
            {
                var userId = RequireString(payload, "userId");
                var isActive = payload.TryGetProperty("isActive", out var actEl) && actEl.ValueKind == JsonValueKind.True;
                return await _api.PostAsync(
                    $"/api/auth/users/{Uri.EscapeDataString(userId)}/active",
                    new { isActive },
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "auth.setUserRoles":
            {
                var userId = RequireString(payload, "userId");
                return await _api.PutAsync(
                    $"/api/auth/users/{Uri.EscapeDataString(userId)}/roles",
                    payload,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "auth.resetPassword":
            {
                var userId = RequireString(payload, "userId");
                return await _api.PostAsync(
                    $"/api/auth/users/{Uri.EscapeDataString(userId)}/reset-password",
                    payload,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "auth.listAuditEvents":
            {
                var q = BuildQuery(
                    ("limit", TryGetInt(payload, "limit", out var lim) ? lim.ToString() : null),
                    ("eventType", TryGetString(payload, "eventType", out var et) ? et : null));
                return await _api.GetAsync($"/api/auth/audit-events{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchTerminalAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "terminal.list":
                return await _api.GetAsync("/api/terminals", includeBearer: true, ct).ConfigureAwait(false);

            case "terminal.enroll":
                return await _api.PostAsync("/api/terminals", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "terminal.setActive":
            {
                var id = RequireString(payload, "id");
                var isActive = payload.TryGetProperty("isActive", out var actEl) && actEl.ValueKind == JsonValueKind.True;
                return await _api.PostAsync(
                    $"/api/terminals/{Uri.EscapeDataString(id)}/active",
                    new { isActive },
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "terminal.rotateSecret":
            {
                var id = RequireString(payload, "id");
                return await _api.PostAsync(
                    $"/api/terminals/{Uri.EscapeDataString(id)}/rotate-secret",
                    new { },
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchProductAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "product.list":
            {
                var q = BuildQuery(("status", TryGetString(payload, "status", out var s) ? s : null));
                return await _api.GetAsync($"/api/products{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "product.nextCodes":
            {
                var q = BuildQuery(("category", TryGetString(payload, "category", out var c) ? c : null));
                return await _api.GetAsync($"/api/products/next-codes{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "product.checkConflicts":
                return await _api.PostAsync("/api/products/check-conflicts", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "product.save":
            {
                var productEl = payload.TryGetProperty("product", out var nested) && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : payload;
                if (TryGetString(productEl, "id", out var existingId) && !string.IsNullOrWhiteSpace(existingId))
                {
                    return await _api.PutAsync(
                        $"/api/products/{Uri.EscapeDataString(existingId.Trim())}",
                        payload,
                        includeBearer: true,
                        ct).ConfigureAwait(false);
                }
                return await _api.PostAsync("/api/products", payload, includeBearer: true, ct).ConfigureAwait(false);
            }

            case "product.delete":
            {
                var id = RequireString(payload, "id");
                var q = BuildQuery(("expectedVersion", TryGetLong(payload, "expectedVersion", out var ver) ? ver.ToString() : null));
                return await _api.DeleteAsync($"/api/products/{Uri.EscapeDataString(id)}{q}", body: null, includeBearer: true, ct).ConfigureAwait(false);
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchPurchaseAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "supplier.list":
                return await _api.GetAsync("/api/suppliers", includeBearer: true, ct).ConfigureAwait(false);

            case "supplier.save":
            {
                var supEl = payload.TryGetProperty("supplier", out var nested) && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : payload;
                return await _api.PostAsync("/api/suppliers", supEl, includeBearer: true, ct).ConfigureAwait(false);
            }

            case "purchase.list":
            {
                var filterEl = payload.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.Object ? f : payload;
                var q = BuildQuery(
                    ("search", TryGetString(filterEl, "search", out var srch) ? srch : null),
                    ("status", TryGetString(filterEl, "status", out var st) ? st : null),
                    ("supplierId", TryGetString(filterEl, "supplierId", out var sid) ? sid : null),
                    ("dateFrom", TryGetString(filterEl, "dateFrom", out var df) ? df : null),
                    ("dateTo", TryGetString(filterEl, "dateTo", out var dt) ? dt : null));
                return await _api.GetAsync($"/api/purchases{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "purchase.get":
            {
                var id = RequireString(payload, "id");
                try
                {
                    return await _api.GetAsync($"/api/purchases/{Uri.EscapeDataString(id)}", includeBearer: true, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex) when (ex.Message == "RECEIPT_NOT_FOUND")
                {
                    return new { receipt = (object?)null };
                }
            }

            case "purchase.saveDraft":
            {
                var draftEl = payload.TryGetProperty("draft", out var nested) && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : payload;
                if (TryGetString(draftEl, "id", out var existingId) && !string.IsNullOrWhiteSpace(existingId))
                {
                    return await _api.PutAsync(
                        $"/api/purchases/drafts/{Uri.EscapeDataString(existingId.Trim())}",
                        draftEl,
                        includeBearer: true,
                        ct).ConfigureAwait(false);
                }
                return await _api.PostAsync("/api/purchases/drafts", draftEl, includeBearer: true, ct).ConfigureAwait(false);
            }

            case "purchase.cancelDraft":
            {
                var id = RequireString(payload, "id");
                object body = TryGetLong(payload, "expectedVersion", out var ver) ? new { expectedVersion = ver } : new { };
                return await _api.PostAsync(
                    $"/api/purchases/drafts/{Uri.EscapeDataString(id)}/cancel",
                    body,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "purchase.confirm":
            {
                var id = RequireString(payload, "id");
                object body = TryGetLong(payload, "expectedVersion", out var ver) ? new { expectedVersion = ver } : new { };
                return await _api.PostAsync(
                    $"/api/purchases/{Uri.EscapeDataString(id)}/confirm",
                    body,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "purchase.getReturnContext":
            {
                var id = RequireString(payload, "id");
                return await _api.GetAsync(
                    $"/api/purchases/{Uri.EscapeDataString(id)}/return-context",
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "purchase.postReturn":
                return await _api.PostAsync(
                    "/api/purchases/returns",
                    payload,
                    includeBearer: true,
                    ct).ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchInventoryAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "inventory.listOpeningMovements":
            {
                var q = BuildQuery(
                    ("productId", TryGetString(payload, "productId", out var pid) ? pid : null),
                    ("limit", TryGetInt(payload, "limit", out var lim) ? lim.ToString() : null));
                return await _api.GetAsync($"/api/inventory/opening-movements{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "inventory.postOpeningStock":
                return await _api.PostAsync("/api/inventory/opening-stock", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "inventory.listBalances":
            {
                var includeZero = payload.TryGetProperty("includeZero", out var iz) && iz.ValueKind == JsonValueKind.True;
                var q = BuildQuery(
                    ("productId", TryGetString(payload, "productId", out var pid) ? pid : null),
                    ("includeZero", includeZero ? "true" : null));
                return await _api.GetAsync($"/api/inventory/balances{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "inventory.listMovements":
            {
                var q = BuildQuery(
                    ("productId", TryGetString(payload, "productId", out var pid) ? pid : null),
                    ("limit", TryGetInt(payload, "limit", out var lim) ? lim.ToString() : null),
                    ("type", TryGetString(payload, "type", out var t) ? t : null));
                return await _api.GetAsync($"/api/inventory/movements{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "inventory.postAdjustment":
                return await _api.PostAsync("/api/inventory/adjustments", payload, includeBearer: true, ct).ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchPosAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "pos.checkout":
                return await _api.PostAsync("/api/pos/checkout", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "pos.listSales":
            {
                var q = BuildQuery(
                    ("search", TryGetString(payload, "search", out var srch) ? srch : null),
                    ("limit", TryGetInt(payload, "limit", out var lim) ? lim.ToString() : null),
                    ("businessDate", TryGetString(payload, "businessDate", out var bd) ? bd : null),
                    ("paymentMethod", TryGetString(payload, "paymentMethod", out var pm) ? pm : null));
                return await _api.GetAsync($"/api/pos/sales{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "pos.getSale":
            {
                var id = RequireString(payload, "id");
                try
                {
                    return await _api.GetAsync($"/api/pos/sales/{Uri.EscapeDataString(id)}", includeBearer: true, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex) when (ex.Message == "SALE_NOT_FOUND")
                {
                    return new { context = (object?)null };
                }
            }

            case "pos.postReturn":
                return await _api.PostAsync("/api/pos/returns", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "pos.holdBill":
            {
                var hbEl = payload.TryGetProperty("heldBill", out var nested) && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : payload;
                if (TryGetString(hbEl, "id", out var existingId) && !string.IsNullOrWhiteSpace(existingId))
                {
                    return await _api.PutAsync(
                        $"/api/pos/held-bills/{Uri.EscapeDataString(existingId.Trim())}",
                        payload,
                        includeBearer: true,
                        ct).ConfigureAwait(false);
                }
                return await _api.PostAsync("/api/pos/held-bills", payload, includeBearer: true, ct).ConfigureAwait(false);
            }

            case "pos.listHeldBills":
            {
                var q = BuildQuery(
                    ("search", TryGetString(payload, "search", out var srch) ? srch : null),
                    ("limit", TryGetInt(payload, "limit", out var lim) ? lim.ToString() : null));
                return await _api.GetAsync($"/api/pos/held-bills{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "pos.getHeldBill":
            {
                var id = RequireString(payload, "id");
                try
                {
                    return await _api.GetAsync($"/api/pos/held-bills/{Uri.EscapeDataString(id)}", includeBearer: true, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex) when (ex.Message == "HELD_BILL_NOT_FOUND")
                {
                    return new { heldBill = (object?)null };
                }
            }

            case "pos.discardHeldBill":
            {
                var id = RequireString(payload, "id");
                object body = TryGetLong(payload, "expectedVersion", out var ver) ? new { expectedVersion = ver } : new { };
                return await _api.PostAsync(
                    $"/api/pos/held-bills/{Uri.EscapeDataString(id)}/discard",
                    body,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "pos.getActiveShift":
                return await _api.GetAsync("/api/pos/shifts/active", includeBearer: true, ct).ConfigureAwait(false);

            case "pos.listShifts":
            {
                var q = BuildQuery(
                    ("limit", TryGetInt(payload, "limit", out var lim) ? lim.ToString() : null),
                    ("terminalId", TryGetString(payload, "terminalId", out var tid) ? tid : null));
                return await _api.GetAsync($"/api/pos/shifts{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            case "pos.getShift":
            {
                var id = RequireString(payload, "id");
                try
                {
                    return await _api.GetAsync($"/api/pos/shifts/{Uri.EscapeDataString(id)}", includeBearer: true, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex) when (ex.Message == "SHIFT_NOT_FOUND")
                {
                    return new { shift = (object?)null };
                }
            }

            case "pos.openShift":
                return await _api.PostAsync("/api/pos/shifts/open", payload, includeBearer: true, ct).ConfigureAwait(false);

            case "pos.recordCashMovement":
            {
                var movEl = payload.TryGetProperty("movement", out var nested) && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : payload;
                var shiftId = RequireString(movEl, "shiftId");
                return await _api.PostAsync(
                    $"/api/pos/shifts/{Uri.EscapeDataString(shiftId)}/cash-movements",
                    payload,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            case "pos.closeShift":
            {
                var closeEl = payload.TryGetProperty("close", out var nested) && nested.ValueKind == JsonValueKind.Object
                    ? nested
                    : payload;
                var shiftId = RequireString(closeEl, "shiftId");
                return await _api.PostAsync(
                    $"/api/pos/shifts/{Uri.EscapeDataString(shiftId)}/close",
                    payload,
                    includeBearer: true,
                    ct).ConfigureAwait(false);
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchDashboardAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "dashboard.get":
                return await _api.GetAsync("/api/dashboard", includeBearer: true, ct).ConfigureAwait(false);

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private async Task<object> DispatchReportsAsync(string type, JsonElement payload, CancellationToken ct)
    {
        switch (type)
        {
            case "reports.get":
            {
                var includeZero = payload.TryGetProperty("includeZeroStock", out var iz) &&
                                  iz.ValueKind == JsonValueKind.True;
                var q = BuildQuery(
                    ("type", TryGetString(payload, "type", out var reportType) ? reportType : null),
                    ("dateFrom", TryGetString(payload, "dateFrom", out var df) ? df : null),
                    ("dateTo", TryGetString(payload, "dateTo", out var dt) ? dt : null),
                    ("search", TryGetString(payload, "search", out var search) ? search : null),
                    ("paymentMethod", TryGetString(payload, "paymentMethod", out var pm) ? pm : null),
                    ("status", TryGetString(payload, "status", out var status) ? status : null),
                    ("source", TryGetString(payload, "source", out var source) ? source : null),
                    ("category", TryGetString(payload, "category", out var category) ? category : null),
                    ("includeZeroStock", includeZero ? "true" : null));
                return await _api.GetAsync($"/api/reports{q}", includeBearer: true, ct).ConfigureAwait(false);
            }

            default:
                throw new InvalidOperationException($"Unknown method {type}");
        }
    }

    private static string RequireString(JsonElement obj, string propName)
    {
        if (TryGetString(obj, propName, out var val) && !string.IsNullOrWhiteSpace(val))
            return val.Trim();
        throw new InvalidOperationException($"INVALID_INPUT:Missing required field '{propName}'.");
    }

    private static bool TryGetString(JsonElement obj, string propName, out string? value)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var el) &&
            el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString();
            return true;
        }
        value = null;
        return false;
    }

    private static bool TryGetInt(JsonElement obj, string propName, out int value)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var el) &&
            el.ValueKind == JsonValueKind.Number &&
            el.TryGetInt32(out value))
        {
            return true;
        }
        value = 0;
        return false;
    }

    private static bool TryGetLong(JsonElement obj, string propName, out long value)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var el) &&
            el.ValueKind == JsonValueKind.Number &&
            el.TryGetInt64(out value))
        {
            return true;
        }
        value = 0;
        return false;
    }

    private static string BuildQuery(params (string Key, string? Value)[] items)
    {
        var sb = new StringBuilder();
        foreach (var (k, v) in items)
        {
            if (string.IsNullOrWhiteSpace(v))
                continue;
            sb.Append(sb.Length == 0 ? '?' : '&');
            sb.Append(Uri.EscapeDataString(k));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(v.Trim()));
        }
        return sb.ToString();
    }
}
