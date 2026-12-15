using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

// GET api/driver/history: the signed-in driver's finished trips and what he earned.

public sealed record DriverTripHistory(
    [property: JsonPropertyName("trips")] int Trips,
    [property: JsonPropertyName("earnings")] IReadOnlyList<DriverEarningTotal>? Earnings,
    [property: JsonPropertyName("items")] IReadOnlyList<DriverTripHistoryItem>? Items);

public sealed record DriverEarningTotal(
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("total")] decimal Total,
    [property: JsonPropertyName("trips")] int Trips,
    [property: JsonPropertyName("average")] decimal Average);

public sealed record DriverTripHistoryItem(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("tripNumber")] string? TripNumber,
    [property: JsonPropertyName("orderNumber")] string? OrderNumber,
    [property: JsonPropertyName("startedAt")] DateTimeOffset? StartedAt,
    [property: JsonPropertyName("completedAt")] DateTimeOffset? CompletedAt,
    [property: JsonPropertyName("countries")] IReadOnlyList<string>? Countries,
    [property: JsonPropertyName("loadingPlace")] string? LoadingPlace,
    [property: JsonPropertyName("unloadingPlace")] string? UnloadingPlace,
    [property: JsonPropertyName("earning")] decimal? Earning,
    [property: JsonPropertyName("currency")] string? Currency,
    [property: JsonPropertyName("averageEarning")] decimal? AverageEarning,
    // Active or paused trip: listed first, counted in no total.
    [property: JsonPropertyName("inProgress")] bool InProgress = false);
