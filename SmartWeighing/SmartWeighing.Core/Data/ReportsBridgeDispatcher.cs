using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Shared reports DTO mapper and query parser used by the WebView2 bridge,
/// loopback API, and standalone server. Rows are emitted as ordered arrays
/// aligned to the returned column metadata so the UI can render and export
/// any report through one generic table.
/// </summary>
public static class ReportsBridgeDispatcher
{
    public static object Dispatch(
        string type,
        JsonElement payload,
        ReportsStore reports,
        ReportsScope scope)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(scope);

        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        return type switch
        {
            "reports.get" => ToDto(reports.GetReport(ParseQuery(payload), scope)),
            _ => throw new InvalidOperationException($"Unknown method {type}"),
        };
    }

    public static ReportsQuery ParseQuery(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        return new ReportsQuery(
            Type: ReadString(payload, "type", required: true)!,
            DateFrom: ReadString(payload, "dateFrom"),
            DateTo: ReadString(payload, "dateTo"),
            Search: ReadString(payload, "search"),
            PaymentMethod: ReadString(payload, "paymentMethod"),
            Status: ReadString(payload, "status"),
            Source: ReadString(payload, "source"),
            Category: ReadString(payload, "category"),
            IncludeZeroStock: ReadBool(payload, "includeZeroStock"));
    }

    public static ReportsQuery ParseQuery(IReadOnlyDictionary<string, string> query) =>
        new(
            Type: ReadValue(query, "type", required: true)!,
            DateFrom: ReadValue(query, "dateFrom"),
            DateTo: ReadValue(query, "dateTo"),
            Search: ReadValue(query, "search"),
            PaymentMethod: ReadValue(query, "paymentMethod"),
            Status: ReadValue(query, "status"),
            Source: ReadValue(query, "source"),
            Category: ReadValue(query, "category"),
            IncludeZeroStock: ReadBool(query, "includeZeroStock"));

    public static object ToDto(ReportResult result) => new
    {
        type = result.Type,
        title = result.Title,
        subtitle = result.Subtitle,
        dateFrom = result.DateFrom,
        dateTo = result.DateTo,
        columns = result.Columns
            .Select(column => new
            {
                key = column.Key,
                label = column.Label,
                kind = column.Kind,
            })
            .ToList(),
        rows = result.Rows
            .Select(row => result.Columns
                .Select(column => row.TryGetValue(column.Key, out var value) ? value : null)
                .ToArray())
            .ToList(),
        metrics = result.Metrics
            .Select(metric => new
            {
                key = metric.Key,
                label = metric.Label,
                kind = metric.Kind,
                value = metric.Value,
                text = metric.Text,
            })
            .ToList(),
        truncated = result.Truncated,
        generatedAt = result.GeneratedAt,
        note = result.Note,
    };

    private static string? ReadString(JsonElement payload, string name, bool required = false)
    {
        if (!payload.TryGetProperty(name, out var element) ||
            element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            if (required) throw new InvalidOperationException($"Missing required field '{name}'.");
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            if (required) throw new InvalidOperationException($"Field '{name}' must be a string.");
            return null;
        }

        var value = element.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static bool ReadBool(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var element) &&
        element.ValueKind == JsonValueKind.True;

    private static string? ReadValue(IReadOnlyDictionary<string, string> query, string name, bool required = false)
    {
        if (!query.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
        {
            if (required) throw new InvalidOperationException($"Missing required field '{name}'.");
            return null;
        }
        return value.Trim();
    }

    private static bool ReadBool(IReadOnlyDictionary<string, string> query, string name) =>
        query.TryGetValue(name, out var value) &&
        bool.TryParse(value, out var parsed) &&
        parsed;
}
