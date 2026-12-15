namespace ProMapCargo.OfflineRouting;

public sealed record OfflineManeuver(
    int Index,
    string Type,
    string Instruction,
    double DistanceFromPreviousMeters,
    double DistanceFromStartMeters,
    double Latitude,
    double Longitude,
    string? RoadName,
    string? RoadRef,
    int? RoundaboutExit = null)
{
    /// <summary>OSM turn:lanes before the maneuver in driving direction, null when the package has none.</summary>
    public string? Lanes { get; init; }

    /// <summary>Signposted destination of an exit or fork ("Beograd, Niš").</summary>
    public string? Destination { get; init; }

    /// <summary>Motorway exit number.</summary>
    public string? ExitRef { get; init; }
}

/// <summary>Posted truck speed limit from a distance along the route on (km/h).</summary>
public sealed record SpeedLimitSpan(double FromMeters, int Kmh);

public sealed record OfflineRoute(
    double DistanceMeters,
    double DurationSeconds,
    IReadOnlyList<(double Lat, double Lon)> Points,
    IReadOnlyList<OfflineManeuver> Maneuvers,
    string StartSnap,
    string EndSnap,
    int SettledNodes,
    IReadOnlyList<OfflineLimitViolation> Violations)
{
    /// <summary>Speed limits along the route (packages with guidance data only; empty otherwise).</summary>
    public IReadOnlyList<SpeedLimitSpan> SpeedLimits { get; init; } = [];
}

/// <summary>Truck size and weight to check a route against (metres, tonnes).</summary>
public sealed record TruckDimensions(double HeightMeters, double WidthMeters, double LengthMeters, double WeightTons);

/// <summary>A road on the route whose posted limit the truck exceeds.</summary>
public sealed record OfflineLimitViolation(string Road, string Type, double Limit, double Latitude, double Longitude);

/// <summary>
/// Truck routing on the phone over a <see cref="GraphBundle"/>: snaps start and
/// destination to the nearest drivable road, runs a bidirectional Contraction
/// Hierarchies search and turns the result into geometry and Serbian maneuvers
/// (same rules as the server's PostGIS router). One instance is not thread-safe.
/// </summary>
public sealed class OfflineRouter
{
    private const double MaxSnapMeters = 3000;

    private readonly GraphBundle graph;
    private readonly int[] forwardDistance;
    private readonly int[] backwardDistance;
    private readonly int[] forwardParentArc;
    private readonly int[] backwardParentArc;
    private readonly int[] forwardParentNode;
    private readonly int[] backwardParentNode;
    private readonly List<int> touched = [];
    private readonly List<(int Lat, int Lon)> pointBuffer = [];
    private TruckDimensions? currentTruck;
    private Dictionary<int, int>? limitIndex;

    public OfflineRouter(GraphBundle graph)
    {
        this.graph = graph;
        var n = graph.NodeCount;
        forwardDistance = new int[n];
        backwardDistance = new int[n];
        forwardParentArc = new int[n];
        backwardParentArc = new int[n];
        forwardParentNode = new int[n];
        backwardParentNode = new int[n];
        Array.Fill(forwardDistance, int.MaxValue);
        Array.Fill(backwardDistance, int.MaxValue);
    }

    public GraphBundle Graph => graph;

    public OfflineRoute? Route(double startLat, double startLon, double destinationLat, double destinationLon, TruckDimensions? truck = null)
    {
        currentTruck = truck;

        // The nearest road may be a dead end in the driving direction (or a one-way the
        // wrong way); try the few nearest roads at each end before giving up.
        var starts = SnapCandidates(startLat, startLon, 3);
        var ends = SnapCandidates(destinationLat, destinationLon, 3);
        foreach (var start in starts)
        {
            foreach (var end in ends)
            {
                if (RouteBetween(start, end) is { } route)
                {
                    return route;
                }
            }
        }

        return null;
    }

