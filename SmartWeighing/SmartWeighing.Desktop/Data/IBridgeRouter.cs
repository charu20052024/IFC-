using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Common WebView2 host bridge contract shared between the local SQLite router
/// and future remote HTTPS proxy routers.
/// </summary>
public interface IBridgeRouter
{
    Task<object> DispatchAsync(string type, JsonElement payload, CancellationToken cancellationToken = default);
}
