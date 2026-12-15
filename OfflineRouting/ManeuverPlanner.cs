namespace ProMapCargo.OfflineRouting;

/// <summary>One stretch of road on a route, in driving order (a graph road or a server edge).</summary>
/// <param name="Points">Geometry in driving direction.</param>
/// <param name="RoadClass">Road class code (<see cref="RoadClasses"/>); 0 when unknown.</param>
/// <param name="Roundabout">The road is part of a roundabout (needs that flag in the data; false when unknown).</param>
/// <param name="Lanes">OSM turn:lanes of the road in driving direction ("left|through|right"), null when unknown.</param>
/// <param name="Destination">Signposted destination of the road ("A1 · Beograd"), mostly on ramps.</param>
/// <param name="ExitRef">Exit number of the motorway junction where the road starts.</param>
/// <param name="StartHasExit">A road leaves the ring where this roundabout piece starts (an exit to count); true when unknown.</param>
public sealed record RouteLeg(
    IReadOnlyList<(double Lat, double Lon)> Points,
    double LengthMeters,
    string? Name,
    string? Ref,
    byte RoadClass,
    bool Roundabout = false,
    string? Lanes = null,
    string? Destination = null,
    string? ExitRef = null,
    bool StartHasExit = true);

/// <summary>Road class codes shared by the bundle builder, the phone and the server.</summary>
public static class RoadClasses
{
    public const byte Motorway = 1, MotorwayLink = 2, Trunk = 3, TrunkLink = 4, Primary = 5, PrimaryLink = 6,
        Secondary = 7, SecondaryLink = 8, Tertiary = 9, Unclassified = 10, Residential = 11, LivingStreet = 12,
        Service = 13, Ferry = 20;

    /// <summary>OSM highway value to class code (same table as the bundle builder).</summary>
    public static byte FromHighway(string? highway) => highway?.ToLowerInvariant() switch
    {
        "motorway" => Motorway,
        "motorway_link" => MotorwayLink,
        "trunk" => Trunk,
        "trunk_link" => TrunkLink,
        "primary" => Primary,
        "primary_link" => PrimaryLink,
        "secondary" => Secondary,
        "secondary_link" => SecondaryLink,
        "tertiary" => Tertiary,
        "unclassified" => Unclassified,
        "residential" => Residential,
        "living_street" => LivingStreet,
        "service" => Service,
        "ferry" => Ferry,
        _ => 0,
    };

    public static bool IsHighway(byte c) => c is Motorway or Trunk;

    /// <summary>Every *_link: ramps and slip roads.</summary>
    public static bool IsLink(byte c) => c is MotorwayLink or TrunkLink or PrimaryLink or SecondaryLink;
}

/// <summary>
/// Turns a route (its legs in driving order) into the decision points a truck driver needs,
/// like a dedicated truck navigator: one step per real choice. Straight-on stretches (also
/// where only the street name changes) fold into the step before; leaving or joining a
/// motorway/expressway is always a step of its own, announced where the ramp starts and
/// towards the road it leads to; junctions a few metres apart (dual carriageways, a turn
/// drawn as two short pieces) are one maneuver. Types: depart, continue, slight-left/right,
/// left/right, sharp-left/right, uturn, roundabout, arrive (what the app and the web map draw).
/// </summary>
public static class ManeuverPlanner
{
    // Turn angle is measured over this much road on each side of the junction: OSM ways have
    // points a few metres apart at junctions, and the first two of them gave random angles.
    private const double TangentMeters = 25;

    // Maneuvers closer than this along the route are one decision.
    private const double ClusterMeters = 40;

    private readonly record struct Kind(string Type, string Phrase, bool Exit);