    private OfflineRoute? RouteBetween(SnapPoint? start, SnapPoint? end)
    {
        if (start is null || end is null)
        {
            return null;
        }

        var (sources, targets) = (EntryNodes(start.Value), ExitNodes(end.Value));
        var best = Search(sources, targets, out var meeting, out var settled);

        // Start and destination on the same road segment, reachable directly.
        var direct = DirectCost(start.Value, end.Value);
        if (direct is { } directCost && directCost <= best)
        {
            ResetSearch();
            return Build(start.Value, end.Value, null, settled);
        }

        if (meeting < 0)
        {
            ResetSearch();
            return null;
        }

        var arcs = CollectPath(meeting, out var firstNode, out var lastNode);
        ResetSearch();

        var traversals = new List<(int Road, bool Backward)>();
        foreach (var arc in arcs)
        {
            Unpack(arc, traversals);
        }

        return Build(start.Value, end.Value, (traversals, firstNode, lastNode), settled);
    }

    // ---- Snapping ----

    public readonly record struct SnapPoint(int Road, double Along, double Length, double Lat, double Lon, double DistanceMeters);

    public SnapPoint? Snap(double lat, double lon) => SnapCandidates(lat, lon, 1).FirstOrDefault();

    /// <summary>The nearest drivable roads (distinct), closest first, within the snap limit.</summary>
    public List<SnapPoint?> SnapCandidates(double lat, double lon, int count)
    {
        var found = new List<SnapPoint>();
        var cellRow = (int)Math.Floor((lat - graph.GridMinLat) / graph.GridCellDegrees);
        var cellCol = (int)Math.Floor((lon - graph.GridMinLon) / graph.GridCellDegrees);
        var seen = new HashSet<int>();

        for (var ring = 0; ring <= 30; ring++)
        {
            for (var row = cellRow - ring; row <= cellRow + ring; row++)
            {
                for (var col = cellCol - ring; col <= cellCol + ring; col++)
                {
                    if (Math.Max(Math.Abs(row - cellRow), Math.Abs(col - cellCol)) != ring ||
                        row < 0 || col < 0 || row >= graph.GridRows || col >= graph.GridColumns)
                    {
                        continue;
                    }

                    var cell = row * graph.GridColumns + col;
                    for (var i = graph.GridOffsets[cell]; i < graph.GridOffsets[cell + 1]; i++)
                    {
                        var road = graph.GridRoads[i];
                        if (seen.Add(road))
                        {
                            found.Add(ProjectOnRoad(road, lat, lon));
                        }
                    }
                }
            }

            // Stop once enough roads are known that nothing in an unvisited ring can be closer.
            var ringMeters = ring * graph.GridCellDegrees * 111_000 * Math.Cos(lat * Math.PI / 180);
            if (found.Count >= count && found.OrderBy(f => f.DistanceMeters).ElementAt(count - 1).DistanceMeters < ringMeters)
            {
                break;
            }
        }

        return found
            .Where(f => f.DistanceMeters <= MaxSnapMeters)
            .OrderBy(f => f.DistanceMeters)
            .Take(count)
            .Select(f => (SnapPoint?)f)
            .ToList();
    }

    private SnapPoint ProjectOnRoad(int road, double lat, double lon)
    {
        graph.ReadRoadPoints(road, pointBuffer);
        var cosLat = Math.Cos(lat * Math.PI / 180);
        var bestDistance = double.MaxValue;
        var bestAlong = 0.0;
        double bestLat = lat, bestLon = lon;
        var along = 0.0;

        for (var i = 0; i < pointBuffer.Count - 1; i++)
        {
            var (aLat, aLon) = (pointBuffer[i].Lat / 1e6, pointBuffer[i].Lon / 1e6);
            var (bLat, bLon) = (pointBuffer[i + 1].Lat / 1e6, pointBuffer[i + 1].Lon / 1e6);

            // Local metric plane around the query point.
            var ax = (aLon - lon) * 111_320 * cosLat;
            var ay = (aLat - lat) * 110_540;
            var bx = (bLon - lon) * 111_320 * cosLat;
            var by = (bLat - lat) * 110_540;
            var dx = bx - ax;
            var dy = by - ay;
            var segmentLength = Math.Sqrt(dx * dx + dy * dy);
            var t = segmentLength > 0 ? Math.Clamp(-(ax * dx + ay * dy) / (segmentLength * segmentLength), 0, 1) : 0;
            var px = ax + dx * t;
            var py = ay + dy * t;
            var distance = Math.Sqrt(px * px + py * py);

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestAlong = along + segmentLength * t;
                bestLat = aLat + (bLat - aLat) * t;
                bestLon = aLon + (bLon - aLon) * t;
            }

            along += segmentLength;
        }

