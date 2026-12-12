namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Shared dashboard DTO mapper used by the WebView2 bridge, loopback API, and
/// standalone server. Keeps all money values as integer paise.
/// </summary>
public static class DashboardBridgeDispatcher
{
    public static object Dispatch(string type, DashboardStore dashboard)
    {
        ArgumentNullException.ThrowIfNull(dashboard);

        return type switch
        {
            "dashboard.get" => ToDto(dashboard.GetSummary()),
            _ => throw new InvalidOperationException($"Unknown method {type}"),
        };
    }

    public static object ToDto(DashboardSummary summary) => new
    {
        businessDate = summary.BusinessDate,
        sales = new
        {
            count = summary.Sales.Count,
            grossPaise = summary.Sales.GrossPaise,
            refundsPaise = summary.Sales.RefundsPaise,
            netPaise = summary.Sales.NetPaise,
        },
        items = new
        {
            soldQuantityMicros = summary.Items.SoldQuantityMicros,
            returnedQuantityMicros = summary.Items.ReturnedQuantityMicros,
            netQuantityMicros = summary.Items.NetQuantityMicros,
            lineCount = summary.Items.LineCount,
            productCount = summary.Items.ProductCount,
        },
        lowStock = new
        {
            count = summary.LowStock.Count,
            trackedCount = summary.LowStock.TrackedCount,
        },
        grossMargin = new
        {
            available = summary.GrossMargin.Available,
            reason = summary.GrossMargin.Reason,
            revenuePaise = summary.GrossMargin.RevenuePaise,
            costPaise = summary.GrossMargin.CostPaise,
            marginPaise = summary.GrossMargin.MarginPaise,
            marginBps = summary.GrossMargin.MarginBps,
        },
        recentActivity = summary.RecentActivity
            .Select(item => new
            {
                id = item.Id,
                type = item.Type,
                title = item.Title,
                detail = item.Detail,
                amountPaise = item.AmountPaise,
                occurredAt = item.OccurredAt,
            })
            .ToList(),
    };
}
