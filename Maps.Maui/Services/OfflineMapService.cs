using Microsoft.Maui.Storage;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Maps.Maui.Models;

namespace Maps.Maui.Services;

/// <summary>Offline PMTiles basemaps. Tile storage is independent from offline route graphs.</summary>
public sealed class OfflineMapService(MobileServerEndpointService endpoints)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = true };
    private readonly string _root = Path.Combine(FileSystem.AppDataDirectory, "offline-maps");
    private readonly string _manifest = Path.Combine(FileSystem.AppDataDirectory, "offline-maps", "manifest.json");

    public async Task<IReadOnlyList<MapPackageCatalogItem>> GetCatalogAsync(CancellationToken token = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        return await http.GetFromJsonAsync<List<MapPackageCatalogItem>>(endpoints.CreateUri("api/map-packages"), Options, token) ?? [];
    }

    public async Task<IReadOnlyList<InstalledMapPackage>> GetInstalledAsync(CancellationToken token = default)
    {
        if (!File.Exists(_manifest)) return [];
        try
        {
            await using var stream = File.OpenRead(_manifest);
            var result = await JsonSerializer.DeserializeAsync<List<InstalledMapPackage>>(stream, Options, token);
            return (result ?? []).Where(x => File.Exists(x.FilePath)).ToArray();
        }
        catch (JsonException) { return []; }
    }

    public async Task<InstalledMapPackage> InstallAsync(MapPackageCatalogItem item, IProgress<double>? progress = null, CancellationToken token = default)
    {
        Directory.CreateDirectory(_root);
        var safeName = new string(item.FileName.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
        if (string.IsNullOrWhiteSpace(safeName) || !safeName.EndsWith(".pmtiles", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Neispravno ime PMTiles paketa.");
        var path = Path.Combine(_root, safeName);
        var temp = path + ".part";
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var response = await http.GetAsync(endpoints.CreateUri(item.DownloadUrl), HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0L;
        await using (var input = await response.Content.ReadAsStreamAsync(token))
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 262144, true))
        {
            var buffer = new byte[262144];
            long done = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                done += count;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        if (total > 0 && new FileInfo(temp).Length != total)
        {
            File.Delete(temp);
            throw new IOException("Preuzimanje PMTiles paketa nije kompletirano.");
        }
        if (!string.IsNullOrWhiteSpace(item.Sha256))
        {
            await using var file = File.OpenRead(temp);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
            if (!actual.Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(temp);
                throw new InvalidDataException("SHA-256 provera PMTiles paketa nije uspela.");
            }
        }
        File.Move(temp, path, true);
        await EnsureGlyphsAsync(http, token);
        var installed = new InstalledMapPackage(item.Id, item.DisplayName, path, new FileInfo(path).Length, DateTime.UtcNow);
        var all = (await GetInstalledAsync(token)).Where(x => !string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase))
            .Append(installed).ToArray();
        var manifestTemp = _manifest + ".part";
        await File.WriteAllTextAsync(manifestTemp, JsonSerializer.Serialize(all, Options), token);
        File.Move(manifestTemp, _manifest, true);
        progress?.Report(1);
        return installed;
    }

    public async Task<bool> DeleteAsync(string packageId, CancellationToken token = default)
    {
        var installed = await GetInstalledAsync(token);
        var target = installed.FirstOrDefault(x => string.Equals(x.Id, packageId, StringComparison.OrdinalIgnoreCase));
        if (target is null) return false;
        try { if (File.Exists(target.FilePath)) File.Delete(target.FilePath); }
        catch (IOException) { return false; }
        var remaining = installed.Where(x => !string.Equals(x.Id, packageId, StringComparison.OrdinalIgnoreCase)).ToArray();
        var temp = _manifest + ".part";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(remaining, Options), token);
        File.Move(temp, _manifest, true);
        return true;
    }

    public async Task<string> BuildOnlineStyleAsync(MapPackageCatalogItem package, CancellationToken token = default)
    {
        await using var stream = await FileSystem.OpenAppPackageFileAsync("promap-dark3.json");
        using var reader = new StreamReader(stream);
        var style = await reader.ReadToEndAsync(token);
        var tilesUri = endpoints.CreateUri(package.DownloadUrl);
        style = style.Replace("__PROMAP_PM_TILES_URL__", tilesUri.AbsoluteUri, StringComparison.Ordinal);
        var glyphTemplate = endpoints.BaseUrl.TrimEnd('/') + "/fonts/{fontstack}/{range}.pbf";
        style = style.Replace("\"glyphs\": \"/fonts/{fontstack}/{range}.pbf\"",
            "\"glyphs\": \"" + glyphTemplate + "\"", StringComparison.Ordinal);
        return style;
    }

    public async Task<string?> BuildNativeStyleAsync(string packageId, CancellationToken token = default)
    {
        var package = (await GetInstalledAsync(token)).FirstOrDefault(x => string.Equals(x.Id, packageId, StringComparison.OrdinalIgnoreCase));
        if (package is null) return null;
        await using var stream = await FileSystem.OpenAppPackageFileAsync("promap-dark3.json");
        using var reader = new StreamReader(stream);
        var style = await reader.ReadToEndAsync(token);
        style = style.Replace("__PROMAP_PM_TILES_URL__", new Uri(package.FilePath).AbsoluteUri, StringComparison.Ordinal);
        var glyphRoot = await EnsureGlyphsAsync(token);
        var glyphTemplate = glyphRoot is null
            ? endpoints.BaseUrl.TrimEnd('/') + "/fonts/{fontstack}/{range}.pbf"
            : new Uri(Path.GetFullPath(glyphRoot)).AbsoluteUri.TrimEnd('/') + "/{fontstack}/{range}.pbf";
        style = style.Replace("\"glyphs\": \"/fonts/{fontstack}/{range}.pbf\"",
            "\"glyphs\": \"" + glyphTemplate + "\"", StringComparison.Ordinal);
        return style;
    }

    private static readonly string[] GlyphRanges = ["0-255", "256-511", "512-767", "768-1023", "1024-1279", "1280-1535"];
    private static readonly string[] FontStacks = ["Noto Sans Regular", "Noto Sans Italic"];

    private async Task<string?> EnsureGlyphsAsync(CancellationToken token)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        return await EnsureGlyphsAsync(http, token);
    }

    private async Task<string?> EnsureGlyphsAsync(HttpClient http, CancellationToken token)
    {
        var root = Path.Combine(_root, "fonts");
        try
        {
            foreach (var font in FontStacks)
            {
                var folder = Path.Combine(root, font);
                Directory.CreateDirectory(folder);
                foreach (var range in GlyphRanges)
                {
                    var path = Path.Combine(folder, range + ".pbf");
                    if (File.Exists(path)) continue;
                    var uri = endpoints.CreateUri($"fonts/{Uri.EscapeDataString(font)}/{range}.pbf");
                    using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
                    if (!response.IsSuccessStatusCode) return null;
                    var bytes = await response.Content.ReadAsByteArrayAsync(token);
                    if (bytes.Length == 0) return null;
                    await File.WriteAllBytesAsync(path, bytes, token);
                }
            }
            return root;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }
}
