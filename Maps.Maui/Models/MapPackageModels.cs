using System.Text.Json.Serialization;

namespace Maps.Maui.Models;

public sealed record MapPackageCatalogItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("countryCode")] string CountryCode,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("downloadUrl")] string DownloadUrl,
    [property: JsonPropertyName("sizeBytes")] long SizeBytes,
    [property: JsonPropertyName("lastModifiedUtc")] DateTime LastModifiedUtc,
    [property: JsonPropertyName("sha256")] string? Sha256 = null);

public sealed record InstalledMapPackage(string Id, string DisplayName, string FilePath, long SizeBytes, DateTime InstalledAtUtc);
