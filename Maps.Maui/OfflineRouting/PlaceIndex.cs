using System.Text;

namespace ProMapCargo.OfflineRouting;

public enum PlaceKind : byte
{
    City = 0,
    Town = 1,
    Village = 2,
    Suburb = 3,
    Hamlet = 4,
    Street = 10,

    // Points of interest for trucks. New values only: older apps read them as plain places.
    Fuel = 20,
    TruckStop = 21,
    TruckParking = 22,
    BorderCrossing = 23,
    Company = 24,
    Factory = 25,
    Warehouse = 26,

    // Never stored in a file: a country found by name (Countries), made at search time.
    Country = 40,
}

public sealed record PlaceEntry(
    PlaceKind Kind,
    string Name,
    string Context,
    double Lat,
    double Lon,
    int Importance,
    string Key,
    string ContextKey)
{
    public static PlaceEntry Create(PlaceKind kind, string name, string context, double lat, double lon, int importance)
        => new(kind, name, context, lat, lon, importance, TextNormalizer.Key(name), TextNormalizer.Key(context));
}

/// <param name="CountryCode">Country of the place (from its coordinates), null outside the covered countries.</param>
/// <param name="ContextIgnored">The part after the comma ("..., Beograd") matched nothing, so it was left out.</param>
public sealed record PlaceMatch(PlaceEntry Entry, double Score, string? CountryCode = null, bool ContextIgnored = false)
{
    /// <summary>"Kind/place, Country" for display, e.g. "grad, Nemačka" or "Vračar, Beograd, Srbija".</summary>
    public string DisplayContext => CountryCode is null || Entry.Kind == PlaceKind.Country
        ? Entry.Context
        : string.IsNullOrWhiteSpace(Entry.Context) ? Countries.SerbianName(CountryCode) : $"{Entry.Context}, {Countries.SerbianName(CountryCode)}";
}

/// <summary>
/// Offline search for the route planner (*.places): cities, towns, villages and
/// streets of the region. Typed text is matched word by word as prefixes, in Latin
/// or Cyrillic, with or without diacritics. "Ulica, Mesto" narrows a street to a place.
/// Points of interest (fuel, truck stops and parking, border crossings, companies,
/// factories, warehouses) carry their category in the search key ("pumpa", "granični
/// prelaz"), so "pumpa, Novi Sad" finds the fuel stations of a town.
/// </summary>
public sealed class PlaceIndex
{
    public const int FormatVersion = 2;
    private static readonly byte[] Magic = "PMPL"u8.ToArray();

    // Word-prefix index: the first 2 and 3 letters of every word of a name -> the entries with
    // such a word. A search checks only the entries of its most selective typed word instead of
    // all of them (Koridor 10: 378,000 places, 15 ms per keystroke on a PC before, far more on a
    // phone). Built on the first search.
    private readonly Lazy<Dictionary<string, int[]>> prefixIndex;

