using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

// EES / Schengen 90-180 days (api/ees, Services/Ees on the server).

public sealed record EesPeriod(
    [property: JsonPropertyName("from")] DateOnly From,
    [property: JsonPropertyName("to")] DateOnly To,
    [property: JsonPropertyName("days")] int Days);

public sealed record EesFreedDay(
    [property: JsonPropertyName("date")] DateOnly Date,
    [property: JsonPropertyName("remainingThatDay")] int RemainingThatDay);

public sealed record EesStatus(
    [property: JsonPropertyName("today")] DateOnly Today,
    [property: JsonPropertyName("usedDays")] int UsedDays,
    [property: JsonPropertyName("remainingDays")] int RemainingDays,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("inSchengenNow")] bool InSchengenNow,
    [property: JsonPropertyName("canStayUntil")] DateOnly? CanStayUntil,
    [property: JsonPropertyName("nextEntryPossibleOn")] DateOnly? NextEntryPossibleOn,
    [property: JsonPropertyName("windowStart")] DateOnly WindowStart,
    [property: JsonPropertyName("freesUp")] IReadOnlyList<EesFreedDay> FreesUp,
    [property: JsonPropertyName("periods")] IReadOnlyList<EesPeriod> Periods);

public sealed record EesManualStay(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("enteredOn")] DateOnly EnteredOn,
    [property: JsonPropertyName("exitedOn")] DateOnly? ExitedOn,
    [property: JsonPropertyName("note")] string Note);

public sealed record EesDriverReport(
    [property: JsonPropertyName("driverId")] Guid DriverId,
    [property: JsonPropertyName("driverName")] string DriverName,
    [property: JsonPropertyName("currentCountry")] string? CurrentCountry,
    [property: JsonPropertyName("status")] EesStatus Status,
    [property: JsonPropertyName("manualStays")] IReadOnlyList<EesManualStay> ManualStays,
    [property: JsonPropertyName("countries")] IReadOnlyList<string> Countries);

public sealed record EesDriverSummary(
    [property: JsonPropertyName("driverId")] Guid DriverId,
    [property: JsonPropertyName("driverName")] string DriverName,
    [property: JsonPropertyName("usedDays")] int UsedDays,
    [property: JsonPropertyName("remainingDays")] int RemainingDays,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("canStayUntil")] DateOnly? CanStayUntil,
    [property: JsonPropertyName("inSchengenNow")] bool InSchengenNow);