    public static List<OfflineManeuver> Plan(IReadOnlyList<RouteLeg> legs, (double Lat, double Lon) end)
    {
        var steps = new List<OfflineManeuver>();
        var cumulative = 0.0;
        var previousLeg = -1;
        // The last step: the leg it starts on and the leg before it (for merging a cluster).
        var stepLeg = -1;
        var stepFromLeg = -1;
        // Roundabout being driven: where it was entered and how many exits were passed.
        var roundaboutStep = -1;
        var roundaboutExits = 0;

        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var length = leg.LengthMeters;
            // Zero-length legs (snapped exactly onto a junction) carry no direction.
            if (leg.Points.Count < 2 || length < 0.5)
            {
                cumulative += length;
                continue;
            }

            if (previousLeg < 0)
            {
                steps.Add(new OfflineManeuver(steps.Count, "depart", Instruction("depart", leg.Name, leg.Ref, null, null), length, cumulative,
                    leg.Points[0].Lat, leg.Points[0].Lon, leg.Name, leg.Ref));
                previousLeg = i;
                cumulative += length;
                continue;
            }

            var from = legs[previousLeg];

            // Roundabouts (only when the data marks them): one step "izađite na N. izlazu".
            if (leg.Roundabout)
            {
                if (!from.Roundabout)
                {
                    roundaboutStep = steps.Count;
                    roundaboutExits = 0;
                    steps.Add(new OfflineManeuver(steps.Count, "roundabout", "Uđite u kružni tok", length, cumulative,
                        leg.Points[0].Lat, leg.Points[0].Lon, leg.Name, leg.Ref));
                }
                else
                {
                    // Each new piece of the ring starts at a junction; it is an exit passed when
                    // a road leaves the ring there (not where a road only enters it).
                    if (leg.StartHasExit)
                    {
                        roundaboutExits++;
                    }

                    var last = steps[^1];
                    steps[^1] = last with { DistanceFromPreviousMeters = last.DistanceFromPreviousMeters + length };
                }

                previousLeg = i;
                cumulative += length;
                continue;
            }

            if (from.Roundabout && roundaboutStep >= 0 && roundaboutStep < steps.Count)
            {
                var exit = roundaboutExits + 1;
                var entered = steps[roundaboutStep];
                var road = RoadText(leg.Name, leg.Ref);
                steps[roundaboutStep] = entered with
                {
                    Instruction = $"Na kružnom toku izađite na {exit}. izlazu{(road is null ? string.Empty : $" na {road}")}",
                    RoundaboutExit = exit,
                    DistanceFromPreviousMeters = entered.DistanceFromPreviousMeters + length,
                    RoadName = leg.Name,
                    RoadRef = leg.Ref,
                };
                roundaboutStep = -1;
                stepLeg = -1;
                previousLeg = i;
                cumulative += length;
                continue;
            }

            var kind = Classify(from, leg, TurnAngle(legs, i, i));

            // A cluster of junctions is judged from the road before the first of them to the
            // road after the last, at the position of the first.
            if (kind is not null && stepLeg > 0 && steps.Count > 1 && steps[^1].Type is not ("depart" or "roundabout") &&
                cumulative - steps[^1].DistanceFromStartMeters < ClusterMeters)
            {
                var first = steps[^1];
                var merged = Classify(legs[stepFromLeg], leg, TurnAngle(legs, stepLeg, i));
                steps.RemoveAt(steps.Count - 1);
                if (merged is null)
                {
                    var before = steps[^1];
                    steps[^1] = before with { DistanceFromPreviousMeters = before.DistanceFromPreviousMeters + first.DistanceFromPreviousMeters + length };
                    stepLeg = -1;
                }
                else
                {
                    steps.Add(Step(merged.Value, steps.Count, legs, i, stepFromLeg, first.DistanceFromPreviousMeters + length,
                        first.DistanceFromStartMeters, first.Latitude, first.Longitude));
                }

                previousLeg = i;
                cumulative += length;
                continue;
            }

            if (kind is null)
            {
                // Straight on: the step before gets longer.
                var last = steps[^1];
                steps[^1] = last with { DistanceFromPreviousMeters = last.DistanceFromPreviousMeters + length };
            }
            else
            {
                steps.Add(Step(kind.Value, steps.Count, legs, i, previousLeg, length, cumulative, leg.Points[0].Lat, leg.Points[0].Lon));
                stepLeg = i;
                stepFromLeg = previousLeg;
            }

            previousLeg = i;
            cumulative += length;
        }

