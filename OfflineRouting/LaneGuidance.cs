namespace ProMapCargo.OfflineRouting;

/// <summary>One lane before a maneuver: its arrow and whether it leads where the route goes.</summary>
public sealed record Lane(string Arrow, bool Recommended);

/// <summary>
/// Lane guidance from OSM turn:lanes ("left|through|through;right", lanes from left to right)
/// and the maneuver type: the lanes the driver may use are marked, like a truck navigator's
/// lane bar. Nothing is invented: without turn:lanes there are no lanes.
/// </summary>
public static class LaneGuidance
{
    public static IReadOnlyList<Lane> For(string? turnLanes, string maneuverType)
    {
        if (string.IsNullOrWhiteSpace(turnLanes))
        {
            return [];
        }

        var lanes = turnLanes.Split('|');
        if (lanes.Length is < 2 or > 8)
        {
            return [];
        }

        var wanted = Wanted(maneuverType.Trim().ToLowerInvariant());
        var result = lanes
            .Select(lane => lane.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(values => values.Length == 0 ? ["through"] : values.Select(v => v == "none" ? "through" : v).ToArray())
            .Select(values => new Lane(Arrow(values), values.Any(wanted.Contains)))
            .ToList();

        // No lane matches the maneuver (tagging mismatch): show none rather than a wrong advice.
        return result.Any(lane => lane.Recommended) ? result : [];
    }

    private static HashSet<string> Wanted(string type) => type switch
    {
        "left" => ["left", "sharp_left"],
        "sharp-left" => ["sharp_left", "left"],
        "slight-left" => ["slight_left", "left", "merge_to_left"],
        "right" => ["right", "sharp_right"],
        "sharp-right" => ["sharp_right", "right"],
        "slight-right" => ["slight_right", "right", "merge_to_right"],
        "uturn" => ["reverse", "left"],
        _ => ["through", "merge_to_left", "merge_to_right"],
    };

    // The lane's main arrow (a lane for "through;right" shows both).
    private static string Arrow(string[] values) => string.Concat(values.Select(v => v switch
    {
        "left" => "←",
        "sharp_left" => "↙",
        "slight_left" => "↖",
        "right" => "→",
        "sharp_right" => "↘",
        "slight_right" => "↗",
        "reverse" => "↶",
        "merge_to_left" => "↖",
        "merge_to_right" => "↗",
        _ => "↑",
    }).Distinct());
}
