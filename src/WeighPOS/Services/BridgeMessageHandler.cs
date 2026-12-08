using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;
using WeighPOS.Data;
using WeighPOS.Services;

namespace WeighPOS.Services;

/// <summary>
/// Bridges WebView2 messages from the React frontend to the .NET ProductService.
/// React sends:  { type, payload: { requestId, ... } }
/// .NET replies: { type: "bridge.result", payload: { requestId, ok, data } } or { error }
/// </summary>
public class BridgeMessageHandler
{
    private readonly CoreWebView2 _webview;
    private readonly ProductService _productService;
    private static readonly JsonSerializerOptions _inOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
    private static readonly JsonSerializerOptions _outOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    public BridgeMessageHandler(CoreWebView2 webview, ProductService productService)
    {
        _webview = webview;
        _productService = productService;

        _webview.WebMessageReceived += OnWebMessageReceived;
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var message = e.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(message)) return;

            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;

            if (!root.TryGetProperty("type", out var typeEl)) return;
            var type = typeEl.GetString() ?? string.Empty;

            if (!root.TryGetProperty("payload", out var payloadEl)) return;

            string? requestId = null;
            if (payloadEl.TryGetProperty("requestId", out var ridEl))
                requestId = ridEl.ValueKind == JsonValueKind.String ? ridEl.GetString() : null;

            var response = await HandleRequest(type, payloadEl);

            var reply = new
            {
                type = "bridge.result",
                payload = new Dictionary<string, object?>
                {
                    ["requestId"] = requestId,
                    ["ok"] = response.ok,
                    ["data"] = response.data,
                    ["error"] = response.error
                }
            };

            var json = JsonSerializer.Serialize(reply, _outOptions);
            _webview.PostWebMessageAsString(json);
        }
        catch (Exception ex)
        {
            // Never crash the UI thread on a bad message.
            try
            {
                var reply = new
                {
                    type = "bridge.result",
                    payload = new Dictionary<string, object?>
                    {
                        ["requestId"] = (string?)null,
                        ["ok"] = false,
                        ["data"] = (object?)null,
                        ["error"] = ex.Message
                    }
                };
                _webview.PostWebMessageAsString(JsonSerializer.Serialize(reply, _outOptions));
            }
            catch { /* best effort */ }
        }
    }

    private async Task<(bool ok, object? data, string? error)> HandleRequest(string type, JsonElement payload)
    {
        try
        {
            switch (type)
            {
                case "product.list":
                    var list = _productService.ListAll();
                    return (true, list, null);

                case "product.save":
                    if (!payload.TryGetProperty("product", out var productEl))
                        return (false, null, "Missing 'product' in payload");
                    var saved = _productService.Save(JsonSerializer.Deserialize<Dictionary<string, object?>>(productEl.GetRawText(), _inOptions)!);
                    return (true, saved, null);

                case "product.delete":
                    if (!payload.TryGetProperty("id", out var idEl))
                        return (false, null, "Missing 'id' in payload");
                    var id = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : idEl.GetRawText();
                    var deleted = _productService.Delete(id?.Trim('"') ?? string.Empty);
                    return (true, deleted, null);

                case "product.nextCodes":
                    if (!payload.TryGetProperty("category", out var catEl))
                        return (false, null, "Missing 'category' in payload");
                    var category = catEl.ValueKind == JsonValueKind.String ? catEl.GetString() : string.Empty;
                    var codes = _productService.NextCodes(category ?? string.Empty);
                    return (true, codes, null);

                case "product.checkConflicts":
                    if (!payload.TryGetProperty("sku", out var skuEl)) return (false, null, "Missing 'sku'");
                    if (!payload.TryGetProperty("plu", out var pluEl)) return (false, null, "Missing 'plu'");
                    if (!payload.TryGetProperty("barcodeValues", out var bcEl)) return (false, null, "Missing 'barcodeValues'");
                    var sku = skuEl.GetString() ?? string.Empty;
                    var plu = pluEl.GetString() ?? string.Empty;
                    var barcodeValues = bcEl.ValueKind == JsonValueKind.Array
                        ? bcEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToList()
                        : new List<string>();
                    string? excludeId = null;
                    if (payload.TryGetProperty("excludeId", out var eiEl) && eiEl.ValueKind == JsonValueKind.String)
                        excludeId = eiEl.GetString();
                    var conflicts = _productService.CheckConflicts(sku, plu, barcodeValues, excludeId);
                    return (true, conflicts, null);

                default:
                    return (false, null, $"Unknown message type: {type}");
            }
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }
}
