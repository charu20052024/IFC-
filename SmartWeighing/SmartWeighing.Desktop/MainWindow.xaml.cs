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

    private readonly object _storeLock = new();
    private SqliteDatabase? _db;
    private ProductStore? _products;
    private PurchaseStore? _purchases;
    private SaleStore? _sales;
    private AuthStore? _auth;
    private AuthSessionManager? _sessions;
    private DesktopBridgeRouter? _bridgeRouter;
    private LocalPurchaseApiServer? _localApiServer;

    public MainWindow()
    {
        InitializeComponent();
        Closed += OnWindowClosed;
        StartLocalPurchaseApi();
        _ = InitializeWebViewAsync();
    }

    private void StartLocalPurchaseApi()
    {
        var server = new LocalPurchaseApiServer(
            listProducts: () => Db.Read(_ => Products.List()),
            getPurchases: () => Purchases,
            getAuth: () => Auth,
            getSessions: () => Sessions,
            getSales: () => Sales);

        try
        {
            server.Start();
            _localApiServer = server;
            Debug.WriteLine($"[POS] Local purchase API listening on {server.BaseUrl}/");
        }
        catch (Exception ex)
        {
            server.Dispose();
            Debug.WriteLine($"[POS] Local purchase API failed to start: {ex}");
            MessageBox.Show(
                $"The local browser API could not start on http://127.0.0.1:{LocalPurchaseApiServer.DefaultPort}/.\n\n" +
                $"Desktop persistence will still work normally, but localhost browser access to the desktop database is unavailable.\n\nDetails: {ex.Message}",
                "Smart Weighing — Local API Warning",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        try
        {
            _localApiServer?.Dispose();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] Local purchase API shutdown warning: {ex.Message}");
        }
        finally
        {
            _localApiServer = null;
            _db?.Dispose();
        }
    }

    private SqliteDatabase Db
    {
        get
        {
            lock (_storeLock)
            {
                return _db ??= new SqliteDatabase();
            }
        }
    }

    private ProductStore Products
    {
        get
        {
            lock (_storeLock)
            {
                return _products ??= new ProductStore(Db);
            }
        }
    }

    private PurchaseStore Purchases
    {
        get
        {
            lock (_storeLock)
            {
                _ = Products;
                return _purchases ??= new PurchaseStore(Db);
            }
        }
    }

    private SaleStore Sales
    {
        get
        {
            lock (_storeLock)
            {
                _ = Purchases;
                return _sales ??= new SaleStore(Db);
            }
        }
    }

    private AuthStore Auth
    {
        get
        {
            lock (_storeLock)
            {
                _ = Products;
                _ = Purchases;
                _ = Sales;
                return _auth ??= new AuthStore(Db);
            }
        }
    }

    private AuthSessionManager Sessions
    {
        get
        {
            lock (_storeLock)
            {
                return _sessions ??= new AuthSessionManager(Auth);
            }
        }
    }

    private DesktopBridgeRouter BridgeRouter
    {
        get
        {
            lock (_storeLock)
            {
                return _bridgeRouter ??= new DesktopBridgeRouter(
                    Products,
                    Purchases,
                    Sales,
                    Auth,
                    Sessions);
            }
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            await Task.WhenAll(
                WebView.EnsureCoreWebView2Async(),
                Task.Run(() => _ = BridgeRouter));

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

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? requestId = null;
        try
        {
            if (!WebViewMessageParser.TryParse(
                    e.WebMessageAsJson,
                    out var message,
                    out requestId,
                    out var parseError) ||
                message is null)
            {
                await ReportBridgeErrorAsync(
                    "bridge.parse",
                    requestId,
                    parseError ?? "Invalid WebView message.");
                return;
            }

            switch (message.Type)
            {
                case "weight":
                    Debug.WriteLine($"[POS] Weight update: {message.Payload}");
                    break;
                case "add-to-cart":
                    Debug.WriteLine($"[POS] Add to cart: {message.Payload}");
                    break;
                case var t when t.StartsWith("auth.", StringComparison.Ordinal) ||
                                t.StartsWith("product.", StringComparison.Ordinal) ||
                                t.StartsWith("purchase.", StringComparison.Ordinal) ||
                                t.StartsWith("supplier.", StringComparison.Ordinal) ||
                                t.StartsWith("inventory.", StringComparison.Ordinal) ||
                                t.StartsWith("pos.", StringComparison.Ordinal):
                    await HandleBridgeMessageAsync(t, message.Payload);
                    break;
                default:
                    await ReportBridgeErrorAsync(
                        message.Type,
                        requestId,
                        $"Unhandled message type: {message.Type}");
                    break;
            }
        }
        catch (Exception ex)
        {
            await ReportBridgeErrorAsync("bridge.dispatch", requestId, ex.Message);
        }
    }

    private async Task ReportBridgeErrorAsync(string context, string? requestId, string errorMessage)
    {
        Debug.WriteLine($"[POS] {context} error: {errorMessage}");
        if (!string.IsNullOrWhiteSpace(requestId))
        {
            await SendToFrontendAsync(new
            {
                type = "bridge.result",
                payload = new { requestId, ok = false, error = errorMessage },
            });
            return;
        }

        await SendToFrontendAsync(new
        {
            type = "bridge.error",
            payload = new { context, error = errorMessage },
        });
    }

    private async Task HandleBridgeMessageAsync(string type, JsonElement payload)
    {
        string? requestId = null;
        try
        {
            if (payload.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Message payload must be a JSON object.");

            requestId = payload.TryGetProperty("requestId", out var rid) && rid.ValueKind == JsonValueKind.String
                ? rid.GetString()
                : null;

            var data = await Task.Run(() => BridgeRouter.Dispatch(type, payload));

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

internal static class WebViewMessageParser
{
    private static readonly JsonSerializerOptions BridgeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonElement EmptyObject = CreateEmptyObject();

    private static JsonElement CreateEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    internal static bool TryParse(
        string? rawWebMessageAsJson,
        out WebViewMessage? message,
        out string? requestId,
        out string? error)
    {
        message = null;
        requestId = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawWebMessageAsJson))
        {
            error = "Empty WebView message.";
            return false;
        }

        JsonDocument? outerDoc = null;
        JsonDocument? innerDoc = null;
        try
        {
            try
            {
                outerDoc = JsonDocument.Parse(rawWebMessageAsJson);
            }
            catch (JsonException ex)
            {
                error = $"Invalid WebView JSON: {ex.Message}";
                return false;
            }

            var root = outerDoc.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                var innerJson = root.GetString();
                if (string.IsNullOrWhiteSpace(innerJson))
                {
                    error = "Empty WebView message string.";
                    return false;
                }

                try
                {
                    innerDoc = JsonDocument.Parse(innerJson);
                }
                catch (JsonException ex)
                {
                    error = $"Invalid stringified WebView JSON: {ex.Message}";
                    return false;
                }

                root = innerDoc.RootElement;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Invalid WebView message: expected a JSON object.";
                return false;
            }

            requestId = ExtractRequestId(root);

            if (!TryGetPropertyCaseInsensitive(root, "type", out var typeProp) ||
                typeProp.ValueKind != JsonValueKind.String)
            {
                error = "Missing or invalid WebView message type.";
                return false;
            }

            var deserialized = root.Deserialize<WebViewMessage>(BridgeJsonOptions);
            var messageType = deserialized?.Type?.Trim();
            if (string.IsNullOrWhiteSpace(messageType))
            {
                error = "WebView message type cannot be empty.";
                return false;
            }

            var payload = deserialized!.Payload.ValueKind == JsonValueKind.Undefined
                ? EmptyObject
                : deserialized.Payload.Clone();

            message = new WebViewMessage(messageType, payload);
            return true;
        }
        finally
        {
            innerDoc?.Dispose();
            outerDoc?.Dispose();
        }
    }

    private static string? ExtractRequestId(JsonElement root)
    {
        if (TryGetPropertyCaseInsensitive(root, "payload", out var payloadEl) &&
            payloadEl.ValueKind == JsonValueKind.Object &&
            TryGetPropertyCaseInsensitive(payloadEl, "requestId", out var ridEl) &&
            ridEl.ValueKind == JsonValueKind.String)
        {
            var rid = ridEl.GetString();
            if (!string.IsNullOrWhiteSpace(rid)) return rid;
        }

        if (TryGetPropertyCaseInsensitive(root, "requestId", out var topRidEl) &&
            topRidEl.ValueKind == JsonValueKind.String)
        {
            var rid = topRidEl.GetString();
            if (!string.IsNullOrWhiteSpace(rid)) return rid;
        }

        return null;
    }

    private static bool TryGetPropertyCaseInsensitive(
        JsonElement obj,
        string propertyName,
        out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
