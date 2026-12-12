using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Desktop.Remote;
using SmartWeighing.Desktop.Security;

namespace SmartWeighing.Desktop;

internal enum DesktopOperatingMode
{
    Local,
    Remote,
}

internal static class DesktopLocalApiPolicy
{
#if DEBUG
    public const bool IsEnabled = true;
#else
    public const bool IsEnabled = false;
#endif
}

internal static class DesktopOperatingModeConfiguration
{
    public const string EnvironmentVariable = "SMARTWEIGHING_MODE";

    public static DesktopOperatingMode ReadFromEnvironment() =>
        Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));

    public static DesktopOperatingMode Parse(string? value)
    {
        if (value is null)
            return DesktopOperatingMode.Local;

        return value.Trim().ToLowerInvariant() switch
        {
            "local" => DesktopOperatingMode.Local,
            "remote" => DesktopOperatingMode.Remote,
            _ => throw new InvalidOperationException(
                $"INVALID_DESKTOP_MODE:{EnvironmentVariable} must be 'local' or 'remote'. Leave it unset for local mode."),
        };
    }
}

internal sealed class DesktopModeRuntime : IDisposable
{
    private readonly Lazy<IBridgeRouter> _router;
    private readonly IDisposable? _ownedResource;
    private int _disposed;

    private DesktopModeRuntime(
        DesktopOperatingMode mode,
        Func<IBridgeRouter> routerFactory,
        IDisposable? ownedResource)
    {
        Mode = mode;
        _router = new Lazy<IBridgeRouter>(routerFactory, LazyThreadSafetyMode.ExecutionAndPublication);
        _ownedResource = ownedResource;
    }

    public DesktopOperatingMode Mode { get; }

    public IBridgeRouter Router
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _router.Value;
        }
    }

    public static DesktopModeRuntime Select(
        DesktopOperatingMode mode,
        Func<DesktopModeRuntime> createLocal,
        Func<DesktopModeRuntime> createRemote)
    {
        ArgumentNullException.ThrowIfNull(createLocal);
        ArgumentNullException.ThrowIfNull(createRemote);

        return mode switch
        {
            DesktopOperatingMode.Local => createLocal(),
            DesktopOperatingMode.Remote => createRemote(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported desktop operating mode."),
        };
    }

    public static DesktopModeRuntime CreateLocal(Func<IBridgeRouter> routerFactory) =>
        new(DesktopOperatingMode.Local, routerFactory ?? throw new ArgumentNullException(nameof(routerFactory)), ownedResource: null);

    public static DesktopModeRuntime CreateRemote(IBridgeRouter router, IDisposable ownedResource)
    {
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(ownedResource);
        return new DesktopModeRuntime(DesktopOperatingMode.Remote, () => router, ownedResource);
    }

    public static DesktopModeRuntime CreateRemoteFromConfiguration(
        string? configPath = null,
        string? terminalSecretPath = null)
    {
        var config = RemoteClientConfig.LoadRequired(configPath);
        var api = new RemoteApiClient(config, new DpapiTerminalSecretStore(terminalSecretPath));
        try
        {
            return CreateRemote(new RemoteBridgeRouter(api), api);
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _ownedResource?.Dispose();
    }
}

internal enum DesktopBridgeMessageRoute
{
    LocalHardware,
    SelectedRouter,
    Unsupported,
}

internal static class DesktopBridgeMessageRouting
{
    public static DesktopBridgeMessageRoute Classify(string type, DesktopOperatingMode mode)
    {
        if (type is "weight" or "add-to-cart")
            return DesktopBridgeMessageRoute.LocalHardware;

        if (type.StartsWith("auth.", StringComparison.Ordinal) ||
            type.StartsWith("product.", StringComparison.Ordinal) ||
            type.StartsWith("purchase.", StringComparison.Ordinal) ||
            type.StartsWith("supplier.", StringComparison.Ordinal) ||
            type.StartsWith("inventory.", StringComparison.Ordinal) ||
            type.StartsWith("pos.", StringComparison.Ordinal) ||
            type.StartsWith("dashboard.", StringComparison.Ordinal) ||
            (mode == DesktopOperatingMode.Remote && type.StartsWith("terminal.", StringComparison.Ordinal)))
        {
            return DesktopBridgeMessageRoute.SelectedRouter;
        }

        return DesktopBridgeMessageRoute.Unsupported;
    }
}

internal sealed class DesktopWindowLifetime : IDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation = new();
    private bool _isStopping;

    public CancellationToken Token => _cancellation.Token;

    public bool IsActive
    {
        get
        {
            lock (_gate)
                return !_isStopping;
        }
    }

    public bool IsStopping => !IsActive;

    public bool TryRunIfActive(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            if (_isStopping)
                return false;

            action();
            return true;
        }
    }

    public void BeginShutdown()
    {
        lock (_gate)
        {
            if (_isStopping)
                return;

            _isStopping = true;
        }

        _cancellation.Cancel();
    }

    public void Dispose()
    {
        BeginShutdown();
        _cancellation.Dispose();
    }
}