        return new SnapPoint(road, bestAlong, Math.Max(along, 0.01), bestLat, bestLon, bestDistance);
    }

    // ---- Search ----

    // Start: drive along the snapped road to its end and arrive at the junction node
    // for that direction (a restricted junction has one node per arriving road).
    private List<(int Node, int Cost)> EntryNodes(SnapPoint snap)
    {
        var result = new List<(int, int)>(2);
        var weight = graph.RoadWeight[snap.Road];
        var direction = graph.RoadDirection[snap.Road];
        if (direction >= 0)
        {
            result.Add((graph.ArriveNode[snap.Road * 2], (int)Math.Round((snap.Length - snap.Along) / snap.Length * weight)));
        }

        if (direction <= 0)
        {
            result.Add((graph.ArriveNode[snap.Road * 2 + 1], (int)Math.Round(snap.Along / snap.Length * weight)));
        }

        return result;
    }

    // Destination: any junction node the destination road may be entered from.
    private List<(int Node, int Cost)> ExitNodes(SnapPoint snap)
    {
        var result = new List<(int, int)>(4);
        var weight = graph.RoadWeight[snap.Road];
        var direction = graph.RoadDirection[snap.Road];
        if (direction >= 0)
        {
            var cost = (int)Math.Round(snap.Along / snap.Length * weight);
            foreach (var node in DepartNodes(snap.Road * 2)) result.Add((node, cost));
        }

        if (direction <= 0)
        {
            var cost = (int)Math.Round((snap.Length - snap.Along) / snap.Length * weight);
            foreach (var node in DepartNodes(snap.Road * 2 + 1)) result.Add((node, cost));
        }

        return result;
    }

    private ReadOnlySpan<int> DepartNodes(int arcCode)
        => graph.DepartNodes.AsSpan(graph.DepartOffsets[arcCode], graph.DepartOffsets[arcCode + 1] - graph.DepartOffsets[arcCode]);

    private int? DirectCost(SnapPoint start, SnapPoint end)
    {
        if (start.Road != end.Road)
        {
            return null;
        }

        var direction = graph.RoadDirection[start.Road];
        var forward = end.Along >= start.Along;
        if ((forward && direction < 0) || (!forward && direction > 0))
        {
            return null;
        }

        return (int)Math.Round(Math.Abs(end.Along - start.Along) / start.Length * graph.RoadWeight[start.Road]);
    }

    private int Search(List<(int Node, int Cost)> sources, List<(int Node, int Cost)> targets, out int meeting, out int settled)
    {
        var forwardQueue = new PriorityQueue<int, int>();
        var backwardQueue = new PriorityQueue<int, int>();

        foreach (var (node, cost) in sources)
        {
            if (cost < forwardDistance[node])
            {
                Touch(node);
                forwardDistance[node] = cost;
                forwardParentArc[node] = -1;
                forwardParentNode[node] = -1;
                forwardQueue.Enqueue(node, cost);
            }
        }

        foreach (var (node, cost) in targets)
        {
            if (cost < backwardDistance[node])
            {
                Touch(node);
                backwardDistance[node] = cost;
                backwardParentArc[node] = -1;
                backwardParentNode[node] = -1;
                backwardQueue.Enqueue(node, cost);
            }
        }

        var best = int.MaxValue;
        meeting = -1;
        settled = 0;

        while (forwardQueue.Count > 0 || backwardQueue.Count > 0)
        {
            var forwardMin = forwardQueue.TryPeek(out _, out var fp) ? fp : int.MaxValue;
            var backwardMin = backwardQueue.TryPeek(out _, out var bp) ? bp : int.MaxValue;
            if (Math.Min(forwardMin, backwardMin) >= best)
            {
                break;
            }

            var forwardTurn = forwardMin <= backwardMin;
            var queue = forwardTurn ? forwardQueue : backwardQueue;
            queue.TryDequeue(out var node, out var priority);
            var distances = forwardTurn ? forwardDistance : backwardDistance;
            if (priority > distances[node])
            {
                continue;
            }

            settled++;

            var other = forwardTurn ? backwardDistance[node] : forwardDistance[node];
            if (other != int.MaxValue && priority + other < best)
            {
                best = priority + other;
                meeting = node;
            }

            var offsets = forwardTurn ? graph.UpOffsets : graph.DownOffsets;
            var neighbours = forwardTurn ? graph.UpNode : graph.DownNode;
            var weights = forwardTurn ? graph.UpWeight : graph.DownWeight;
            var arcIds = forwardTurn ? graph.UpArc : graph.DownArc;
            var parentArc = forwardTurn ? forwardParentArc : backwardParentArc;
            var parentNode = forwardTurn ? forwardParentNode : backwardParentNode;

            for (var i = offsets[node]; i < offsets[node + 1]; i++)
            {
                var next = neighbours[i];
                var candidate = priority + weights[i];
                if (candidate < distances[next])
                {
                    Touch(next);
                    distances[next] = candidate;
                    parentArc[next] = arcIds[i];
                    parentNode[next] = node;
                    queue.Enqueue(next, candidate);
                }
            }
        }

        return best;
    }

    private void Touch(int node)
    {
        if (forwardDistance[node] == int.MaxValue && backwardDistance[node] == int.MaxValue)
        {
            touched.Add(node);
        }
    }

    private void ResetSearch()
    {
        foreach (var node in touched)
        {
            forwardDistance[node] = int.MaxValue;
            backwardDistance[node] = int.MaxValue;
        }

        touched.Clear();
    }

    private List<int> CollectPath(int meeting, out int firstNode, out int lastNode)
    {
        var forwardArcs = new List<int>();
        var node = meeting;
        while (forwardParentArc[node] >= 0)
        {
            forwardArcs.Add(forwardParentArc[node]);
            node = forwardParentNode[node];
        }

        firstNode = node;
        forwardArcs.Reverse();

        node = meeting;
        while (backwardParentArc[node] >= 0)
        {
            forwardArcs.Add(backwardParentArc[node]);
            node = backwardParentNode[node];
        }

        lastNode = node;
        return forwardArcs;
    }

    private void Unpack(int arc, List<(int Road, bool Backward)> output)
    {
        // Iterative to keep deep shortcut trees off the call stack.
        var stack = new Stack<int>();
        stack.Push(arc);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            var a = graph.ArcA[current];
            if (a < 0)
            {
                var code = -a - 1;
                output.Add((code >> 1, (code & 1) == 1));
                continue;
            }

            stack.Push(graph.ArcB[current]);
            stack.Push(a);
        }
    }

    // ---- Result ----

    private OfflineRoute Build(SnapPoint start, SnapPoint end, (List<(int Road, bool Backward)> Roads, int FirstNode, int LastNode)? path, int settled)
    {
        // Each leg: road, travelled from 'fromAlong' to 'toAlong' (metres on the road).
        var legs = new List<(int Road, double FromAlong, double ToAlong)>();

        if (path is null)
        {
            legs.Add((start.Road, start.Along, end.Along));
        }
        else
        {
            var (roads, firstNode, lastNode) = path.Value;
            var startForward = graph.RoadDirection[start.Road] >= 0 && firstNode == graph.ArriveNode[start.Road * 2];
            legs.Add((start.Road, start.Along, startForward ? start.Length : 0));
            foreach (var (road, backward) in roads)
            {
                var length = RoadGeometryLength(road);
                legs.Add(backward ? (road, length, 0) : (road, 0, length));
            }

            var endForward = graph.RoadDirection[end.Road] >= 0 && DepartNodes(end.Road * 2).Contains(lastNode);
            legs.Add((end.Road, endForward ? 0 : end.Length, end.Along));
        }

        var points = new List<(double Lat, double Lon)>();
        var legPoints = new List<List<(double Lat, double Lon)>>();
        double distance = 0, duration = 0;

        foreach (var (road, fromAlong, toAlong) in legs)
        {
            var slice = Slice(road, fromAlong, toAlong);
            legPoints.Add(slice);
            var length = Math.Abs(toAlong - fromAlong);
            distance += length;
            duration += length / Math.Max(RoadGeometryLength(road), 0.01) * graph.RoadWeight[road] / 10.0;

            foreach (var point in slice)
            {
                if (points.Count == 0 || points[^1] != point)
                {
                    points.Add(point);
                }
            }
        }

        var maneuvers = BuildManeuvers(legs, legPoints, end);

        // Speed limit changes along the route (guidance data only). A short piece without a
        // posted limit (a junction, a bridge mapped apart) keeps the limit before it, so the
        // sign does not flick to the truck's maximum in town.
        var speedLimits = new List<SpeedLimitSpan>();
        if (graph.RoadMaxSpeed.Length > 0)
        {
            speedLimits = SpeedLimits.Spans(legs.Select(leg => (Math.Abs(leg.ToAlong - leg.FromAlong), graph.MaxSpeedAt(leg.Road))));
        }

        return new OfflineRoute(
            distance,
            duration,
            points,
            maneuvers,
            $"{start.DistanceMeters:0} m od puta",
            $"{end.DistanceMeters:0} m od puta",
            settled,
            CheckLimits(legs.Select(leg => leg.Road).ToList(), legPoints))
        {
            SpeedLimits = speedLimits,
        };
    }

    /// <summary>
    /// Roads on the route whose posted limits the given truck exceeds. The package
    /// already leaves out roads the default truck may not use, so this only finds
    /// something for a larger or heavier truck.
    /// </summary>
    private List<OfflineLimitViolation> CheckLimits(List<int> roads, List<List<(double Lat, double Lon)>> legPoints)
    {
        var violations = new List<OfflineLimitViolation>();
        if (currentTruck is not { } truck || graph.LimitRoad.Length == 0)
        {
            return violations;
        }

        if (limitIndex is null)
        {
            limitIndex = new Dictionary<int, int>(graph.LimitRoad.Length);
            for (var i = 0; i < graph.LimitRoad.Length; i++) limitIndex[graph.LimitRoad[i]] = i;
        }

        var seen = new HashSet<int>();
        for (var leg = 0; leg < roads.Count; leg++)
        {
            var road = roads[leg];
            if (!seen.Add(road) || !limitIndex.TryGetValue(road, out var i))
            {
                continue;
            }

            (double Lat, double Lon) point = legPoints[leg].Count > 0 ? legPoints[leg][0] : (0d, 0d);
            var name = graph.StringAt(graph.RoadName[road]) ?? graph.StringAt(graph.RoadRef[road]) ?? "put bez naziva";
            Add(graph.LimitHeight[i], truck.HeightMeters, "visina");
            Add(graph.LimitWidth[i], truck.WidthMeters, "širina");
            Add(graph.LimitLength[i], truck.LengthMeters, "dužina");
            Add(graph.LimitWeight[i], truck.WeightTons, "težina");

            void Add(float limit, double value, string type)
            {
                if (limit > 0 && value > limit)
                {
                    violations.Add(new OfflineLimitViolation(name, type, limit, point.Lat, point.Lon));
                }
            }
        }

        return violations;
    }

    private double RoadGeometryLength(int road)
    {
        graph.ReadRoadPoints(road, pointBuffer);
        var length = 0.0;
        for (var i = 0; i < pointBuffer.Count - 1; i++)
        {
            length += Meters(pointBuffer[i], pointBuffer[i + 1]);
        }

        return Math.Max(length, 0.01);
    }

    private List<(double Lat, double Lon)> Slice(int road, double fromAlong, double toAlong)
    {
        graph.ReadRoadPoints(road, pointBuffer);
        var cumulative = new double[pointBuffer.Count];
        for (var i = 1; i < pointBuffer.Count; i++)
        {
            cumulative[i] = cumulative[i - 1] + Meters(pointBuffer[i - 1], pointBuffer[i]);
        }

        var forward = toAlong >= fromAlong;
        var low = Math.Min(fromAlong, toAlong);
        var high = Math.Max(fromAlong, toAlong);
        var result = new List<(double Lat, double Lon)> { PointAt(cumulative, low) };
        for (var i = 0; i < pointBuffer.Count; i++)
        {
            if (cumulative[i] > low && cumulative[i] < high)
            {
                result.Add((pointBuffer[i].Lat / 1e6, pointBuffer[i].Lon / 1e6));
            }
        }

        result.Add(PointAt(cumulative, high));
        if (!forward)
        {
            result.Reverse();
        }

        return result;
    }

    private (double Lat, double Lon) PointAt(double[] cumulative, double along)
    {
        for (var i = 0; i < cumulative.Length - 1; i++)
        {
            if (along <= cumulative[i + 1] || i == cumulative.Length - 2)
            {
                var span = cumulative[i + 1] - cumulative[i];
                var t = span > 0 ? Math.Clamp((along - cumulative[i]) / span, 0, 1) : 0;
                var a = pointBuffer[i];
                var b = pointBuffer[i + 1];
                return ((a.Lat + (b.Lat - a.Lat) * t) / 1e6, (a.Lon + (b.Lon - a.Lon) * t) / 1e6);
            }
        }

        return (pointBuffer[0].Lat / 1e6, pointBuffer[0].Lon / 1e6);
    }

    /// <summary>Maneuvers for the route (shared rules with the server: <see cref="ManeuverPlanner"/>).</summary>
    private List<OfflineManeuver> BuildManeuvers(
        List<(int Road, double FromAlong, double ToAlong)> legs,
        List<List<(double Lat, double Lon)>> legPoints,
        SnapPoint end)
    {
        var routeLegs = new List<RouteLeg>(legs.Count);
        for (var i = 0; i < legs.Count; i++)
        {
            var (road, fromAlong, toAlong) = legs[i];
            routeLegs.Add(new RouteLeg(
                legPoints[i],
                Math.Abs(toAlong - fromAlong),
                graph.StringAt(graph.RoadName[road]),
                graph.StringAt(graph.RoadRef[road]),
                road < graph.RoadClass.Length ? graph.RoadClass[road] : (byte)0,
                graph.IsRoundabout(road),
                // Driven against the stored direction when the leg runs from high to low.
                graph.LanesAt(road, backward: toAlong < fromAlong),
                graph.DestinationAt(road),
                graph.ExitRefAt(road),
                graph.NodeHasExit(toAlong < fromAlong ? graph.RoadTo[road] : graph.RoadFrom[road])));
        }

        return ManeuverPlanner.Plan(routeLegs, (end.Lat, end.Lon));
    }

    private static double Meters((int Lat, int Lon) a, (int Lat, int Lon) b)
    {
        var lat = (a.Lat + b.Lat) / 2e6 * Math.PI / 180;
        var dx = (b.Lon - a.Lon) / 1e6 * 111_320 * Math.Cos(lat);
        var dy = (b.Lat - a.Lat) / 1e6 * 110_540;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