        steps.Add(new OfflineManeuver(steps.Count, "arrive", "Stigli ste na odredište", 0, cumulative, end.Lat, end.Lon, null, null));
        return steps.Select((step, index) => step with { Index = index }).ToList();
    }

    private static OfflineManeuver Step(Kind kind, int index, IReadOnlyList<RouteLeg> legs, int leg, int arrivingLeg,
        double length, double fromStart, double lat, double lon)
    {
        var road = legs[leg];
        // Exits: the signposted destination ("Beograd, Niš") is what the driver looks for,
        // else the road the ramp leads to; the exit number in front ("izlaz 12").
        var toward = kind.Exit || kind.Phrase.StartsWith("keep", StringComparison.Ordinal)
            ? CleanDestination(road.Destination) ?? (kind.Exit ? RoadAfterLinks(legs, leg) : null)
            : null;
        var phrase = kind.Phrase == "turn" ? kind.Type : kind.Phrase;
        var instruction = Instruction(phrase, road.Name, road.Ref, toward, null);
        if (kind.Exit && !string.IsNullOrWhiteSpace(road.ExitRef))
        {
            instruction = instruction.Replace("Izađite desno", $"Izađite desno (izlaz {road.ExitRef})")
                .Replace("Izađite levo", $"Izađite levo (izlaz {road.ExitRef})");
        }

        return new OfflineManeuver(index, kind.Type, instruction, length, fromStart, lat, lon, road.Name, road.Ref)
        {
            // Lanes are painted before the junction: those of the road arriving at it.
            Lanes = arrivingLeg >= 0 ? legs[arrivingLeg].Lanes : null,
            Destination = toward,
            ExitRef = kind.Exit ? road.ExitRef : null,
        };
    }

    /// <summary>
    /// Signposted destination for display: bilingual signs ("Инђија / Inđija") give one name,
    /// in Serbian Latin, and a name is listed once ("126 · Inđija, Stari Slankamen").
    /// </summary>
    public static string? CleanDestination(string? destination)
    {
        if (string.IsNullOrWhiteSpace(destination))
        {
            return null;
        }

        var groups = destination.Split(" · ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(group =>
            {
                var names = group.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(name => name.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Select(TextNormalizer.ToSerbianLatin)
                        .OrderByDescending(part => part.Any(c => c is 'č' or 'ć' or 'š' or 'ž' or 'đ' or 'Č' or 'Ć' or 'Š' or 'Ž' or 'Đ'))
                        .FirstOrDefault() ?? name)
                    .DistinctBy(TextNormalizer.Key);
                return string.Join(", ", names);
            })
            .Where(group => group.Length > 0)
            .ToList();
        return groups.Count == 0 ? null : string.Join(" · ", groups);
    }

    /// <summary>Kind of maneuver from the road classes and the turn angle (degrees, + = right); null when the route simply goes on.</summary>
    private static Kind? Classify(RouteLeg from, RouteLeg to, double delta)
    {
        var side = delta >= 0 ? "right" : "left";
        var abs = Math.Abs(delta);

        // Leaving a motorway/expressway onto its ramp: always announced, also when the ramp
        // leaves at 5 degrees.
        if (RoadClasses.IsHighway(from.RoadClass) && RoadClasses.IsLink(to.RoadClass))
        {
            return new Kind($"slight-{side}", $"exit-{side}", true);
        }

        // Joining it from the ramp.
        if (RoadClasses.IsLink(from.RoadClass) && RoadClasses.IsHighway(to.RoadClass))
        {
            return abs >= 45 ? new Kind(Turn(delta), "turn", false) : new Kind("continue", "merge", false);
        }

        // Motorway to another motorway with a different number (interchange split).
        if (RoadClasses.IsHighway(from.RoadClass) && RoadClasses.IsHighway(to.RoadClass) && !SameRoad(from, to) && abs < 45)
        {
            return abs < 5 ? new Kind("continue", "follow", false) : new Kind($"slight-{side}", $"keep-{side}", false);
        }

        // Along a ramp: ramps curve and other ramps join them, which is not a decision for
        // the driver. Without lane/destination data a fork cannot be told from a join, so
        // only a real turn is announced.
        if (RoadClasses.IsLink(from.RoadClass) && RoadClasses.IsLink(to.RoadClass))
        {
            return abs >= 60 ? new Kind(Turn(delta), "turn", false) : null;
        }

        // The same road bending through a junction is not a turn.
        if (SameRoad(from, to) && abs < 50)
        {
            return null;
        }

        return abs < 20 ? null : new Kind(Turn(delta), "turn", false);
    }

    private static string Turn(double delta)
    {
        var abs = Math.Abs(delta);
        var side = delta >= 0 ? "right" : "left";
        return abs switch
        {
            < 45 => $"slight-{side}",
            < 135 => side,
            < 165 => $"sharp-{side}",
            _ => "uturn",
        };
    }

    private static bool SameRoad(RouteLeg a, RouteLeg b)
    {
        if (!string.IsNullOrWhiteSpace(a.Ref) && !string.IsNullOrWhiteSpace(b.Ref))
        {
            return string.Equals(a.Ref, b.Ref, StringComparison.OrdinalIgnoreCase);
        }

        return !string.IsNullOrWhiteSpace(a.Name) && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Number or name of the first road after the ramps that start at leg <paramref name="index"/>.</summary>
    private static string? RoadAfterLinks(IReadOnlyList<RouteLeg> legs, int index)
    {
        for (var j = index; j < legs.Count; j++)
        {
            if (RoadClasses.IsLink(legs[j].RoadClass))
            {
                continue;
            }

            return !string.IsNullOrWhiteSpace(legs[j].Ref) ? legs[j].Ref : legs[j].Name;
        }

        return null;
    }

    /// <summary>
    /// Angle (+ = right) between the road arriving at the start of leg <paramref name="arriveLeg"/>
    /// and the road leaving from the start of leg <paramref name="departLeg"/> (the same leg for a
    /// single junction, a later one for a cluster of junctions).
    /// </summary>
    private static double TurnAngle(IReadOnlyList<RouteLeg> legs, int arriveLeg, int departLeg)
    {
        // Arriving: the last TangentMeters before the junction (may span several short legs).
        var arrival = legs[arriveLeg].Points[0];
        var back = arrival;
        var travelled = 0.0;
        for (var j = arriveLeg - 1; j >= 0 && travelled < TangentMeters; j--)
        {
            var points = legs[j].Points;
            for (var k = points.Count - 1; k >= 0 && travelled < TangentMeters; k--)
            {
                travelled += Distance(back, points[k]);
                back = points[k];
            }
        }

        // Leaving: the first TangentMeters after it.
        var departure = legs[departLeg].Points[0];
        var ahead = departure;
        travelled = 0;
        for (var j = departLeg; j < legs.Count && travelled < TangentMeters; j++)
        {
            foreach (var point in legs[j].Points)
            {
                travelled += Distance(ahead, point);
                ahead = point;
                if (travelled >= TangentMeters) break;
            }
        }

        if (Distance(back, arrival) < 1 || Distance(departure, ahead) < 1)
        {
            return 0;
        }

        return ((Heading(departure, ahead) - Heading(back, arrival) + 540) % 360) - 180;
    }

    private static string? RoadText(string? name, string? reference)
        => !string.IsNullOrWhiteSpace(reference) && !string.IsNullOrWhiteSpace(name)
            ? $"{reference} ({name})"
            : string.IsNullOrWhiteSpace(name) ? (string.IsNullOrWhiteSpace(reference) ? null : reference) : name;

    private static string Instruction(string phrase, string? name, string? reference, string? toward, int? exit)
    {
        var road = RoadText(name, reference);
        var on = road is null ? string.Empty : $" na {road}";
        var to = string.IsNullOrWhiteSpace(toward) ? string.Empty : $" ka {toward}";
        var keepTo = road is null ? string.Empty : $" ka {road}";
        return phrase switch
        {
            "depart" => $"Krenite{on}",
            "exit-right" => $"Izađite desno{to}",
            "exit-left" => $"Izađite levo{to}",
            "merge" => road is null ? "Uključite se na autoput" : $"Uključite se na {road}",
            "keep-right" => $"Držite se desno{(to.Length > 0 ? to : keepTo)}",
            "keep-left" => $"Držite se levo{(to.Length > 0 ? to : keepTo)}",
            "left" => $"Skrenite levo{on}",
            "right" => $"Skrenite desno{on}",
            "slight-left" => $"Blago levo{on}",
            "slight-right" => $"Blago desno{on}",
            "sharp-left" => $"Oštro levo{on}",
            "sharp-right" => $"Oštro desno{on}",
            "uturn" => $"Okrenite se polukružno{on}",
            _ => road is null ? "Nastavite pravo" : $"Nastavite na {road}",
        };
    }

    private static double Distance((double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        var lat = (a.Lat + b.Lat) / 2 * Math.PI / 180;
        var dx = (b.Lon - a.Lon) * 111_320 * Math.Cos(lat);
        var dy = (b.Lat - a.Lat) * 110_540;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double Heading((double Lat, double Lon) a, (double Lat, double Lon) b)
    {
        var d = (b.Lon - a.Lon) * Math.PI / 180;
        var p1 = a.Lat * Math.PI / 180;
        var p2 = b.Lat * Math.PI / 180;
        return (Math.Atan2(Math.Sin(d) * Math.Cos(p2), Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(d)) * 180 / Math.PI + 360) % 360;
    }
}
