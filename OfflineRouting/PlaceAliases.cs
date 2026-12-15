namespace ProMapCargo.OfflineRouting;

/// <summary>
/// Serbian names of foreign cities a driver types ("Budimpešta", "Beč", "Minhen") and the local
/// name the map data uses (OSM "name": Budapest, Wien, München). The place index has only the
/// local names, so without this "Budimpešta" found nothing and "Beč" found a village.
/// Keys and values are compared as TextNormalizer keys (no case, no diacritics).
/// </summary>
public static class PlaceAliases
{
    private static readonly (string Serbian, string Local)[] Names =
    [
        // Hungary
        ("Budimpešta", "Budapest"), ("Segedin", "Szeged"), ("Pečuj", "Pécs"), ("Debrecin", "Debrecen"),
        ("Kečkemet", "Kecskemét"), ("Đer", "Győr"), ("Šopron", "Sopron"), ("Mohač", "Mohács"), ("Baja", "Baja"),
        // Austria
        ("Beč", "Wien"), ("Grac", "Graz"), ("Linc", "Linz"), ("Salcburg", "Salzburg"), ("Insbruk", "Innsbruck"),
        ("Klagenfurt", "Klagenfurt am Wörthersee"), ("Vels", "Wels"),
        // Germany
        ("Minhen", "München"), ("Nirnberg", "Nürnberg"), ("Štutgart", "Stuttgart"), ("Keln", "Köln"),
        ("Diseldorf", "Düsseldorf"), ("Lajpcig", "Leipzig"), ("Drezden", "Dresden"), ("Hanover", "Hannover"),
        ("Frankfurt na Majni", "Frankfurt am Main"), ("Regensburg", "Regensburg"), ("Augsburg", "Augsburg"),
        // Czechia, Slovakia, Poland
        ("Prag", "Praha"), ("Plzenj", "Plzeň"), ("Bratislava", "Bratislava"), ("Košice", "Košice"),
        ("Varšava", "Warszawa"), ("Krakov", "Kraków"), ("Vroclav", "Wrocław"), ("Poznanj", "Poznań"),
        ("Gdanjsk", "Gdańsk"), ("Lođ", "Łódź"), ("Katovice", "Katowice"),
        // Romania, Bulgaria, Greece, Turkey
        ("Temišvar", "Timișoara"), ("Bukurešt", "București"), ("Kluž", "Cluj-Napoca"), ("Brašov", "Brașov"),
        ("Arad", "Arad"), ("Krajova", "Craiova"), ("Sofija", "София"), ("Plovdiv", "Пловдив"), ("Vidin", "Видин"),
        ("Solun", "Θεσσαλονίκη"), ("Atina", "Αθήνα"), ("Istanbul", "İstanbul"), ("Carigrad", "İstanbul"),
        // Italy, Switzerland, France, Benelux
        ("Trst", "Trieste"), ("Venecija", "Venezia"), ("Milano", "Milano"), ("Rim", "Roma"), ("Đenova", "Genova"),
        ("Torino", "Torino"), ("Firenca", "Firenze"), ("Napulj", "Napoli"), ("Cirih", "Zürich"), ("Ženeva", "Genève"),
        ("Bazel", "Basel"), ("Pariz", "Paris"), ("Lion", "Lyon"), ("Brisel", "Bruxelles - Brussel"),
        ("Antverpen", "Antwerpen"), ("Roterdam", "Rotterdam"), ("Hag", "Den Haag"),
        // Former Yugoslavia and neighbours with a different local form
        ("Skoplje", "Скопје"), ("Ohrid", "Охрид"), ("Bitolj", "Битола"), ("Kumanovo", "Куманово"),
        ("Drač", "Durrës"), ("Skadar", "Shkodër"), ("Tirana", "Tiranë"), ("Priština", "Prishtinë"),
        ("Kijev", "Київ"), ("Lavov", "Львів"), ("Odesa", "Одеса"),
    ];

    private static readonly (string SerbianKey, string LocalName)[] Keys =
        Names.Select(n => (TextNormalizer.Key(n.Serbian), n.Local)).ToArray();

    /// <summary>
    /// Local names for what the driver typed so far: the whole name ("budimpesta") or the start
    /// of one ("budimp", at least 4 letters, so short words do not pull in cities).
    /// </summary>
    public static IReadOnlyList<string> LocalNamesFor(string typedKey)
    {
        if (typedKey.Length < 3)
        {
            return [];
        }

        return Keys
            .Where(k => k.SerbianKey == typedKey || (typedKey.Length >= 4 && k.SerbianKey.StartsWith(typedKey, StringComparison.Ordinal)))
            .Where(k => TextNormalizer.Key(k.LocalName) != typedKey)
            .Select(k => k.LocalName)
            .Distinct()
            .ToList();
    }
}
