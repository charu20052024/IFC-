using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const string VirtualHostName = "weighpos.local";
    private const string DevUrl = "http://localhost:5173";

    private ProductStore? _products;

    public MainWindow()
    {
        InitializeComponent();
        _ = InitializeWebViewAsync();
    }

    private ProductStore Products => _products ??= new ProductStore();

    private async Task InitializeWebViewAsync()
    {
        try
        {
            await WebView.EnsureCoreWebView2Async();

            if (WebView.CoreWebView2 is null) return;

            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

            // Avoid stale JS/CSS after rebuilds
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;

            // Serve bundled wwwroot over a virtual HTTPS origin so Vite ES modules
            // (<script type="module">) are not blocked by Chromium file:// CORS rules.
            var wwwrootDir = GetWwwrootDirectory();
            if (wwwrootDir is not null)
            {
                WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    VirtualHostName,
                    wwwrootDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                WebView.CoreWebView2.Navigate($"https://{VirtualHostName}/index.html");
            }
            else
            {
                WebView.CoreWebView2.Navigate(DevUrl);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] WebView2 init failed: {ex}");
            MessageBox.Show(
                $"Failed to initialize desktop UI:\n{ex.Message}",
                "Smart Weighing",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static string? GetWwwrootDirectory()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            Path.Combine(AppContext.BaseDirectory, "wwwroot", "dist"),
        };

        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "index.html")))
            {
                return dir;
            }
        }

        return null;
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var message = JsonSerializer.Deserialize<WebViewMessage>(e.WebMessageAsJson);
            if (message is null) return;

            switch (message.Type)
            {
                case "weight":
                    Debug.WriteLine($"[POS] Weight update: {message.Payload}");
                    break;
                case "add-to-cart":
                    Debug.WriteLine($"[POS] Add to cart: {message.Payload}");
                    break;
                case var t when t.StartsWith("product.", StringComparison.Ordinal):
                    _ = HandleProductMessageAsync(t, message.Payload);
                    break;
                default:
                    Debug.WriteLine($"[POS] Unhandled message type: {message.Type}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] WebView message error: {ex.Message}");
        }
    }

    private async Task HandleProductMessageAsync(string type, JsonElement payload)
    {
        string? requestId = null;
        try
        {
            requestId = payload.TryGetProperty("requestId", out var rid)
                ? rid.GetString()
                : null;

            object? data = type switch
            {
                "product.list" => await Task.Run(() => new { products = Products.List() }),
                "product.nextCodes" => await Task.Run(() =>
                {
                    var category = payload.TryGetProperty("category", out var c)
                        ? c.GetString()
                        : null;
                    var (sku, plu) = Products.PeekNextCodes(category);
                    return new { sku, plu };
                }),
                "product.checkConflicts" => await Task.Run(() =>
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
                    var c = Products.CheckConflicts(sku, plu, barcodes, excludeId);
                    return new { sku = c.Sku, plu = c.Plu, barcodes = c.Barcodes };
                }),
                "product.save" => await Task.Run(() =>
                {
                    var productEl = payload.GetProperty("product");
                    var product = JsonNode.Parse(productEl.GetRawText()) as JsonObject
                        ?? throw new InvalidOperationException("Missing product payload");
                    var saved = Products.Save(product);
                    return new { product = saved };
                }),
                "product.delete" => await Task.Run(() =>
                {
                    var id = payload.GetProperty("id").GetString()!;
                    return new { deleted = Products.Delete(id) };
                }),
                _ => throw new InvalidOperationException($"Unknown method {type}"),
            };

            await SendToFrontendAsync(new
            {
                type = "bridge.result",
                payload = new { requestId, ok = true, data },
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] {type} failed: {ex.Message}");
            await SendToFrontendAsync(new
            {
                type = "bridge.result",
                payload = new { requestId, ok = false, error = ex.Message },
            });
        }
    }

    /// <summary>
    /// Sends a JSON message from the WPF host to the React frontend.
    /// </summary>
    public async Task SendToFrontendAsync(object payload)
    {
        if (WebView.CoreWebView2 is null) return;
        var json = JsonSerializer.Serialize(payload);
        WebView.CoreWebView2.PostWebMessageAsString(json);
        await Task.CompletedTask;
    }
}

internal record WebViewMessage(string Type, JsonElement Payload);
