using System.ComponentModel;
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
    private InitializedDatabaseContext? _dbContext;
    private DesktopBridgeRouter? _localBridgeRouter;
    private LocalPurchaseApiServer? _localApiServer;
    private readonly DesktopOperatingMode _operatingMode;
    private DesktopModeRuntime? _modeRuntime;
    private readonly DesktopWindowLifetime _windowLifetime = new();

    public MainWindow()
        : this(DesktopOperatingModeConfiguration.ReadFromEnvironment())
    {
    }

    internal MainWindow(DesktopOperatingMode operatingMode)
    {
        InitializeComponent();
        _operatingMode = operatingMode;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;

        _modeRuntime = DesktopModeRuntime.Select(
            operatingMode,
            createLocal: () =>
            {
#if DEBUG
                StartLocalPurchaseApi();
#endif
                return DesktopModeRuntime.CreateLocal(() => LocalBridgeRouter);
            },
            createRemote: () => DesktopModeRuntime.CreateRemoteFromConfiguration());

        _ = InitializeWebViewAsync();
    }

    private void StartLocalPurchaseApi()
    {
        var server = new LocalPurchaseApiServer(
            listProducts: () => Db.Read(_ => Products.List()),
            getPurchases: () => Purchases,
            getAuth: () => Auth,
            getSessions: () => Sessions,
            getSales: () => Sales,
            getDashboard: () => Dashboard,
            getReports: () => Reports);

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
        _windowLifetime.Dispose();
        if (WebView.CoreWebView2 is { } coreWebView)
            coreWebView.WebMessageReceived -= OnWebMessageReceived;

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
            try
            {
                _modeRuntime?.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[POS] Remote client shutdown warning: {ex.Message}");
            }
            finally
            {
                _modeRuntime = null;
                _dbContext?.Database.Dispose();
                _dbContext = null;
            }
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _windowLifetime.BeginShutdown();
        if (WebView.CoreWebView2 is { } coreWebView)
            coreWebView.WebMessageReceived -= OnWebMessageReceived;
    }

    private InitializedDatabaseContext EnsureDbContext()
    {
        lock (_storeLock)
        {
            return _dbContext ??= DatabaseInitializer.Initialize();
        }
    }

    private SqliteDatabase Db => EnsureDbContext().Database;

    private ProductStore Products => EnsureDbContext().Products;

    private PurchaseStore Purchases => EnsureDbContext().Purchases;

    private SaleStore Sales => EnsureDbContext().Sales;

    private AuthStore Auth => EnsureDbContext().Auth;

    private AuthSessionManager Sessions => EnsureDbContext().Sessions;

    private DashboardStore Dashboard => EnsureDbContext().Dashboard;

    private ReportsStore Reports => EnsureDbContext().Reports;

    private IBridgeRouter BridgeRouter =>
        _modeRuntime?.Router ?? throw new InvalidOperationException("Desktop operating mode has not been initialized.");

    private DesktopBridgeRouter LocalBridgeRouter
    {
        get
        {
            lock (_storeLock)
            {
                return _localBridgeRouter ??= new DesktopBridgeRouter(
                    Products,
                    Purchases,
                    Sales,
                    Auth,
                    Sessions,
                    Dashboard,
                    Reports);
            }
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            if (!_windowLifetime.IsActive)
                return;

            if (_operatingMode == DesktopOperatingMode.Local)
            {
                await Task.WhenAll(
                    WebView.EnsureCoreWebView2Async(),
                    Task.Run(() => _ = BridgeRouter));
            }
            else
            {
                await WebView.EnsureCoreWebView2Async();
            }

            if (!_windowLifetime.IsActive)
                return;

            if (WebView.CoreWebView2 is null)
            {
                if (_operatingMode == DesktopOperatingMode.Remote)
                {
                    throw new InvalidOperationException(
                        "REMOTE_WEBVIEW_UNAVAILABLE:Remote desktop UI could not initialize.");
                }

                return;
            }

            if (_operatingMode == DesktopOperatingMode.Remote)
                await VerifyRemoteStartupAsync(_windowLifetime.Token);

            if (!_windowLifetime.IsActive)
                return;

            var coreWebView = WebView.CoreWebView2;
            if (coreWebView is null)
                return;

            if (!_windowLifetime.TryRunIfActive(
                    () => coreWebView.WebMessageReceived += OnWebMessageReceived))
                return;

            // Avoid stale JS/CSS after rebuilds
            coreWebView.Settings.AreDefaultContextMenusEnabled = false;

            // Serve bundled wwwroot over a virtual HTTPS origin so Vite ES modules
            // (<script type="module">) are not blocked by Chromium file:// CORS rules.
            var wwwrootDir = GetWwwrootDirectory();
            if (wwwrootDir is not null)
            {
                _windowLifetime.TryRunIfActive(() =>
                {
                    coreWebView.SetVirtualHostNameToFolderMapping(
                        VirtualHostName,
                        wwwrootDir,
                        CoreWebView2HostResourceAccessKind.Allow);
                    coreWebView.Navigate($"https://{VirtualHostName}/index.html");
                });
            }
            else
            {
                if (_operatingMode == DesktopOperatingMode.Remote)
                {
                    throw new InvalidOperationException(
                        "REMOTE_UI_UNAVAILABLE:Remote mode requires the bundled desktop UI; the development preview is disabled.");
                }

                _windowLifetime.TryRunIfActive(() => coreWebView.Navigate(DevUrl));
            }
        }
        catch (OperationCanceledException) when (_windowLifetime.IsStopping)
        {
        }
        catch (Exception ex)
        {
            if (_windowLifetime.IsStopping)
                return;

            Debug.WriteLine($"[POS] WebView2 init failed: {ex}");
            var message = _operatingMode == DesktopOperatingMode.Remote
                ? $"Remote mode could not connect to the configured server. No local fallback was started.\n\n{FormatRemoteErrorForDisplay(ex.Message)}"
                : $"Failed to initialize desktop UI:\n{ex.Message}";
            MessageBox.Show(
                message,
                _operatingMode == DesktopOperatingMode.Remote ? "Smart Weighing — Remote Startup Error" : "Smart Weighing",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            if (_operatingMode == DesktopOperatingMode.Remote)
                Application.Current.Shutdown(1);
        }
    }

    private async Task VerifyRemoteStartupAsync(CancellationToken cancellationToken)
    {
        using var payload = JsonDocument.Parse("{}");
        var result = await BridgeRouter.DispatchAsync(
            "auth.status",
            payload.RootElement,
            cancellationToken).ConfigureAwait(true);
        ValidateRemoteStartupStatus(result);
    }

    internal static void ValidateRemoteStartupStatus(object? result)
    {
        if (result is not JsonElement status ||
            status.ValueKind != JsonValueKind.Object ||
            !status.TryGetProperty("authenticated", out var authenticated) ||
            authenticated.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !status.TryGetProperty("needsBootstrap", out var needsBootstrap) ||
            needsBootstrap.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidOperationException(
                "REMOTE_AUTH_UNAVAILABLE:Central server authentication status returned an invalid response.");
        }
    }

    private static string FormatRemoteErrorForDisplay(string message)
    {
        var separator = message.IndexOf(':');
        if (separator <= 0)
            return message;

        var code = message[..separator];
        var detail = message[(separator + 1)..].Trim();
        return code switch
        {
            "SERVER_UNAVAILABLE" =>
                $"The central server could not confirm the operation. Check server status before retrying. {detail}",
            "SERVER_TIMEOUT" =>
                $"The central server timed out; the operation may have completed. Check its status before retrying. {detail}",
            "SERVER_ERROR" =>
                $"The central server returned an error. Verify the operation status before retrying. {detail}",
            "FORBIDDEN_PERMISSION" =>
                $"You do not have permission to perform this operation. {detail}",
            "CONFLICT_VERSION" =>
                $"This record changed on another terminal. Refresh and review the latest data. {detail}",
            "INVALID_TERMINAL_CREDENTIALS" or "TERMINAL_REVOKED" =>
                $"This terminal is not authorized to connect. Contact an administrator. {detail}",
            _ => message,
        };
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
        if (!_windowLifetime.IsActive)
            return;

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

            switch (DesktopBridgeMessageRouting.Classify(message.Type, _operatingMode))
            {
                case DesktopBridgeMessageRoute.LocalHardware:
                    if (message.Type == "weight")
                        Debug.WriteLine($"[POS] Weight update: {message.Payload}");
                    else
                        Debug.WriteLine($"[POS] Add to cart: {message.Payload}");
                    break;
                case DesktopBridgeMessageRoute.SelectedRouter:
                    await HandleBridgeMessageAsync(message.Type, message.Payload);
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
        if (!_windowLifetime.IsActive)
            return;

        var cancellationToken = _windowLifetime.Token;
        string? requestId = null;
        try
        {
            if (payload.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Message payload must be a JSON object.");

            requestId = payload.TryGetProperty("requestId", out var rid) && rid.ValueKind == JsonValueKind.String
                ? rid.GetString()
                : null;

            var router = BridgeRouter;
            var dispatch = _operatingMode == DesktopOperatingMode.Local
                ? Task.Run(
                    () => router.DispatchAsync(type, payload, cancellationToken),
                    cancellationToken)
                : router.DispatchAsync(type, payload, cancellationToken);
            var data = await dispatch.ConfigureAwait(true);

            await SendToFrontendAsync(new
            {
                type = "bridge.result",
                payload = new { requestId, ok = true, data },
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[POS] {type} failed: {ex.Message}");
            await SendToFrontendAsync(new
            {
                type = "bridge.result",
                payload = new
                {
                    requestId,
                    ok = false,
                    error = _operatingMode == DesktopOperatingMode.Remote
                        ? FormatRemoteErrorForDisplay(ex.Message)
                        : ex.Message,
                },
            });
        }
    }

    /// <summary>
    /// Sends a JSON message from the WPF host to the React frontend.
    /// </summary>
    public async Task SendToFrontendAsync(object payload)
    {
        _windowLifetime.TryRunIfActive(() =>
        {
            if (WebView.CoreWebView2 is null)
                return;

            var json = JsonSerializer.Serialize(payload);
            WebView.CoreWebView2.PostWebMessageAsString(json);
        });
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
