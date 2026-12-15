using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

public sealed record DriverPortalSummary(
    [property: JsonPropertyName("driver")] DriverPortalDriver? Driver,
    [property: JsonPropertyName("trip")] DriverPortalTrip? Trip);

public sealed record DriverPortalDriver(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("fullName")] string FullName,
    [property: JsonPropertyName("currentVehicleId")] Guid? CurrentVehicleId);

public sealed record DriverPortalTrip(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("vehicleId")] Guid? VehicleId,
    [property: JsonPropertyName("truckProfile")] DriverTruckProfile? TruckProfile = null);

public sealed record DriverTruckProfile(
    [property: JsonPropertyName("grossWeightTons")] decimal GrossWeightTons,
    [property: JsonPropertyName("heightMeters")] decimal HeightMeters,
    [property: JsonPropertyName("widthMeters")] decimal WidthMeters,
    [property: JsonPropertyName("lengthMeters")] decimal LengthMeters,
    [property: JsonPropertyName("axleLoadTons")] decimal? AxleLoadTons,
    [property: JsonPropertyName("axles")] int Axles,
    [property: JsonPropertyName("maxSpeedKmh")] decimal? MaxSpeedKmh = null);

public sealed record GpsPositionRequest(
    [property: JsonPropertyName("vehicleId")] Guid VehicleId,
    [property: JsonPropertyName("tripId")] Guid? TripId,
    [property: JsonPropertyName("latitude")] double Latitude,
    [property: JsonPropertyName("longitude")] double Longitude,
    [property: JsonPropertyName("accuracyMeters")] double? AccuracyMeters,
    [property: JsonPropertyName("speedKmh")] double? SpeedKmh,
    [property: JsonPropertyName("bearing")] double? Bearing,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp);
