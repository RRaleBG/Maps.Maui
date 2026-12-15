using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

public sealed record OfflineRoutingBundleCatalogItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("countryCode")] string CountryCode,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("graphFileName")] string GraphFileName,
    [property: JsonPropertyName("graphDownloadUrl")] string GraphDownloadUrl,
    [property: JsonPropertyName("graphSizeBytes")] long GraphSizeBytes,
    [property: JsonPropertyName("placesFileName")] string PlacesFileName,
    [property: JsonPropertyName("placesDownloadUrl")] string PlacesDownloadUrl,
    [property: JsonPropertyName("placesSizeBytes")] long PlacesSizeBytes,
    [property: JsonPropertyName("checksumSha256")] string ChecksumSha256,
    [property: JsonPropertyName("generatedAtUtc")] DateTime GeneratedAtUtc,
    [property: JsonPropertyName("placesChecksumSha256")] string? PlacesChecksumSha256 = null,
    [property: JsonPropertyName("minLat")] double? MinLat = null,
    [property: JsonPropertyName("minLon")] double? MinLon = null,
    [property: JsonPropertyName("maxLat")] double? MaxLat = null,
    [property: JsonPropertyName("maxLon")] double? MaxLon = null);

public sealed record InstalledOfflineRoutingBundle(
    string Id, string DisplayName, string Version, string GraphPath, string PlacesPath, DateTime InstalledAtUtc);

public sealed record OfflineRoutingManifest(IReadOnlyList<InstalledOfflineRoutingBundle> Bundles)
{
    public static OfflineRoutingManifest Empty { get; } = new([]);
}

public sealed record GeoCoordinate(
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon);

public sealed record TruckDimensionsRequest(
    [property: JsonPropertyName("grossWeightT")] double WeightTons,
    [property: JsonPropertyName("heightM")] double HeightMeters,
    [property: JsonPropertyName("widthM")] double WidthMeters,
    [property: JsonPropertyName("lengthM")] double LengthMeters,
    [property: JsonPropertyName("axleLoadT")] double AxleLoadTons = 10,
    [property: JsonPropertyName("axles")] int Axles = 5,
    [property: JsonPropertyName("isHgv")] bool IsHgv = true,
    [property: JsonPropertyName("commercial")] bool Commercial = true,
    [property: JsonPropertyName("hazmat")] bool Hazmat = false,
    [property: JsonPropertyName("goods")] string? Goods = null,
    [property: JsonPropertyName("adrClass")] string? AdrClass = null,
    [property: JsonPropertyName("vehicleClass")] string VehicleClass = "HeavyGoods",
    [property: JsonPropertyName("maxSpeedKmh")] double MaxSpeedKmh = 90);

public sealed record TruckRouteRequest(
    [property: JsonPropertyName("start")] GeoCoordinate Start,
    [property: JsonPropertyName("destination")] GeoCoordinate Destination,
    [property: JsonPropertyName("profile")] string Profile = "truck",
    [property: JsonPropertyName("avoidRestricted")] bool AvoidRestricted = true,
    [property: JsonPropertyName("truck")] TruckDimensionsRequest? Truck = null);
