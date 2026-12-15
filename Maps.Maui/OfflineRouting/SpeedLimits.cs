namespace ProMapCargo.OfflineRouting;

/// <summary>Speed limit changes along a route, shared by the phone's router and the server.</summary>
public static class SpeedLimits
{
    // A stretch without a posted limit shorter than this keeps the limit before it (a junction,
    // a bridge mapped apart), so the sign does not flick to the truck's maximum in town.
    public const double UnknownBridgeMeters = 500;

    /// <summary>From (length, km/h) pieces in driving order: (distance from start, km/h) where the limit changes.</summary>
    public static List<SpeedLimitSpan> Spans(IEnumerable<(double Length, int Kmh)> pieces)
    {
        var raw = new List<(double From, double Length, int Kmh)>();
        var along = 0.0;
        foreach (var (length, kmh) in pieces)
        {
            if (raw.Count > 0 && raw[^1].Kmh == kmh)
            {
                raw[^1] = (raw[^1].From, raw[^1].Length + length, kmh);
            }
            else
            {
                raw.Add((along, length, kmh));
            }

            along += length;
        }

        var spans = new List<SpeedLimitSpan>();
        foreach (var (from, length, kmh) in raw)
        {
            var effective = kmh == 0 && length < UnknownBridgeMeters && spans.Count > 0 ? spans[^1].Kmh : kmh;
            if (spans.Count == 0 || spans[^1].Kmh != effective)
            {
                spans.Add(new SpeedLimitSpan(from, effective));
            }
        }

        return spans;
    }
}