    public PlaceIndex(IReadOnlyList<PlaceEntry> entries)
    {
        Entries = entries;
        prefixIndex = new Lazy<Dictionary<string, int[]>>(BuildPrefixIndex, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private Dictionary<string, int[]> BuildPrefixIndex()
    {
        var buckets = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < Entries.Count; i++)
        {
            foreach (var word in Entries[i].Key.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                for (var length = 2; length <= Math.Min(3, word.Length); length++)
                {
                    var prefix = word[..length];
                    if (!buckets.TryGetValue(prefix, out var list))
                    {
                        buckets[prefix] = list = [];
                    }

                    // A name with the same word twice is listed once.
                    if (list.Count == 0 || list[^1] != i)
                    {
                        list.Add(i);
                    }
                }
            }
        }

        return buckets.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>Entries that can match every typed word: the smallest bucket among the words, all entries for one-letter words.</summary>
    private IEnumerable<PlaceEntry> Candidates(string[] nameTokens)
    {
        int[]? best = null;
        foreach (var token in nameTokens)
        {
            if (token.Length < 2)
            {
                continue;
            }

            if (!prefixIndex.Value.TryGetValue(token[..Math.Min(3, token.Length)], out var bucket))
            {
                return [];
            }

            if (best is null || bucket.Length < best.Length)
            {
                best = bucket;
            }
        }

        return best is null ? Entries : best.Select(i => Entries[i]);
    }

    public IReadOnlyList<PlaceEntry> Entries { get; }

    // Words that are not part of a street name as stored ("ulica Nemanjina", "Nemanjina br. 4").
    private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal) { "ulica", "ul", "br", "broj", "bb", "kbr" };

    /// <summary>
    /// Places for what the driver typed. Understands, in this order of tries:
    /// "Novi Sad" / "Нови Сад" / "novi sad"; a part after a comma that narrows the place
    /// ("Bulevar oslobođenja, Novi Sad"); a country written anywhere at the end, with or
    /// without a comma ("Minhen Nemačka", "Sarajevo, BiH"), which keeps only places in that
    /// country; a country alone ("Nemačka": the country, then its largest cities); house
    /// numbers and words like "ulica" or "br." ("Knez Mihailova 5"), which the index does
    /// not have; and a town at the end without a comma ("Nemanjina Beograd").
    /// </summary>
    public IReadOnlyList<PlaceMatch> Search(string query, int limit = 8, double? nearLat = null, double? nearLon = null)
    {
        var parts = query.Split(',', 2);
        var nameTokens = Tokens(parts[0]);
        var contextTokens = parts.Length > 1 ? Tokens(parts[1]) : [];
        if (nameTokens.Length == 0)
        {
            return [];
        }

        // Country after the comma ("Kragujevac, Srbija") or as the last words ("Minhen Nemačka").
        string? country = null;
        if (contextTokens.Length > 0 && Countries.CodeForKey(string.Join(' ', contextTokens)) is { } contextCountry)
        {
            country = contextCountry;
            contextTokens = [];
        }
        else if (contextTokens.Length == 0)
        {
            for (var words = Math.Min(3, nameTokens.Length - 1); words >= 1 && country is null; words--)
            {
                if (Countries.CodeForKey(string.Join(' ', nameTokens[^words..])) is { } trailing)
                {
                    country = trailing;
                    nameTokens = nameTokens[..^words];
                }
            }
        }

        var results = new List<PlaceMatch>();

        // The country itself: "Nemačka" (also while typed, "nema"), then its largest cities.
        var fullKey = string.Join(' ', nameTokens);
        if (country is null && contextTokens.Length == 0)
        {
            foreach (var (key, code) in Countries.Keys.Where(k => k.Key == fullKey || (fullKey.Length >= 3 && k.Key.StartsWith(fullKey, StringComparison.Ordinal))).DistinctBy(k => k.Code))
            {
                if (Countries.Center(code) is { } center)
                {
                    var entry = PlaceEntry.Create(PlaceKind.Country, Countries.SerbianName(code), "država", center.Lat, center.Lon, 100_000_000);
                    results.Add(new PlaceMatch(entry, key == fullKey ? 1000 : 300, code));
                    if (key == fullKey)
                    {
                        results.AddRange(LargestCities(code, limit - 1));
                    }
                }
            }

            if (results.Count > 0 && Countries.CodeForKey(fullKey) is not null)
            {
                return results.Take(limit).ToList();
            }
        }

        var found = Find(nameTokens, contextTokens, country, nearLat, nearLon);
        var contextIgnored = false;

        // "Knez Mihailova 5", "ulica Nemanjina": house numbers and such words are not in the index.
        if (found.Count == 0)
        {
            var cleaned = nameTokens.Where(t => !FillerWords.Contains(t) && !IsHouseNumber(t)).ToArray();
            if (cleaned.Length > 0 && cleaned.Length < nameTokens.Length)
            {
                nameTokens = cleaned;
                found = Find(nameTokens, contextTokens, country, nearLat, nearLon);
            }
        }

        // "Nemanjina Beograd": the last word(s) as the place, without a comma.
        if (found.Count == 0 && contextTokens.Length == 0)
        {
            for (var words = 1; words <= Math.Min(2, nameTokens.Length - 1) && found.Count == 0; words++)
            {
                found = Find(nameTokens[..^words], nameTokens[^words..], country, nearLat, nearLon);
            }
        }

        // The part after the comma matched nothing ("Knez Mihailova, Beograd" when the street is
        // not in Belgrade): show the name elsewhere, marked, so the app can say so.
        if (found.Count == 0 && contextTokens.Length > 0)
        {
            found = Find(nameTokens, [], country, nearLat, nearLon);
            contextIgnored = found.Count > 0;
        }

        // One result per name, place and area: a border crossing is mapped once per direction,
        // a parking lot as a node and an area; villages of the same name stay apart.
        results.AddRange(found
            .OrderByDescending(match => match.Score)
            .DistinctBy(match => (match.Entry.Key, match.Entry.ContextKey, Math.Round(match.Entry.Lat * 20), Math.Round(match.Entry.Lon * 20)))
            .Take(limit)
            .Select(match => match with { CountryCode = country ?? Countries.CodeAt(match.Entry.Lat, match.Entry.Lon), ContextIgnored = contextIgnored }));

        return results.OrderByDescending(match => match.Score).Take(limit).ToList();
    }

    private static bool IsHouseNumber(string token)
        => token.Length is > 0 and <= 5 && char.IsDigit(token[0]) && token.All(char.IsLetterOrDigit) && token.Count(char.IsLetter) <= 1;

    private List<PlaceMatch> Find(string[] nameTokens, string[] contextTokens, string? country, double? nearLat, double? nearLon)
    {
        if (nameTokens.Length == 0)
        {
            return [];
        }

        var matches = Match(nameTokens, contextTokens, country, nearLat, nearLon);

        // Serbian name of a foreign city ("Budimpešta", "Beč"): the map data has the local name
        // (Budapest, Wien). Those cities and towns come first, above a village of the same name.
        foreach (var local in PlaceAliases.LocalNamesFor(string.Join(' ', nameTokens)))
        {
            matches.AddRange(Match(Tokens(local), [], country, nearLat, nearLon)
                .Where(match => match.Entry.Kind is PlaceKind.City or PlaceKind.Town && match.Entry.Key == TextNormalizer.Key(local))
                .Select(match => match with { Score = match.Score + 120 }));
        }

        return matches;
    }

    private IEnumerable<PlaceMatch> LargestCities(string country, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        return Entries
            .Where(entry => entry.Kind is PlaceKind.City or PlaceKind.Town)
            .OrderByDescending(entry => entry.Importance)
            .Where(entry => Countries.CodeAt(entry.Lat, entry.Lon) == country)
            .Take(count)
            .Select((entry, i) => new PlaceMatch(entry, 900 - i, country));
    }

    private List<PlaceMatch> Match(string[] nameTokens, string[] contextTokens, string? country, double? nearLat, double? nearLon)
    {
        var fullKey = string.Join(' ', nameTokens);
        var matches = new List<PlaceMatch>();

        foreach (var entry in Candidates(nameTokens))
        {
            if (!AllPrefixes(entry.Key, nameTokens))
            {
                continue;
            }

            if (contextTokens.Length > 0 && !AllPrefixes(entry.ContextKey, contextTokens))
            {
                continue;
            }

            if (country is not null && Countries.CodeAt(entry.Lat, entry.Lon) != country)
            {
                continue;
            }

            var score = 0.0;
            if (entry.Key == fullKey)
            {
                score += 100;
            }
            else if (entry.Key.StartsWith(fullKey, StringComparison.Ordinal))
            {
                score += 40;
            }

            score += entry.Kind switch
            {
                PlaceKind.City => 60,
                PlaceKind.Town => 45,
                PlaceKind.Village => 20,
                PlaceKind.Suburb => 15,
                PlaceKind.Hamlet => 5,
                PlaceKind.BorderCrossing => 30,
                _ => 10,
            };

            score += Math.Log10(Math.Max(entry.Importance, 1)) * 5;

            if (nearLat is { } lat && nearLon is { } lon)
            {
                // Closer results first among similar matches (within ~100 km matters).
                var km = Math.Sqrt(Math.Pow((entry.Lat - lat) * 111, 2) + Math.Pow((entry.Lon - lon) * 78, 2));
                score -= Math.Min(km, 300) / 10;
            }

            matches.Add(new PlaceMatch(entry, score));
        }

        return matches;
    }

    private static string[] Tokens(string text)
        => TextNormalizer.Key(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool AllPrefixes(string key, string[] tokens)
    {
        foreach (var token in tokens)
        {
            var found = false;
            var start = 0;
            while (start <= key.Length - token.Length)
            {
                var index = key.IndexOf(token, start, StringComparison.Ordinal);
                if (index < 0)
                {
                    break;
                }

                if (index == 0 || key[index - 1] == ' ')
                {
                    found = true;
                    break;
                }

                start = index + 1;
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(Entries.Count);
        foreach (var entry in Entries)
        {
            writer.Write((byte)entry.Kind);
            writer.Write(entry.Name);
            writer.Write(entry.Context);
            writer.Write((int)Math.Round(entry.Lat * 1e6));
            writer.Write((int)Math.Round(entry.Lon * 1e6));
            writer.Write(entry.Importance);
            // Search keys stored so the phone does not normalise ~100k names on load.
            writer.Write(entry.Key);
            writer.Write(entry.ContextKey);
        }
    }

    public static PlaceIndex Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual(Magic))
        {
            throw new InvalidDataException("Nije ProMap indeks mesta.");
        }

        var version = reader.ReadInt32();
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"Nepodržana verzija indeksa mesta: {version}.");
        }

        var count = reader.ReadInt32();
        var entries = new List<PlaceEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var kind = (PlaceKind)reader.ReadByte();
            var name = reader.ReadString();
            var context = reader.ReadString();
            var lat = reader.ReadInt32() / 1e6;
            var lon = reader.ReadInt32() / 1e6;
            var importance = reader.ReadInt32();
            var key = reader.ReadString();
            var contextKey = reader.ReadString();
            entries.Add(new PlaceEntry(kind, name, context, lat, lon, importance, key, contextKey));
        }

        return new PlaceIndex(entries);
    }
}
