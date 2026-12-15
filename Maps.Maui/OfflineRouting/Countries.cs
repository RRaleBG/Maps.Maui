using System.Reflection;
using System.Text.Json;

namespace ProMapCargo.OfflineRouting;

/// <summary>
/// Country of a coordinate and the country names a driver types, without any dependency
/// (runs on the phone). Borders: the same file the map uses for truck bans
/// (wwwroot/data/truck-ban-countries.geojson, ~1 km precision, 39 European countries),
/// embedded in this assembly and loaded on first use.
/// </summary>
public static class Countries
{
    private sealed record Shape(string Code, double MinLat, double MinLon, double MaxLat, double MaxLon, double[][] Rings);

    private static readonly Lazy<Shape[]> Shapes = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    // Code -> Serbian name, then every other name a driver may type (Serbian Latin/Cyrillic
    // are matched through TextNormalizer.Key, so "Немачка" and "nemacka" work too).
    private static readonly (string Code, string Serbian, string[] Other)[] Names =
    [
        ("RS", "Srbija", ["Serbia", "Србија"]),
        ("HR", "Hrvatska", ["Croatia"]),
        ("BA", "Bosna i Hercegovina", ["BiH", "Bosna", "Hercegovina", "Bosnia", "Bosnia and Herzegovina", "Republika Srpska"]),
        ("ME", "Crna Gora", ["Montenegro", "Црна Гора"]),
        ("MK", "Severna Makedonija", ["Makedonija", "North Macedonia", "Macedonia", "Македонија"]),
        ("AL", "Albanija", ["Albania", "Shqiperia"]),
        ("XK", "Kosovo", ["Kosova"]),
        ("SI", "Slovenija", ["Slovenia"]),
        ("HU", "Mađarska", ["Hungary", "Magyarorszag", "Madjarska"]),
        ("RO", "Rumunija", ["Romania", "Rumunjska"]),
        ("BG", "Bugarska", ["Bulgaria", "Bugarija", "България"]),
        ("GR", "Grčka", ["Greece", "Hellas", "Grcka"]),
        ("TR", "Turska", ["Turkey", "Turkiye"]),
        ("AT", "Austrija", ["Austria", "Osterreich", "Österreich"]),
        ("DE", "Nemačka", ["Germany", "Deutschland", "Njemačka", "Nemacka"]),
        ("IT", "Italija", ["Italy", "Italia"]),
        ("CH", "Švajcarska", ["Switzerland", "Schweiz", "Suisse", "Svicarska", "Švicarska"]),
        ("LI", "Lihtenštajn", ["Liechtenstein"]),
        ("FR", "Francuska", ["France"]),
        ("ES", "Španija", ["Spain", "Espana", "España", "Španjolska"]),
        ("PT", "Portugalija", ["Portugal"]),
        ("BE", "Belgija", ["Belgium", "Belgique", "Belgie"]),
        ("NL", "Holandija", ["Netherlands", "Nederland", "Nizozemska", "Holland"]),
        ("LU", "Luksemburg", ["Luxembourg"]),
        ("GB", "Velika Britanija", ["United Kingdom", "UK", "Engleska", "England", "Britanija"]),
        ("IE", "Irska", ["Ireland"]),
        ("DK", "Danska", ["Denmark", "Danmark"]),
        ("NO", "Norveška", ["Norway", "Norge", "Norveska"]),
        ("SE", "Švedska", ["Sweden", "Sverige", "Svedska"]),
        ("FI", "Finska", ["Finland", "Suomi"]),
        ("EE", "Estonija", ["Estonia"]),
        ("LV", "Letonija", ["Latvia", "Latvija"]),
        ("LT", "Litvanija", ["Lithuania", "Lietuva"]),
        ("PL", "Poljska", ["Poland", "Polska"]),
        ("CZ", "Češka", ["Czechia", "Czech Republic", "Cesko", "Česko", "Ceska"]),
        ("SK", "Slovačka", ["Slovakia", "Slovensko", "Slovacka"]),
        ("UA", "Ukrajina", ["Ukraine", "Україна"]),
        ("BY", "Belorusija", ["Belarus", "Bjelorusija"]),
        ("MD", "Moldavija", ["Moldova"]),
        ("RU", "Rusija", ["Russia", "Россия"]),
    ];

