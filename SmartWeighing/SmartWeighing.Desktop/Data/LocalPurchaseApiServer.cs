using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmartWeighing.Desktop.Data;

internal sealed record LocalApiRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Query,
    string? Host,
    string? Origin,
    string? ContentType,
    string Body);

internal sealed record LocalApiResponse(
    int StatusCode,
    string Body,
    IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// Loopback-only HTTP API hosted by the WPF desktop application so the
/// standalone localhost dev frontend can share the desktop SQLite database.
/// </summary>
public sealed class LocalPurchaseApiServer : IDisposable
{
    public const int DefaultPort = 5174;
    private const int MaxRequestBodyBytes = 2 * 1024 * 1024;

    private static readonly string[] DefaultAllowedOrigins =
    [
        "http://localhost:5173",
        "http://127.0.0.1:5173",
        "http://[::1]:5173",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Func<IReadOnlyList<JsonObject>> _listProducts;
    private readonly Func<PurchaseStore> _getPurchases;
    private readonly Func<SaleStore>? _getSales;
    private readonly HashSet<string> _allowedOrigins;
    private readonly object _lifecycleLock = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public LocalPurchaseApiServer(
        Func<IReadOnlyList<JsonObject>> listProducts,
        Func<PurchaseStore> getPurchases,
        int port = DefaultPort,
        IEnumerable<string>? allowedOrigins = null,
        Func<SaleStore>? getSales = null)
    {
        _listProducts = listProducts ?? throw new ArgumentNullException(nameof(listProducts));
        _getPurchases = getPurchases ?? throw new ArgumentNullException(nameof(getPurchases));
        _getSales = getSales;

        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");

        Port = port;
        BaseUrl = $"http://127.0.0.1:{Port}";

        _allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in allowedOrigins ?? DefaultAllowedOrigins)
        {
            var normalized = NormalizeOrigin(origin);
            if (normalized is not null) _allowedOrigins.Add(normalized);
        }
    }

    public int Port { get; }

    public string BaseUrl { get; }

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _listener is { IsListening: true };
            }
        }
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_listener is { IsListening: true }) return;

            var listener = new HttpListener();
            listener.Prefixes.Add($"{BaseUrl}/");

            try
            {
                listener.Start();
            }
            catch (Exception ex) when (ex is HttpListenerException or SocketException)
            {
                try { listener.Close(); } catch { /* ignore cleanup error */ }
                throw new InvalidOperationException(
                    $"Could not start local desktop API on {BaseUrl}/ (port {Port} may already be in use): {ex.Message}",
                    ex);
            }

            _listener = listener;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _listenTask = Task.Run(() => AcceptLoopAsync(listener, token), token);
        }
    }

    public void Stop()
    {
        HttpListener? listener;
        CancellationTokenSource? cts;
        Task? listenTask;

        lock (_lifecycleLock)
        {
            listener = _listener;
            cts = _cts;
            listenTask = _listenTask;
            _listener = null;
            _cts = null;
            _listenTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
        }

        if (listener is not null)
        {
            try { listener.Stop(); } catch { /* ignore */ }
            try { listener.Close(); } catch { /* ignore */ }
        }

        if (listenTask is not null)
        {
            try { listenTask.Wait(TimeSpan.FromSeconds(2)); } catch { /* expected on shutdown */ }
        }

        cts?.Dispose();
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    internal LocalApiResponse HandleRequest(LocalApiRequest req)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!IsAllowedHost(req.Host))
        {
            return JsonError(403, "FORBIDDEN_HOST:Request host is not permitted.", headers);
        }

        var normalizedOrigin = NormalizeOrigin(req.Origin);
        if (req.Origin is not null)
        {
            if (normalizedOrigin is null || !_allowedOrigins.Contains(normalizedOrigin))
            {
                return JsonError(403, "FORBIDDEN_ORIGIN:Origin is not allowed to access the local desktop API.", headers);
            }

            headers["Access-Control-Allow-Origin"] = normalizedOrigin;
            headers["Vary"] = "Origin";
            headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, OPTIONS";
            headers["Access-Control-Allow-Headers"] = "Content-Type";
        }

        if (string.Equals(req.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            if (normalizedOrigin is null)
            {
                return JsonError(403, "FORBIDDEN_ORIGIN:Origin header is required for preflight requests.", headers);
            }

            headers["Access-Control-Max-Age"] = "600";
            return new LocalApiResponse(204, string.Empty, headers);
        }

        if ((string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(req.Method, "PUT", StringComparison.OrdinalIgnoreCase)) &&
            !IsJsonContentType(req.ContentType))
        {
            return JsonError(415, "UNSUPPORTED_MEDIA_TYPE:Content-Type must be application/json.", headers);
        }

        var path = NormalizePath(req.Path);
        try
        {
            return RouteRequest(req.Method.ToUpperInvariant(), path, req.Query, req.Body, headers);
        }
        catch (OverflowException)
        {
            return JsonError(400, "INVALID_NUMERIC_RANGE:Quantity or unit cost exceeds allowed numeric range.", headers);
        }
        catch (InvalidOperationException ex)
        {
            var status = MapDomainErrorStatus(ex.Message);
            return JsonError(status, ex.Message, headers);
        }
        catch (JsonException ex)
        {
            return JsonError(400, $"INVALID_JSON:{ex.Message}", headers);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] Local API error on {req.Method} {path}: {ex}");
            return JsonError(500, "INTERNAL_ERROR:Unexpected desktop API failure.", headers);
        }
    }

    private LocalApiResponse RouteRequest(
        string method,
        string path,
        IReadOnlyDictionary<string, string> query,
        string body,
        Dictionary<string, string> headers)
    {
        if (path == "/api/health")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return JsonOk(200, new { ok = true, mode = "desktop-sqlite" }, headers);
        }

        if (path == "/api/products")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            query.TryGetValue("status", out var statusFilter);
            var products = ReadPurchaseProducts(statusFilter);
            return JsonOk(200, new { products }, headers);
        }

        if (path == "/api/suppliers")
        {
            return method switch
            {
                "GET" => JsonOk(200, new
                {
                    suppliers = _getPurchases().ListSuppliers()
                        .Select(PurchaseBridgeMapper.ToSupplierDto)
                        .ToList(),
                }, headers),
                "POST" => SaveSupplier(body, headers),
                _ => MethodNotAllowed(headers),
            };
        }

        if (path == "/api/purchases")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            var filter = new PurchaseFilter(
                Search: query.TryGetValue("search", out var s) ? s : null,
                Status: query.TryGetValue("status", out var st) ? st : null,
                SupplierId: query.TryGetValue("supplierId", out var sup) ? sup : null,
                DateFrom: query.TryGetValue("dateFrom", out var df) ? df : null,
                DateTo: query.TryGetValue("dateTo", out var dt) ? dt : null);

            var receipts = _getPurchases().List(filter)
                .Select(PurchaseBridgeMapper.ToReceiptDto)
                .ToList();
            return JsonOk(200, new { receipts }, headers);
        }

        if (path == "/api/purchases/drafts")
        {
            if (method != "POST") return MethodNotAllowed(headers);
            var root = ParseJsonObject(body);
            var parsed = PurchaseBridgeMapper.ParseDraftInput(root);
            var saved = _getPurchases().SaveDraft(parsed with { Id = null });
            return JsonOk(201, new { receipt = PurchaseBridgeMapper.ToReceiptDto(saved) }, headers);
        }

        const string draftPrefix = "/api/purchases/drafts/";
        if (path.StartsWith(draftPrefix, StringComparison.Ordinal))
        {
            var rest = path[draftPrefix.Length..];
            if (rest.EndsWith("/cancel", StringComparison.Ordinal))
            {
                var id = Uri.UnescapeDataString(rest[..^"/cancel".Length]);
                if (string.IsNullOrWhiteSpace(id) || id.Contains('/'))
                    return JsonError(404, "RECEIPT_NOT_FOUND", headers);
                if (method != "POST") return MethodNotAllowed(headers);

                var cancelled = _getPurchases().CancelDraft(id);
                return JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(cancelled) }, headers);
            }

            var draftId = Uri.UnescapeDataString(rest);
            if (string.IsNullOrWhiteSpace(draftId) || draftId.Contains('/'))
                return JsonError(404, "NOT_FOUND", headers);
            if (method != "PUT") return MethodNotAllowed(headers);

            var root = ParseJsonObject(body);
            var parsed = PurchaseBridgeMapper.ParseDraftInput(root);
            if (!string.IsNullOrWhiteSpace(parsed.Id) &&
                !string.Equals(parsed.Id.Trim(), draftId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("INVALID_ID:Draft ID in body does not match URL.");
            }

            var saved = _getPurchases().SaveDraft(parsed with { Id = draftId });
            return JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(saved) }, headers);
        }

        const string purchasePrefix = "/api/purchases/";
        if (path.StartsWith(purchasePrefix, StringComparison.Ordinal))
        {
            var rest = path[purchasePrefix.Length..];
            if (rest.EndsWith("/confirm", StringComparison.Ordinal))
            {
                var confirmId = Uri.UnescapeDataString(rest[..^"/confirm".Length]);
                if (string.IsNullOrWhiteSpace(confirmId) || confirmId.Contains('/'))
                    return JsonError(404, "RECEIPT_NOT_FOUND", headers);
                if (method != "POST") return MethodNotAllowed(headers);

                var confirmed = _getPurchases().Confirm(confirmId);
                return JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(confirmed) }, headers);
            }

            var id = Uri.UnescapeDataString(rest);
            if (string.IsNullOrWhiteSpace(id) || id.Contains('/'))
                return JsonError(404, "NOT_FOUND", headers);
            if (method != "GET") return MethodNotAllowed(headers);

            var rec = _getPurchases().Get(id);
            if (rec is null)
                return JsonError(404, "RECEIPT_NOT_FOUND", headers);

            return JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(rec) }, headers);
        }

        if (path == "/api/inventory/opening-movements")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return ListOpeningMovements(query, headers);
        }

        if (path == "/api/inventory/opening-stock")
        {
            if (method != "POST") return MethodNotAllowed(headers);
            return PostOpeningStock(body, headers);
        }

        if (path == "/api/inventory/balances")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return ListInventoryBalances(query, headers);
        }

        if (path == "/api/inventory/movements")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return ListInventoryMovements(query, headers);
        }

        if (path == "/api/inventory/adjustments")
        {
            if (method != "POST") return MethodNotAllowed(headers);
            return PostInventoryAdjustment(body, headers);
        }

        if (path == "/api/pos/checkout")
        {
            if (method != "POST") return MethodNotAllowed(headers);
            return PostPosCheckout(body, headers);
        }

        if (path == "/api/pos/sales")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return ListPosSales(query, headers);
        }

        const string posSalePrefix = "/api/pos/sales/";
        if (path.StartsWith(posSalePrefix, StringComparison.Ordinal))
        {
            var saleKey = Uri.UnescapeDataString(path[posSalePrefix.Length..]);
            if (string.IsNullOrWhiteSpace(saleKey) || saleKey.Contains('/'))
                return JsonError(404, "SALE_NOT_FOUND", headers);
            if (method != "GET") return MethodNotAllowed(headers);
            return GetPosSale(saleKey, headers);
        }

        if (path == "/api/pos/returns")
        {
            if (method != "POST") return MethodNotAllowed(headers);
            return PostPosReturn(body, headers);
        }

        if (path == "/api/pos/held-bills")
        {
            return method switch
            {
                "GET" => ListPosHeldBills(query, headers),
                "POST" => SavePosHeldBill(body, null, headers),
                _ => MethodNotAllowed(headers),
            };
        }

        const string heldPrefix = "/api/pos/held-bills/";
        if (path.StartsWith(heldPrefix, StringComparison.Ordinal))
        {
            var rest = path[heldPrefix.Length..];
            if (rest.EndsWith("/discard", StringComparison.Ordinal))
            {
                var idPart = Uri.UnescapeDataString(rest[..^"/discard".Length]);
                if (string.IsNullOrWhiteSpace(idPart) || idPart.Contains('/'))
                    return JsonError(404, "HELD_BILL_NOT_FOUND", headers);
                if (method != "POST") return MethodNotAllowed(headers);
                return DiscardPosHeldBill(idPart, body, headers);
            }

            var billKey = Uri.UnescapeDataString(rest);
            if (string.IsNullOrWhiteSpace(billKey) || billKey.Contains('/'))
                return JsonError(404, "HELD_BILL_NOT_FOUND", headers);
            return method switch
            {
                "GET" => GetPosHeldBill(billKey, headers),
                "PUT" => SavePosHeldBill(body, billKey, headers),
                _ => MethodNotAllowed(headers),
            };
        }

        if (path == "/api/pos/shifts")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return ListPosShifts(query, headers);
        }

        if (path == "/api/pos/shifts/active")
        {
            if (method != "GET") return MethodNotAllowed(headers);
            return GetPosActiveShift(headers);
        }

        if (path == "/api/pos/shifts/open")
        {
            if (method != "POST") return MethodNotAllowed(headers);
            return OpenPosShift(body, headers);
        }

        const string shiftPrefix = "/api/pos/shifts/";
        if (path.StartsWith(shiftPrefix, StringComparison.Ordinal))
        {
            var rest = path[shiftPrefix.Length..];
            if (rest.EndsWith("/cash-movements", StringComparison.Ordinal))
            {
                var idPart = Uri.UnescapeDataString(rest[..^"/cash-movements".Length]);
                if (string.IsNullOrWhiteSpace(idPart) || idPart.Contains('/'))
                    return JsonError(404, "SHIFT_NOT_FOUND", headers);
                if (method != "POST") return MethodNotAllowed(headers);
                return PostPosCashMovement(idPart, body, headers);
            }

            if (rest.EndsWith("/close", StringComparison.Ordinal))
            {
                var idPart = Uri.UnescapeDataString(rest[..^"/close".Length]);
                if (string.IsNullOrWhiteSpace(idPart) || idPart.Contains('/'))
                    return JsonError(404, "SHIFT_NOT_FOUND", headers);
                if (method != "POST") return MethodNotAllowed(headers);
                return ClosePosShift(idPart, body, headers);
            }

            var shiftKey = Uri.UnescapeDataString(rest);
            if (string.IsNullOrWhiteSpace(shiftKey) || shiftKey.Contains('/'))
                return JsonError(404, "SHIFT_NOT_FOUND", headers);
            if (method != "GET") return MethodNotAllowed(headers);
            return GetPosShift(shiftKey, headers);
        }

        return JsonError(404, "NOT_FOUND", headers);
    }

    private LocalApiResponse ListPosShifts(
        IReadOnlyDictionary<string, string> query,
        Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS shifts service is not configured.", headers);

        var limit = 50;
        if (query.TryGetValue("limit", out var rawLim) &&
            int.TryParse(rawLim, out var parsedLim) &&
            parsedLim is > 0 and <= 200)
        {
            limit = parsedLim;
        }

        var shifts = _getSales().ListShifts(limit)
            .Select(PosBridgeDispatcher.ToShiftDto)
            .ToList();
        return JsonOk(200, new { shifts }, headers);
    }

    private LocalApiResponse GetPosActiveShift(Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS shifts service is not configured.", headers);

        var active = _getSales().GetActiveShift();
        return JsonOk(200, new { shift = active is null ? null : PosBridgeDispatcher.ToShiftDto(active) }, headers);
    }

    private LocalApiResponse GetPosShift(string shiftIdOrNumber, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS shifts service is not configured.", headers);

        var shift = _getSales().GetShift(shiftIdOrNumber);
        if (shift is null)
            return JsonError(404, "SHIFT_NOT_FOUND", headers);

        return JsonOk(200, new { shift = PosBridgeDispatcher.ToShiftDto(shift) }, headers);
    }

    private LocalApiResponse OpenPosShift(string body, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS shifts service is not configured.", headers);

        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("shift", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParseOpenShiftInput(inputEl);
        var result = _getSales().OpenShift(parsed);
        return JsonOk(result.AlreadyCommitted ? 200 : 201, PosBridgeDispatcher.ToShiftResultDto(result), headers);
    }

    private LocalApiResponse PostPosCashMovement(string shiftId, string body, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS shifts service is not configured.", headers);

        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("movement", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParseCashMovementInput(inputEl, shiftId);
        var result = _getSales().RecordCashMovement(parsed);
        return JsonOk(result.AlreadyCommitted ? 200 : 201, PosBridgeDispatcher.ToCashMovementResultDto(result), headers);
    }

    private LocalApiResponse ClosePosShift(string shiftId, string body, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS shifts service is not configured.", headers);

        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("close", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParseCloseShiftInput(inputEl, shiftId);
        var result = _getSales().CloseShift(parsed);
        return JsonOk(200, PosBridgeDispatcher.ToShiftResultDto(result), headers);
    }

    private LocalApiResponse ListPosHeldBills(
        IReadOnlyDictionary<string, string> query,
        Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS held bills service is not configured.", headers);

        query.TryGetValue("search", out var search);
        var limit = 50;
        if (query.TryGetValue("limit", out var rawLim) &&
            int.TryParse(rawLim, out var parsedLim) &&
            parsedLim is > 0 and <= 200)
        {
            limit = parsedLim;
        }

        var heldBills = _getSales().ListHeldBills(search, limit)
            .Select(PosBridgeDispatcher.ToHeldBillDto)
            .ToList();
        return JsonOk(200, new { heldBills }, headers);
    }

    private LocalApiResponse GetPosHeldBill(string heldBillIdOrNumber, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS held bills service is not configured.", headers);

        var bill = _getSales().GetHeldBill(heldBillIdOrNumber);
        if (bill is null)
            return JsonError(404, "HELD_BILL_NOT_FOUND", headers);

        return JsonOk(200, new { heldBill = PosBridgeDispatcher.ToHeldBillDto(bill) }, headers);
    }

    private LocalApiResponse SavePosHeldBill(
        string body,
        string? routeIdOverride,
        Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS held bills service is not configured.", headers);

        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("heldBill", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParseHoldBillInput(inputEl, routeIdOverride);
        var result = _getSales().HoldBill(parsed);
        var status = result.AlreadyCommitted || routeIdOverride is not null ? 200 : 201;
        return JsonOk(status, PosBridgeDispatcher.ToHoldBillResultDto(result), headers);
    }

    private LocalApiResponse DiscardPosHeldBill(
        string heldBillId,
        string body,
        Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS held bills service is not configured.", headers);

        long? expectedVersion = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            var root = ParseJsonObject(body);
            if (root.TryGetProperty("expectedVersion", out var vEl) &&
                vEl.ValueKind != JsonValueKind.Null &&
                vEl.ValueKind != JsonValueKind.Undefined)
            {
                if (vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetInt64(out var parsedVer) || parsedVer < 1)
                    throw new InvalidOperationException("CONFLICT_VERSION:Expected version must be a positive integer");
                expectedVersion = parsedVer;
            }
        }

        var discarded = _getSales().DiscardHeldBill(heldBillId, expectedVersion);
        return JsonOk(200, new { heldBill = PosBridgeDispatcher.ToHeldBillDto(discarded) }, headers);
    }

    private LocalApiResponse ListPosSales(
        IReadOnlyDictionary<string, string> query,
        Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS sales service is not configured.", headers);

        query.TryGetValue("search", out var search);
        query.TryGetValue("businessDate", out var businessDate);
        query.TryGetValue("paymentMethod", out var paymentMethod);
        var limit = 50;
        if (query.TryGetValue("limit", out var rawLim) &&
            int.TryParse(rawLim, out var parsedLim) &&
            parsedLim is > 0 and <= 200)
        {
            limit = parsedLim;
        }

        var sales = _getSales().ListSales(search, limit, businessDate, paymentMethod)
            .Select(PosBridgeDispatcher.ToSaleSummaryDto)
            .ToList();
        return JsonOk(200, new { sales }, headers);
    }

    private LocalApiResponse GetPosSale(string saleIdOrInvoice, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS sales service is not configured.", headers);

        var context = _getSales().GetSaleReturnContext(saleIdOrInvoice);
        if (context is null)
            return JsonError(404, "SALE_NOT_FOUND", headers);

        return JsonOk(200, new { context = PosBridgeDispatcher.ToReturnContextDto(context) }, headers);
    }

    private LocalApiResponse PostPosReturn(string body, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS returns service is not configured.", headers);

        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("saleReturn", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParsePostSaleReturnInput(inputEl);
        var sales = _getSales();
        var result = sales.PostReturn(parsed);
        var freshContext = sales.GetSaleReturnContext(result.ReturnRecord.SaleId)!;

        var affectedIds = result.ReturnRecord.Lines
            .Where(l => l.Condition == "resellable")
            .Select(l => l.ProductId)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        var productsById = _listProducts()
            .Where(p => p["id"]?.GetValue<string>() is { Length: > 0 } pid && affectedIds.Contains(pid))
            .ToDictionary(p => p["id"]!.GetValue<string>(), StringComparer.Ordinal);

        var updatedStocks = affectedIds.Select(pid =>
        {
            productsById.TryGetValue(pid, out var prod);
            return (object)new
            {
                productId = pid,
                currentStock = ReadDecimal(prod?["currentStock"]),
                sellableStock = ReadDecimal(prod?["sellableStock"]),
                expiredStock = ReadDecimal(prod?["expiredStock"]),
            };
        }).ToList();

        return JsonOk(
            result.AlreadyCommitted ? 200 : 201,
            PosBridgeDispatcher.ToPostReturnDto(result, freshContext, updatedStocks),
            headers);
    }

    private LocalApiResponse PostPosCheckout(string body, Dictionary<string, string> headers)
    {
        if (_getSales is null)
            return JsonError(503, "POS_UNAVAILABLE:POS checkout service is not configured.", headers);

        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("checkout", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParseFinalizeSaleInput(inputEl);
        var result = _getSales().FinalizeSale(parsed);

        var affectedIds = result.Sale.Lines
            .Select(l => l.ProductId)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        var productsById = _listProducts()
            .Where(p => p["id"]?.GetValue<string>() is { Length: > 0 } pid && affectedIds.Contains(pid))
            .ToDictionary(p => p["id"]!.GetValue<string>(), StringComparer.Ordinal);

        var updatedStocks = affectedIds.Select(pid =>
        {
            productsById.TryGetValue(pid, out var prod);
            return (object)new
            {
                productId = pid,
                currentStock = ReadDecimal(prod?["currentStock"]),
                sellableStock = ReadDecimal(prod?["sellableStock"]),
                expiredStock = ReadDecimal(prod?["expiredStock"]),
            };
        }).ToList();

        return JsonOk(
            result.AlreadyCommitted ? 200 : 201,
            PosBridgeDispatcher.ToCheckoutDto(result, updatedStocks),
            headers);
    }

    private LocalApiResponse ListOpeningMovements(
        IReadOnlyDictionary<string, string> query,
        Dictionary<string, string> headers)
    {
        var productId = query.TryGetValue("productId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid.Trim()
            : null;

        var limit = 50;
        if (query.TryGetValue("limit", out var rawLim) &&
            int.TryParse(rawLim, out var parsedLimit) &&
            parsedLimit is > 0 and <= 200)
        {
            limit = parsedLimit;
        }

        var movements = _getPurchases().ListMovements(productId: productId)
            .Where(m => string.Equals(m.MovementType, "opening", StringComparison.Ordinal))
            .Reverse()
            .Take(limit)
            .Select(PurchaseBridgeMapper.ToStockMovementDto)
            .ToList();

        return JsonOk(200, new { movements }, headers);
    }

    private LocalApiResponse PostOpeningStock(string body, Dictionary<string, string> headers)
    {
        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("openingStock", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var input = PurchaseBridgeMapper.ParseOpeningStockInput(inputEl);
        var purchases = _getPurchases();
        var result = purchases.PostOpeningStock(input);
        var (currentStock, sellableStock, expiredStock) = ReadProductStocksForApi(
            result.Movement.ProductId,
            purchases,
            (decimal)result.Balance.QuantityMicros / PurchaseStore.QtyMicrosPerUnit);

        return JsonOk(
            result.AlreadyPosted ? 200 : 201,
            PurchaseBridgeMapper.ToOpeningStockResultDto(
                result,
                currentStock,
                sellableStock,
                expiredStock),
            headers);
    }

    private LocalApiResponse ListInventoryBalances(
        IReadOnlyDictionary<string, string> query,
        Dictionary<string, string> headers)
    {
        var productId = query.TryGetValue("productId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid.Trim()
            : null;
        var includeZero = query.TryGetValue("includeZero", out var iz) &&
                          string.Equals(iz, "true", StringComparison.OrdinalIgnoreCase);

        var today = DateOnly.FromDateTime(DateTime.Now);
        var balances = _getPurchases().ListBalances(productId: productId)
            .Where(b => includeZero || b.QuantityMicros > 0)
            .Select(b => new
            {
                productId = b.ProductId,
                batchNumber = b.BatchNumber,
                expiryDate = b.ExpiryDate,
                quantity = (decimal)b.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
                avgUnitCost = (decimal)b.AvgUnitCostPaise / 100m,
                isExpired = !string.IsNullOrWhiteSpace(b.ExpiryDate) &&
                            (!DateOnly.TryParseExact(
                                 b.ExpiryDate.Trim(),
                                 "yyyy-MM-dd",
                                 CultureInfo.InvariantCulture,
                                 DateTimeStyles.None,
                                 out var exp) ||
                             exp < today),
                updatedAt = b.UpdatedAt,
            })
            .ToList();

        return JsonOk(200, new { balances }, headers);
    }

    private LocalApiResponse ListInventoryMovements(
        IReadOnlyDictionary<string, string> query,
        Dictionary<string, string> headers)
    {
        var productId = query.TryGetValue("productId", out var pid) && !string.IsNullOrWhiteSpace(pid)
            ? pid.Trim()
            : null;

        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (query.TryGetValue("type", out var rawType) && !string.IsNullOrWhiteSpace(rawType))
        {
            foreach (var part in rawType.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim();
                if (!string.IsNullOrEmpty(trimmed)) types.Add(trimmed);
            }
        }

        var limit = 50;
        if (query.TryGetValue("limit", out var rawLim) &&
            int.TryParse(rawLim, out var parsedLimit) &&
            parsedLimit is > 0 and <= 200)
        {
            limit = parsedLimit;
        }

        var movQuery = _getPurchases().ListMovements(productId: productId).AsEnumerable();
        if (types.Count > 0)
            movQuery = movQuery.Where(m => types.Contains(m.MovementType));

        var movements = movQuery
            .Reverse()
            .Take(limit)
            .Select(PurchaseBridgeMapper.ToStockMovementDto)
            .ToList();

        return JsonOk(200, new { movements }, headers);
    }

    private LocalApiResponse PostInventoryAdjustment(string body, Dictionary<string, string> headers)
    {
        var root = ParseJsonObject(body);
        var inputEl = root.TryGetProperty("adjustment", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var input = PurchaseBridgeMapper.ParseStockAdjustmentInput(inputEl);
        var purchases = _getPurchases();
        var result = purchases.PostStockAdjustment(input);
        var (currentStock, sellableStock, expiredStock) = ReadProductStocksForApi(
            result.Movement.ProductId,
            purchases,
            0m);

        return JsonOk(
            result.AlreadyPosted ? 200 : 201,
            PurchaseBridgeMapper.ToStockAdjustmentResultDto(
                result,
                currentStock,
                sellableStock,
                expiredStock),
            headers);
    }

    private (decimal CurrentStock, decimal SellableStock, decimal ExpiredStock) ReadProductStocksForApi(
        string productId,
        PurchaseStore purchases,
        decimal fallbackCurrent)
    {
        var prod = _listProducts()
            .FirstOrDefault(p => string.Equals(p["id"]?.GetValue<string>(), productId, StringComparison.Ordinal));
        if (prod is not null)
        {
            var curr = ReadDecimal(prod["currentStock"], fallbackCurrent);
            var sell = ReadDecimal(prod["sellableStock"], curr);
            var exp = ReadDecimal(prod["expiredStock"], 0m);
            return (curr, sell, exp);
        }

        var totalMicros = purchases.ListBalances(productId).Sum(b => b.QuantityMicros);
        var computed = (decimal)totalMicros / PurchaseStore.QtyMicrosPerUnit;
        return (computed, computed, 0m);
    }

    private LocalApiResponse SaveSupplier(string body, Dictionary<string, string> headers)
    {
        var root = ParseJsonObject(body);
        var input = PurchaseBridgeMapper.ParseSupplierInput(root);
        var saved = _getPurchases().SaveSupplier(input);
        return JsonOk(200, new { supplier = PurchaseBridgeMapper.ToSupplierDto(saved) }, headers);
    }

    private List<object> ReadPurchaseProducts(string? statusFilter)
    {
        var rawProducts = _listProducts();
        var list = new List<object>(rawProducts.Count);
        foreach (var obj in rawProducts)
        {

            var isActive = ReadBool(obj["isActive"], fallback: true);
            if (string.Equals(statusFilter, "active", StringComparison.OrdinalIgnoreCase) && !isActive)
                continue;
            if (string.Equals(statusFilter, "inactive", StringComparison.OrdinalIgnoreCase) && isActive)
                continue;

            var id = obj["id"]?.GetValue<string>() ?? string.Empty;
            var nameEn = obj["nameEn"]?.GetValue<string>() ?? string.Empty;
            var shortLabel = obj["shortLabel"]?.GetValue<string>() ?? string.Empty;
            var category = obj["category"]?.GetValue<string>() ?? string.Empty;
            var sku = obj["sku"]?.GetValue<string>() ?? string.Empty;
            var plu = obj["plu"]?.GetValue<string>() ?? string.Empty;
            var sellMode = obj["sellMode"]?.GetValue<string>() ?? "weight";
            var unit = obj["unit"]?.GetValue<string>() ?? "kg";
            var pricingBaseQty = ReadDecimal(obj["pricingBaseQty"], fallback: 1m);
            var prepackWeight = ReadNullableDecimal(obj["prepackWeight"]);
            var prepackUnit = obj["prepackUnit"]?.GetValue<string>();
            var pricePerPack = ReadNullableDecimal(obj["pricePerPack"]);
            var barcodes = obj["barcodes"]?.DeepClone() as JsonArray ?? new JsonArray();
            var sellingPrice = ReadDecimal(obj["sellingPrice"]);
            var purchaseCost = ReadDecimal(obj["purchaseCost"]);
            var currentStock = ReadDecimal(obj["currentStock"]);
            var sellableStock = ReadDecimal(obj["sellableStock"], fallback: currentStock);
            var expiredStock = ReadDecimal(obj["expiredStock"]);
            var batchTracking = ReadBool(obj["batchTracking"]);
            var expiryTracking = ReadBool(obj["expiryTracking"]);

            if (string.IsNullOrWhiteSpace(id)) continue;

            list.Add(new
            {
                id,
                nameEn,
                shortLabel,
                category,
                sku,
                plu,
                sellMode,
                unit,
                pricingBaseQty,
                prepackWeight,
                prepackUnit,
                pricePerPack,
                barcodes,
                sellingPrice,
                purchaseCost,
                currentStock,
                sellableStock,
                expiredStock,
                batchTracking,
                expiryTracking,
                isActive,
            });
        }
        return list;
    }

    private static decimal? ReadNullableDecimal(JsonNode? node)
    {
        if (node is null) return null;
        return node is JsonValue v &&
               (v.TryGetValue<decimal>(out _) || v.TryGetValue<double>(out _) || v.TryGetValue<long>(out _))
            ? ReadDecimal(node)
            : null;
    }

    private static decimal ReadDecimal(JsonNode? node, decimal fallback = 0m)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<decimal>(out var d)) return d;
            if (v.TryGetValue<double>(out var dbl)) return Convert.ToDecimal(dbl);
            if (v.TryGetValue<long>(out var l)) return l;
        }
        return fallback;
    }

    private static bool ReadBool(JsonNode? node, bool fallback = false)
    {
        if (node is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        return fallback;
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[POS] Local API accept error: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => ProcessContextAsync(context), CancellationToken.None);
        }
    }

    private async Task ProcessContextAsync(HttpListenerContext context)
    {
        LocalApiResponse response;
        try
        {
            var request = context.Request;
            if (request.ContentLength64 > MaxRequestBodyBytes)
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var normalizedOrigin = NormalizeOrigin(request.Headers["Origin"]);
                if (normalizedOrigin is not null && _allowedOrigins.Contains(normalizedOrigin))
                {
                    headers["Access-Control-Allow-Origin"] = normalizedOrigin;
                    headers["Vary"] = "Origin";
                }
                response = JsonError(413, "PAYLOAD_TOO_LARGE:Request body exceeds size limit.", headers);
            }
            else
            {
                var body = await ReadBodyAsync(request.InputStream, MaxRequestBodyBytes).ConfigureAwait(false);
                var query = ParseQueryString(request.Url?.Query);
                var apiReq = new LocalApiRequest(
                    Method: request.HttpMethod ?? "GET",
                    Path: request.Url?.AbsolutePath ?? "/",
                    Query: query,
                    Host: request.Headers["Host"],
                    Origin: request.Headers["Origin"],
                    ContentType: request.ContentType,
                    Body: body);

                response = HandleRequest(apiReq);
            }
        }
        catch (PayloadTooLargeException)
        {
            response = JsonError(413, "PAYLOAD_TOO_LARGE:Request body exceeds size limit.", new Dictionary<string, string>());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] Local API request processing error: {ex.Message}");
            response = JsonError(500, "INTERNAL_ERROR:Failed to process request.", new Dictionary<string, string>());
        }

        try
        {
            var httpRes = context.Response;
            httpRes.StatusCode = response.StatusCode;
            foreach (var (key, value) in response.Headers)
            {
                httpRes.Headers[key] = value;
            }

            if (response.StatusCode == 204 || string.IsNullOrEmpty(response.Body))
            {
                httpRes.ContentLength64 = 0;
                httpRes.Close();
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(response.Body);
            httpRes.ContentType = "application/json; charset=utf-8";
            httpRes.ContentLength64 = bytes.Length;
            await httpRes.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            httpRes.Close();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] Local API response write error: {ex.Message}");
            try { context.Response.Abort(); } catch { /* ignore */ }
        }
    }

    private static async Task<string> ReadBodyAsync(Stream stream, int maxBytes)
    {
        if (stream == Stream.Null) return string.Empty;
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes) throw new PayloadTooLargeException();
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private sealed class PayloadTooLargeException : Exception;

    private bool IsAllowedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var trimmed = host.Trim();
        return string.Equals(trimmed, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, $"localhost:{Port}", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        return origin.Trim().TrimEnd('/');
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return false;
        var mediaType = contentType.Split(';', 2)[0].Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        var normalized = path.Trim();
        return normalized.Length > 1 ? normalized.TrimEnd('/') : normalized;
    }

    private static Dictionary<string, string> ParseQueryString(string? rawQuery)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawQuery)) return result;

        var query = rawQuery.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length > 1
                ? Uri.UnescapeDataString(parts[1].Replace('+', ' '))
                : string.Empty;
            if (!string.IsNullOrEmpty(key)) result[key] = value;
        }
        return result;
    }

    private static JsonElement ParseJsonObject(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new JsonException("Request body cannot be empty.");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Expected a JSON object.");

        return doc.RootElement.Clone();
    }

    private static int MapDomainErrorStatus(string message)
    {
        if (message == "RECEIPT_NOT_FOUND" ||
            message == "SALE_NOT_FOUND" ||
            message == "HELD_BILL_NOT_FOUND" ||
            message == "SHIFT_NOT_FOUND")
            return 404;
        if (message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal) ||
            message.StartsWith("CONFLICT_REQUEST_ID:", StringComparison.Ordinal) ||
            message.StartsWith("CONFLICT_VERSION:", StringComparison.Ordinal) ||
            message.StartsWith("HELD_BILL_NOT_ACTIVE:", StringComparison.Ordinal) ||
            message.StartsWith("SHIFT_ALREADY_OPEN:", StringComparison.Ordinal) ||
            message.StartsWith("SHIFT_ALREADY_CLOSED:", StringComparison.Ordinal) ||
            message.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal) ||
            message.StartsWith("PRODUCT_INACTIVE:", StringComparison.Ordinal) ||
            message.StartsWith("OVER_RETURN:", StringComparison.Ordinal) ||
            message == "DUPLICATE_SUPPLIER_CODE")
        {
            return 409;
        }
        return 400;
    }

    private static LocalApiResponse MethodNotAllowed(Dictionary<string, string> headers) =>
        JsonError(405, "METHOD_NOT_ALLOWED", headers);

    private static LocalApiResponse JsonOk(int statusCode, object payload, Dictionary<string, string> headers) =>
        new(statusCode, JsonSerializer.Serialize(payload, JsonOptions), headers);

    private static LocalApiResponse JsonError(int statusCode, string error, Dictionary<string, string> headers) =>
        new(statusCode, JsonSerializer.Serialize(new { ok = false, error }, JsonOptions), headers);
}
