using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using SmartWeighing.Desktop;
using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Desktop.Remote;
using SmartWeighing.Desktop.Security;

namespace SmartWeighing.Desktop.Tests;

public sealed class DesktopModeTests : IDisposable
{
    private readonly string _tempDir;

    public DesktopModeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-mode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temporary test database locks on Windows.
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'.");
    }

    private static void AssertThrows<TException>(Action action, string messagePrefix)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex) when (ex.Message.StartsWith(messagePrefix, StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException($"Assertion failed: expected {typeof(TException).Name} starting with '{messagePrefix}'.");
    }

    private RemoteApiClient CreateRemoteClient(HttpMessageHandler handler)
    {
        var secretPath = Path.Combine(_tempDir, "terminal-secret.dat");
        var secretStore = new DpapiTerminalSecretStore(secretPath);
        secretStore.SaveSecret("POS-01", "test-terminal-secret");
        return new RemoteApiClient(
            new RemoteClientConfig
            {
                ServerUrl = "http://127.0.0.1:5000",
                TerminalId = "POS-01",
            },
            secretStore,
            customHandler: handler);
    }

    public void OperatingMode_RequiresExplicitRemoteAndDefaultsToLocal()
    {
        var configPath = Path.Combine(_tempDir, "terminal-client.json");
        File.WriteAllText(configPath, "{}");

        AssertEqual(DesktopOperatingMode.Local, DesktopOperatingModeConfiguration.Parse(null), "Unset mode remains local even when a remote config file exists.");
        AssertEqual(DesktopOperatingMode.Local, DesktopOperatingModeConfiguration.Parse("local"), "Local mode is explicit.");
        AssertEqual(DesktopOperatingMode.Remote, DesktopOperatingModeConfiguration.Parse("REMOTE"), "Remote mode is explicitly selected.");
        AssertThrows<InvalidOperationException>(
            () => DesktopOperatingModeConfiguration.Parse("automatic"),
            "INVALID_DESKTOP_MODE:");
    }

    public void LegacyHost_IsNotWiredToCurrentFrontendOrSmartWeighingAuth()
    {
        var candidates = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../")),
        };

        string? repoRoot = candidates
            .Select(path => Path.GetFullPath(path))
            .FirstOrDefault(path => File.Exists(Path.Combine(path, "SmartWeighing", "SmartWeighing.Desktop", "SmartWeighing.Desktop.csproj")));

        AssertTrue(repoRoot is not null, "Repository root is available for legacy-host isolation verification.");

        var legacyWindow = File.ReadAllText(Path.Combine(repoRoot!, "src", "WeighPOS", "MainWindow.xaml.cs"));
        var legacyMarkup = File.ReadAllText(Path.Combine(repoRoot!, "src", "WeighPOS", "MainWindow.xaml"));
        var legacyProject = File.ReadAllText(Path.Combine(repoRoot!, "src", "WeighPOS", "WeighPOS.csproj"));

        AssertTrue(
            !legacyWindow.Contains("localhost:5173", StringComparison.Ordinal) &&
            !legacyWindow.Contains("smartweighing-ui", StringComparison.Ordinal),
            "Legacy host has no current-frontend dev-server or source-watcher wiring.");
        AssertTrue(
            !legacyMarkup.Contains("ReactWebView", StringComparison.Ordinal) &&
            !legacyMarkup.Contains("http://localhost:5173", StringComparison.Ordinal),
            "Legacy host markup does not host the current React WebView.");
        AssertTrue(
            !legacyProject.Contains("SyncUiDistToWwwroot", StringComparison.Ordinal) &&
            !legacyProject.Contains("smartweighing-ui", StringComparison.Ordinal),
            "Legacy project has no current-UI synchronization target.");
    }

    public void LocalPurchaseApiPolicy_IsRestrictedToDebugBuilds()
    {
#if DEBUG
        AssertTrue(DesktopLocalApiPolicy.IsEnabled, "Debug builds may start the local development API.");
#else
        AssertTrue(!DesktopLocalApiPolicy.IsEnabled, "Release builds must not start the local development API.");
#endif
    }

    public void LocalMode_InitializesAndDispatchesThroughTheExistingLocalRouter()
    {
        var dbPath = Path.Combine(_tempDir, "local-mode.db");
        using var context = DatabaseInitializer.Initialize(new DatabaseOptions(dbPath));
        var localRouter = new DesktopBridgeRouter(
            context.Products,
            context.Purchases,
            context.Sales,
            context.Auth,
            context.Sessions);
        var remoteFactoryCalls = 0;

        using var runtime = DesktopModeRuntime.Select(
            DesktopOperatingMode.Local,
            () => DesktopModeRuntime.CreateLocal(() => localRouter),
            () =>
            {
                remoteFactoryCalls++;
                throw new InvalidOperationException("Remote factory must not run in local mode.");
            });

        using var payload = JsonDocument.Parse("{}");
        var status = runtime.Router.DispatchAsync("auth.status", payload.RootElement).GetAwaiter().GetResult();
        AssertTrue(ReferenceEquals(localRouter, runtime.Router), "Local mode keeps the existing DesktopBridgeRouter instance.");
        AssertEqual(DesktopOperatingMode.Local, runtime.Mode, "Runtime mode remains local.");
        AssertEqual(0, remoteFactoryCalls, "Local mode does not construct remote resources.");
        AssertTrue(
            JsonSerializer.Serialize(status).Contains("\"needsBootstrap\":true", StringComparison.Ordinal),
            "Local auth.status response contract remains available.");
    }

    public void RemoteMode_UsesRemoteRouterAndDoesNotRunLocalInitializationOrLoopbackApi()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string? requestedPath = null;
        using var handler = new CallbackHandler((request, _) =>
        {
            requestedPath = request.RequestUri?.AbsolutePath;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"products\":[]}"));
        });
        using var api = CreateRemoteClient(handler);
        var remoteRouter = new RemoteBridgeRouter(api);
        var localDatabaseInitializations = 0;
        var localApiConstructionsOrStarts = 0;
        var remoteFactoryCalls = 0;

        using var runtime = DesktopModeRuntime.Select(
            DesktopOperatingMode.Remote,
            () =>
            {
                localDatabaseInitializations++;
                localApiConstructionsOrStarts++;
                return DesktopModeRuntime.CreateLocal(() => throw new InvalidOperationException("Local router must not be used."));
            },
            () =>
            {
                remoteFactoryCalls++;
                return DesktopModeRuntime.CreateRemote(remoteRouter, api);
            });

        using var payload = JsonDocument.Parse("{}");
        var result = runtime.Router.DispatchAsync("product.list", payload.RootElement).GetAwaiter().GetResult();

        AssertEqual(DesktopOperatingMode.Remote, runtime.Mode, "Runtime mode remains remote.");
        AssertTrue(runtime.Router is RemoteBridgeRouter, "Remote mode selects RemoteBridgeRouter.");
        AssertEqual(0, localDatabaseInitializations, "Remote mode does not enter the DatabaseInitializer branch.");
        AssertEqual(0, localApiConstructionsOrStarts, "Remote mode does not construct or start LocalPurchaseApiServer.");
        AssertEqual(1, remoteFactoryCalls, "Remote resources are created once.");
        AssertEqual("/api/products", requestedPath, "Business-data commands reach the remote HTTP router.");
        AssertTrue(
            result is JsonElement products && products.GetProperty("products").GetArrayLength() == 0,
            "Remote response is returned through the selected bridge router.");
    }

    public void RemoteMode_InvalidConfigurationFailsClosedWithoutLocalFallback()
    {
        var invalidConfigPath = Path.Combine(_tempDir, "invalid-terminal-client.json");
        File.WriteAllText(invalidConfigPath, "{}");
        var localFactoryCalls = 0;

        AssertThrows<InvalidOperationException>(
            () =>
            {
                using var runtime = DesktopModeRuntime.Select(
                    DesktopOperatingMode.Remote,
                    () =>
                    {
                        localFactoryCalls++;
                        return DesktopModeRuntime.CreateLocal(() => throw new InvalidOperationException());
                    },
                    () => DesktopModeRuntime.CreateRemoteFromConfiguration(invalidConfigPath));
            },
            "INVALID_SERVER_URL:");

        AssertEqual(0, localFactoryCalls, "Invalid remote configuration never selects local mode.");
    }

    public void RemoteMode_MissingSecretFailsClosedWithoutLocalFallback()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var configPath = Path.Combine(_tempDir, "valid-terminal-client.json");
        var secretPath = Path.Combine(_tempDir, "missing-terminal-secret.dat");
        new RemoteClientConfig
        {
            ServerUrl = "http://127.0.0.1:5175",
            TerminalId = "POS-02",
        }.Save(configPath);

        var localFactoryCalls = 0;
        AssertThrows<InvalidOperationException>(
            () =>
            {
                using var runtime = DesktopModeRuntime.Select(
                    DesktopOperatingMode.Remote,
                    () =>
                    {
                        localFactoryCalls++;
                        return DesktopModeRuntime.CreateLocal(() => throw new InvalidOperationException());
                    },
                    () => DesktopModeRuntime.CreateRemoteFromConfiguration(configPath, secretPath));
            },
            "TERMINAL_SECRET_MISSING:");

        AssertEqual(0, localFactoryCalls, "Missing DPAPI credentials never select local mode.");
    }

    public void RemoteMode_ServerUnavailableDoesNotFallBackToLocalRouter()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var handler = new CallbackHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("Central server is offline.")));
        using var api = CreateRemoteClient(handler);
        var localFactoryCalls = 0;

        using var runtime = DesktopModeRuntime.Select(
            DesktopOperatingMode.Remote,
            () =>
            {
                localFactoryCalls++;
                return DesktopModeRuntime.CreateLocal(() => throw new InvalidOperationException());
            },
            () => DesktopModeRuntime.CreateRemote(new RemoteBridgeRouter(api), api));

        using var payload = JsonDocument.Parse("{}");
        AssertThrows<InvalidOperationException>(
            () => runtime.Router.DispatchAsync("product.list", payload.RootElement).GetAwaiter().GetResult(),
            "SERVER_UNAVAILABLE:");
        AssertEqual(0, localFactoryCalls, "A remote transport failure does not initialize or dispatch locally.");
    }

    public void BridgeRouting_KeepsHardwareMessagesLocalAndBusinessMessagesOnSelectedRouter()
    {
        AssertEqual(
            DesktopBridgeMessageRoute.LocalHardware,
            DesktopBridgeMessageRouting.Classify("weight", DesktopOperatingMode.Remote),
            "Scale updates remain handled by the local desktop host.");
        AssertEqual(
            DesktopBridgeMessageRoute.LocalHardware,
            DesktopBridgeMessageRouting.Classify("add-to-cart", DesktopOperatingMode.Remote),
            "Scanner/cart messages remain handled by the local desktop host.");
        AssertEqual(
            DesktopBridgeMessageRoute.SelectedRouter,
            DesktopBridgeMessageRouting.Classify("product.list", DesktopOperatingMode.Remote),
            "Business-data messages use the mode-selected router.");
        AssertEqual(
            DesktopBridgeMessageRoute.SelectedRouter,
            DesktopBridgeMessageRouting.Classify("product.list", DesktopOperatingMode.Local),
            "Local product messages still use the local router.");
        AssertEqual(
            DesktopBridgeMessageRoute.SelectedRouter,
            DesktopBridgeMessageRouting.Classify("terminal.list", DesktopOperatingMode.Remote),
            "Terminal management messages use the mode-selected router.");
        AssertEqual(
            DesktopBridgeMessageRoute.Unsupported,
            DesktopBridgeMessageRouting.Classify("terminal.list", DesktopOperatingMode.Local),
            "Local mode does not change its existing terminal command contract.");
        AssertEqual(
            DesktopBridgeMessageRoute.Unsupported,
            DesktopBridgeMessageRouting.Classify("unknown.message", DesktopOperatingMode.Local),
            "Unsupported messages remain unsupported in local mode.");
        AssertEqual(
            DesktopBridgeMessageRoute.Unsupported,
            DesktopBridgeMessageRouting.Classify("unknown.message", DesktopOperatingMode.Remote),
            "Unsupported messages remain unsupported in remote mode.");
    }

    public void BridgeRouting_DashboardUsesSelectedRouterInLocalAndRemoteModes()
    {
        AssertEqual(
            DesktopBridgeMessageRoute.SelectedRouter,
            DesktopBridgeMessageRouting.Classify("dashboard.get", DesktopOperatingMode.Local),
            "Dashboard messages use the local desktop router.");
        AssertEqual(
            DesktopBridgeMessageRoute.SelectedRouter,
            DesktopBridgeMessageRouting.Classify("dashboard.get", DesktopOperatingMode.Remote),
            "Dashboard messages use the remote router.");
    }

    public void DashboardPermissionMapping_AllowsReadPermissionUnionAndRejectsUnknownPermission()
    {
        using var db = new SqliteDatabase(Path.Combine(_tempDir, "dashboard-permission.db"));
        var sessions = new AuthSessionManager(new AuthStore(db));
        var owner = sessions.BootstrapOwnerAndCreateSession(
            new BootstrapOwnerInput("dashboard_owner", "Dashboard Owner", "DashboardOwner!123"));

        foreach (var permission in new[] { "pos.sell", "reports.read_stock", "audit.read", "users.manage" })
        {
            var actor = new AuthenticatedActor(
                owner.Actor.UserId,
                owner.Actor.Username,
                owner.Actor.DisplayName,
                ["cashier"],
                [permission]);
            AuthBridgeMapper.AuthorizeOperation(sessions, actor, "dashboard.get");
        }

        var deniedActor = new AuthenticatedActor(
            owner.Actor.UserId,
            owner.Actor.Username,
            owner.Actor.DisplayName,
            [],
            ["pos.discount_override"]);
        AssertThrows<InvalidOperationException>(
            () => AuthBridgeMapper.AuthorizeOperation(sessions, deniedActor, "dashboard.get"),
            "FORBIDDEN_PERMISSION:");
    }

    public void RemoteMode_LogoutClearsSessionAndShutdownDisposesRemoteClient()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var handler = new CallbackHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, "{\"loggedOut\":true}")));
        var api = CreateRemoteClient(handler);
        api.SetAccessToken("in-memory-session-token");
        var remoteRouter = new RemoteBridgeRouter(api);
        var runtime = DesktopModeRuntime.Select(
            DesktopOperatingMode.Remote,
            () => throw new InvalidOperationException("Remote shutdown must not select local mode."),
            () => DesktopModeRuntime.CreateRemote(remoteRouter, api));

        using var payload = JsonDocument.Parse("{}");
        var result = runtime.Router.DispatchAsync("auth.logout", payload.RootElement).GetAwaiter().GetResult();
        var logout = JsonSerializer.SerializeToElement(result);
        AssertTrue(
            logout.GetProperty("loggedOut").GetBoolean(),
            "Remote logout response is preserved.");
        AssertTrue(!api.HasSession, "Remote logout clears the in-memory Bearer token.");

        runtime.Dispose();
        AssertThrows<ObjectDisposedException>(
            () => api.GetAsync("/api/auth/status").GetAwaiter().GetResult(),
            "Cannot access a disposed object");
    }

    public void RemoteStartup_AllowsUnauthenticatedLoginAndOwnerBootstrapStates()
    {
        foreach (var needsBootstrap in new[] { false, true })
        {
            using var status = JsonDocument.Parse(
                $"{{\"authenticated\":false,\"needsBootstrap\":{needsBootstrap.ToString().ToLowerInvariant()}}}");

            MainWindow.ValidateRemoteStartupStatus(status.RootElement);
        }
    }

    public async Task WindowShutdown_CancelsInflightDispatchAndRejectsLateCallbacks()
    {
        using var lifetime = new DesktopWindowLifetime();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var router = new BlockingRouter(started, cancelled);
        var postedResponses = 0;
        using var payload = JsonDocument.Parse("{}");
        var token = lifetime.Token;

        var dispatch = Task.Run(async () =>
        {
            try
            {
                var result = await router.DispatchAsync("product.list", payload.RootElement, token);
                lifetime.TryRunIfActive(() => Interlocked.Increment(ref postedResponses));
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return null;
            }
        });

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lifetime.BeginShutdown();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await dispatch.WaitAsync(TimeSpan.FromSeconds(5));

        AssertEqual(0, postedResponses, "A cancelled in-flight request does not post after shutdown.");
        AssertTrue(
            !lifetime.TryRunIfActive(() => Interlocked.Increment(ref postedResponses)),
            "Callbacks arriving after shutdown are rejected.");
        AssertEqual(0, postedResponses, "Rejected callbacks do not post responses.");
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private sealed class BlockingRouter : IBridgeRouter
    {
        private readonly TaskCompletionSource _started;
        private readonly TaskCompletionSource _cancelled;

        public BlockingRouter(TaskCompletionSource started, TaskCompletionSource cancelled)
        {
            _started = started;
            _cancelled = cancelled;
        }

        public async Task<object> DispatchAsync(
            string type,
            JsonElement payload,
            CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new object();
            }
            catch (OperationCanceledException)
            {
                _cancelled.TrySetResult();
                throw;
            }
        }
    }

    private sealed class CallbackHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

        public CallbackHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            _send = send;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            _send(request, cancellationToken);
    }
}
