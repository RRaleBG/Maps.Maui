using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

public sealed record DashboardSummary(
    [property: JsonPropertyName("activeTrips")] int ActiveTrips,
    [property: JsonPropertyName("activeVehicles")] int ActiveVehicles,
    [property: JsonPropertyName("activeDrivers")] int ActiveDrivers,
    [property: JsonPropertyName("openAlerts")] int OpenAlerts,
    [property: JsonPropertyName("pendingOrders")] int PendingOrders,
    [property: JsonPropertyName("todayRevenue")] decimal TodayRevenue);
