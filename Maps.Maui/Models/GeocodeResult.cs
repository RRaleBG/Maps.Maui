using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

public sealed record GeocodeResult(
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("type")] string? Type = null,
    [property: JsonPropertyName("distanceText")] string? DistanceText = null,
    [property: JsonPropertyName("contextIgnored")] bool ContextIgnored = false);