    private static readonly Dictionary<string, string> CodeByKey = BuildKeys();
    private static readonly Dictionary<string, string> SerbianByCode = Names.ToDictionary(n => n.Code, n => n.Serbian);

    private static Dictionary<string, string> BuildKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, serbian, other) in Names)
        {
            keys.TryAdd(TextNormalizer.Key(serbian), code);
            foreach (var name in other)
            {
                keys.TryAdd(TextNormalizer.Key(name), code);
            }
        }

        return keys;
    }

    /// <summary>Serbian name of a country code ("DE" -> "Nemačka"); the code itself when unknown.</summary>
    public static string SerbianName(string code) => SerbianByCode.TryGetValue(code, out var name) ? name : code;

    /// <summary>The country a search key (words already normalised) names exactly, e.g. "nemacka" -> "DE".</summary>
    public static string? CodeForKey(string key) => key.Length > 0 && CodeByKey.TryGetValue(key, out var code) ? code : null;

    /// <summary>Every (key, code) pair: lets a search find "Nemačka" while it is typed ("nem").</summary>
    public static IEnumerable<(string Key, string Code)> Keys => CodeByKey.Select(pair => (pair.Key, pair.Value));

    /// <summary>A point in the middle of a country (largest part's box centre, moved inside), for "navigate to the country".</summary>
    public static (double Lat, double Lon)? Center(string code)
    {
        var best = Shapes.Value.Where(s => s.Code == code)
            .OrderByDescending(s => (s.MaxLat - s.MinLat) * (s.MaxLon - s.MinLon))
            .FirstOrDefault();
        if (best is null) return null;
        var lat = (best.MinLat + best.MaxLat) / 2;
        var lon = (best.MinLon + best.MaxLon) / 2;
        return CodeAt(lat, lon) == code ? (lat, lon) : (best.Rings[0][1], best.Rings[0][0]);
    }

    /// <summary>ISO code of the country at the point, null outside the covered countries.</summary>
    public static string? CodeAt(double lat, double lon)
    {
        foreach (var shape in Shapes.Value)
        {
            if (lat < shape.MinLat || lat > shape.MaxLat || lon < shape.MinLon || lon > shape.MaxLon)
            {
                continue;
            }

            // Even-odd rule over all rings of the part (holes count as outside).
            var inside = false;
            foreach (var ring in shape.Rings)
            {
                if (InRing(ring, lat, lon)) inside = !inside;
            }

            if (inside) return shape.Code;
        }

        return null;
    }

    private static bool InRing(double[] ring, double lat, double lon)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
        {
            double xi = ring[i], yi = ring[i + 1], xj = ring[j], yj = ring[j + 1];
            if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static Shape[] Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("countries.geojson");
        if (stream is null) return [];
        using var document = JsonDocument.Parse(stream);
        var shapes = new List<Shape>();
        foreach (var feature in document.RootElement.GetProperty("features").EnumerateArray())
        {
            var code = feature.GetProperty("properties").GetProperty("code").GetString();
            var geometry = feature.GetProperty("geometry");
            if (code is null) continue;
            var type = geometry.GetProperty("type").GetString();
            var coordinates = geometry.GetProperty("coordinates");
            var polygons = type == "MultiPolygon" ? coordinates.EnumerateArray().ToList() : [coordinates];
            foreach (var polygon in polygons)
            {
                var rings = polygon.EnumerateArray()
                    .Select(ring => ring.EnumerateArray().SelectMany(p => new[] { p[0].GetDouble(), p[1].GetDouble() }).ToArray())
                    .Where(ring => ring.Length >= 6)
                    .ToArray();
                if (rings.Length == 0) continue;
                var outer = rings[0];
                double minLat = double.MaxValue, minLon = double.MaxValue, maxLat = double.MinValue, maxLon = double.MinValue;
                for (var i = 0; i < outer.Length; i += 2)
                {
                    minLon = Math.Min(minLon, outer[i]); maxLon = Math.Max(maxLon, outer[i]);
                    minLat = Math.Min(minLat, outer[i + 1]); maxLat = Math.Max(maxLat, outer[i + 1]);
                }

                shapes.Add(new Shape(code, minLat, minLon, maxLat, maxLon, rings));
            }
        }

        return [.. shapes];
    }
}
