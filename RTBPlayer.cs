using System;
using System.Collections.Generic;
using System.Linq;

public class RTBPlayer
{
    public bool Learning = true;
    public Random random;
    public string MapType;
    public string ChallengeType;

    private readonly Dictionary<string, NodeInfo> graph = new();
    private readonly Queue<string> challengePlan = new();

    private string? pendingFrom;
    private string? pendingExit;

    private Dictionary<string, int> areaOf = new();
    private List<List<string>> areaNodes = new();

    public RTBPlayer(string mapType, string challengeType)
    {
        MapType = mapType;             // `Maze`, `Keys`, `Trolls`, or `Ropes`
        ChallengeType = challengeType; // `A`, `AS`, `AC`, `100`, `100S` or `100C`
        random = new Random();
    }

    // Called after entering challenge mode to give you the start and egress
    public void SetChallenge(string start, string egress)
    {
        challengePlan.Clear();
        List<string> plan;

        if (ChallengeType.StartsWith("100"))
        {
            if (MapType == "Ropes")
                plan = PlanRopesTreasure(start, egress);
            else if (MapType == "Trolls")
                plan = PlanTreasureRoute(start, egress, e => e.Toll, null);
            else
                plan = PlanTreasureRoute(start, egress, _ => 1, null);
        }
        else if (MapType == "Keys")
        {
            plan = PlanKeys(start, egress);
        }
        else if (MapType == "Trolls")
        {
            plan = BestPath(start, egress, e => e.Toll, null).Exits;
        }
        else if (MapType == "Ropes")
        {
            plan = BestPath(start, egress, e => e.RopeCost, null).Exits;
        }
        else
        {
            plan = ShortestPath(start, egress, null).Exits;
        }

        foreach (string e in plan)
            challengePlan.Enqueue(e);
    }

    public (string, string) Action(RTBLocation location)
    {
        Observe(location);

        if (Learning)
            return LearnAction(location.Name);

        if (challengePlan.Count > 0)
            return ("go", challengePlan.Dequeue());

        // The egress condition is checked before Action is called. If we ever get here,
        // choose a valid move rather than returning an invalid command.
        if (location.Exits.Count > 0)
            return ("go", location.Exits[0].Name);

        return ("challenge", "");
    }

    private (string, string) LearnAction(string current)
    {
        EdgeInfo? unexplored = graph[current].Exits.Values.FirstOrDefault(e => e.To == null);
        if (unexplored != null)
            return RememberMove(current, unexplored.ExitName);

        PathResult path = PathToNearestFrontier(current);
        if (path.Exits.Count > 0)
            return RememberMove(current, path.Exits[0]);

        Learning = false;
        return ("challenge", "");
    }

    private (string, string) RememberMove(string from, string exitName)
    {
        pendingFrom = from;
        pendingExit = exitName;
        return ("go", exitName);
    }

    private void Observe(RTBLocation location)
    {
        if (pendingFrom != null && pendingExit != null)
        {
            if (graph.TryGetValue(pendingFrom, out NodeInfo? previous)
                && previous.Exits.TryGetValue(pendingExit, out EdgeInfo? edge))
            {
                edge.To = location.Name;
            }

            pendingFrom = null;
            pendingExit = null;
        }

        if (!graph.TryGetValue(location.Name, out NodeInfo? node))
        {
            node = new NodeInfo(location.Name);
            graph[location.Name] = node;
        }

        node.Treasure = location.Treasure;
        node.KeyColour = location.KeyColour;

        foreach (RTBExit exit in location.Exits)
        {
            if (!node.Exits.TryGetValue(exit.Name, out EdgeInfo? known))
            {
                node.Exits[exit.Name] = new EdgeInfo
                {
                    Id = EdgeId(location.Name, exit.Name),
                    From = location.Name,
                    ExitName = exit.Name,
                    LockColour = exit.LockColour,
                    Toll = exit.Toll,
                    RopeCost = exit.RopeCost
                };
            }
            else
            {
                known.LockColour = exit.LockColour;
                known.Toll = exit.Toll;
                known.RopeCost = exit.RopeCost;
            }
        }
    }

    private PathResult PathToNearestFrontier(string start)
    {
        return ShortestPathToAny(
            start,
            n => graph[n].Exits.Values.Any(e => e.To == null),
            e => e.To != null);
    }

    private PathResult ShortestPath(string start, string goal, Func<EdgeInfo, bool>? allowed)
    {
        return ShortestPathToAny(start, n => n == goal, allowed);
    }

    private PathResult ShortestPathToAny(string start, Func<string, bool> isGoal, Func<EdgeInfo, bool>? allowed)
    {
        if (!graph.ContainsKey(start))
            return PathResult.Empty;

        var queue = new Queue<string>();
        var seen = new HashSet<string> { start };
        var prev = new Dictionary<string, (string parent, string exit)>();
        queue.Enqueue(start);

        string? found = null;
        while (queue.Count > 0)
        {
            string node = queue.Dequeue();
            if (isGoal(node))
            {
                found = node;
                break;
            }

            foreach (EdgeInfo edge in graph[node].Exits.Values)
            {
                if (edge.To == null || (allowed != null && !allowed(edge)))
                    continue;

                if (seen.Add(edge.To))
                {
                    prev[edge.To] = (node, edge.ExitName);
                    queue.Enqueue(edge.To);
                }
            }
        }

        if (found == null)
            return PathResult.Empty;

        return ReconstructPath(start, found, prev, 0);
    }

    private PathResult BestPath(string start, string goal, Func<EdgeInfo, int> primaryCost, Func<EdgeInfo, bool>? allowed)
    {
        if (!graph.ContainsKey(start) || !graph.ContainsKey(goal))
            return PathResult.Empty;

        var pq = new PriorityQueue<string, (long primary, int moves)>();
        var dist = new Dictionary<string, (long primary, int moves)>();
        var prev = new Dictionary<string, (string parent, string exit)>();

        dist[start] = (0, 0);
        pq.Enqueue(start, (0, 0));

        while (pq.Count > 0)
        {
            string node = pq.Dequeue();
            var current = dist[node];

            if (node == goal)
                break;

            foreach (EdgeInfo edge in graph[node].Exits.Values)
            {
                if (edge.To == null || (allowed != null && !allowed(edge)))
                    continue;

                var next = (current.primary + primaryCost(edge), current.moves + 1);
                if (!dist.TryGetValue(edge.To, out var old) || Better(next, old))
                {
                    dist[edge.To] = next;
                    prev[edge.To] = (node, edge.ExitName);
                    pq.Enqueue(edge.To, next);
                }
            }
        }

        if (!dist.TryGetValue(goal, out var best))
            return PathResult.Empty;

        return ReconstructPath(start, goal, prev, best.primary);
    }

    private static bool Better((long primary, int moves) a, (long primary, int moves) b)
    {
        return a.primary < b.primary || (a.primary == b.primary && a.moves < b.moves);
    }

    private PathResult ReconstructPath(string start, string goal, Dictionary<string, (string parent, string exit)> prev, long primary)
    {
        var exits = new List<string>();
        string current = goal;

        while (current != start)
        {
            if (!prev.TryGetValue(current, out var p))
                return PathResult.Empty;

            exits.Add(p.exit);
            current = p.parent;
        }

        exits.Reverse();
        return new PathResult(exits, primary, exits.Count);
    }

    private List<string> PlanTreasureRoute(string start, string egress, Func<EdgeInfo, int> primaryCost, Func<EdgeInfo, bool>? allowed)
    {
        var treasures = graph.Values
            .Where(n => n.Treasure)
            .Select(n => n.Name)
            .Distinct()
            .ToList();

        if (treasures.Count == 0)
            return PathForMetric(start, egress, primaryCost, allowed).Exits;

        if (treasures.Count <= 18)
            return PlanTreasureExact(start, egress, treasures, primaryCost, allowed);

        return PlanTreasureGreedy(start, egress, treasures, primaryCost, allowed);
    }

    private List<string> PlanTreasureExact(string start, string egress, List<string> treasures, Func<EdgeInfo, int> primaryCost, Func<EdgeInfo, bool>? allowed)
    {
        int m = treasures.Count;
        var points = new List<string> { start };
        points.AddRange(treasures);
        points.Add(egress);

        int n = points.Count;
        var paths = new PathResult[n, n];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                paths[i, j] = i == j
                    ? new PathResult(new List<string>(), 0, 0)
                    : PathForMetric(points[i], points[j], primaryCost, allowed);
            }
        }

        int masks = 1 << m;
        long[,] dp = new long[masks, m];
        int[,] parent = new int[masks, m];
        const long Inf = long.MaxValue / 4;

        for (int mask = 0; mask < masks; mask++)
            for (int i = 0; i < m; i++)
            {
                dp[mask, i] = Inf;
                parent[mask, i] = -1;
            }

        for (int i = 0; i < m; i++)
        {
            PathResult p = paths[0, i + 1];
            if (p.Exists)
                dp[1 << i, i] = p.Primary;
        }

        for (int mask = 0; mask < masks; mask++)
        {
            for (int last = 0; last < m; last++)
            {
                if (dp[mask, last] == Inf)
                    continue;

                for (int next = 0; next < m; next++)
                {
                    if ((mask & (1 << next)) != 0)
                        continue;

                    PathResult leg = paths[last + 1, next + 1];
                    if (!leg.Exists)
                        continue;

                    int nextMask = mask | (1 << next);
                    long candidate = dp[mask, last] + leg.Primary;
                    if (candidate < dp[nextMask, next])
                    {
                        dp[nextMask, next] = candidate;
                        parent[nextMask, next] = last;
                    }
                }
            }
        }

        int full = masks - 1;
        long best = Inf;
        int bestLast = -1;
        for (int last = 0; last < m; last++)
        {
            PathResult finish = paths[last + 1, n - 1];
            if (!finish.Exists)
                continue;

            long candidate = dp[full, last] + finish.Primary;
            if (candidate < best)
            {
                best = candidate;
                bestLast = last;
            }
        }

        if (bestLast == -1)
            return PlanTreasureGreedy(start, egress, treasures, primaryCost, allowed);

        var order = new List<int>();
        int maskNow = full;
        int current = bestLast;
        while (current != -1)
        {
            order.Add(current);
            int prev = parent[maskNow, current];
            maskNow &= ~(1 << current);
            current = prev;
        }
        order.Reverse();

        var result = new List<string>();
        int fromIndex = 0;
        foreach (int treasureIndex in order)
        {
            int toIndex = treasureIndex + 1;
            result.AddRange(paths[fromIndex, toIndex].Exits);
            fromIndex = toIndex;
        }
        result.AddRange(paths[fromIndex, n - 1].Exits);
        return result;
    }

    private List<string> PlanTreasureGreedy(string start, string egress, List<string> treasures, Func<EdgeInfo, int> primaryCost, Func<EdgeInfo, bool>? allowed)
    {
        var remaining = new HashSet<string>(treasures);
        string current = start;
        var result = new List<string>();

        remaining.Remove(current);

        while (remaining.Count > 0)
        {
            string? bestTarget = null;
            PathResult bestPath = PathResult.Empty;

            foreach (string treasure in remaining)
            {
                PathResult path = PathForMetric(current, treasure, primaryCost, allowed);
                if (!path.Exists)
                    continue;

                if (bestTarget == null || Better((path.Primary, path.Moves), (bestPath.Primary, bestPath.Moves)))
                {
                    bestTarget = treasure;
                    bestPath = path;
                }
            }

            if (bestTarget == null)
                break;

            result.AddRange(bestPath.Exits);
            current = bestTarget;
            remaining.Remove(bestTarget);
        }

        result.AddRange(PathForMetric(current, egress, primaryCost, allowed).Exits);
        return result;
    }

    private PathResult PathForMetric(string start, string goal, Func<EdgeInfo, int> primaryCost, Func<EdgeInfo, bool>? allowed)
    {
        bool unitCost = true;
        foreach (NodeInfo node in graph.Values)
        {
            foreach (EdgeInfo edge in node.Exits.Values)
            {
                if (edge.To != null && (allowed == null || allowed(edge)) && primaryCost(edge) != 1)
                {
                    unitCost = false;
                    break;
                }
            }
            if (!unitCost)
                break;
        }

        return unitCost
            ? ShortestPath(start, goal, allowed)
            : BestPath(start, goal, primaryCost, allowed);
    }

    private List<string> PlanKeys(string start, string egress)
    {
        var colours = new Dictionary<string, int>();
        foreach (NodeInfo node in graph.Values)
        {
            if (node.KeyColour != null && !colours.ContainsKey(node.KeyColour))
                colours[node.KeyColour] = colours.Count;

            foreach (EdgeInfo edge in node.Exits.Values)
                if (edge.LockColour != null && !colours.ContainsKey(edge.LockColour))
                    colours[edge.LockColour] = colours.Count;
        }

        if (colours.Count > 60)
            return ShortestPath(start, egress, e => e.LockColour == null).Exits;

        var result = new List<string>();
        string current = start;
        ulong inventory = 0;
        ulong opened = 0;
        var collected = new HashSet<string>();

        PickUpKey(current, colours, collected, ref inventory, opened);

        for (int guard = 0; guard <= colours.Count + 2; guard++)
        {
            PathResult exitPath = PathWithCurrentKeys(current, egress, colours, inventory, opened);
            if (exitPath.Exists)
            {
                FollowKeyPath(exitPath.Exits, colours, collected, ref current, ref inventory, ref opened);
                result.AddRange(exitPath.Exits);
                return result;
            }

            PathResult keyPath = PathToReachableNewKey(current, colours, collected, inventory, opened);
            if (!keyPath.Exists)
                break;

            FollowKeyPath(keyPath.Exits, colours, collected, ref current, ref inventory, ref opened);
            result.AddRange(keyPath.Exits);
        }

        return PlanKeysStateSearch(start, egress, colours);
    }

    private PathResult PathWithCurrentKeys(string start, string goal, Dictionary<string, int> colours, ulong inventory, ulong opened)
    {
        return ShortestPath(start, goal, e => CanUseKeyEdge(e, colours, inventory, opened));
    }

    private PathResult PathToReachableNewKey(string start, Dictionary<string, int> colours, HashSet<string> collected, ulong inventory, ulong opened)
    {
        return ShortestPathToAny(
            start,
            n =>
            {
                string? key = graph[n].KeyColour;
                if (key == null || collected.Contains(key))
                    return false;

                int keyIndex = colours[key];
                return (opened & (1UL << keyIndex)) == 0;
            },
            e => CanUseKeyEdge(e, colours, inventory, opened));
    }

    private static bool CanUseKeyEdge(EdgeInfo edge, Dictionary<string, int> colours, ulong inventory, ulong opened)
    {
        if (edge.LockColour == null)
            return true;

        int colourIndex = colours[edge.LockColour];
        ulong bit = 1UL << colourIndex;
        return (opened & bit) != 0 || (inventory & bit) != 0;
    }

    private void FollowKeyPath(List<string> exits, Dictionary<string, int> colours, HashSet<string> collected, ref string current, ref ulong inventory, ref ulong opened)
    {
        foreach (string exit in exits)
        {
            EdgeInfo edge = graph[current].Exits[exit];
            if (edge.LockColour != null)
            {
                int colourIndex = colours[edge.LockColour];
                ulong bit = 1UL << colourIndex;
                if ((opened & bit) == 0)
                {
                    inventory &= ~bit;
                    opened |= bit;
                }
            }

            current = edge.To!;
            PickUpKey(current, colours, collected, ref inventory, opened);
        }
    }

    private void PickUpKey(string location, Dictionary<string, int> colours, HashSet<string> collected, ref ulong inventory, ulong opened)
    {
        string? key = graph[location].KeyColour;
        if (key == null || collected.Contains(key))
            return;

        int keyIndex = colours[key];
        ulong bit = 1UL << keyIndex;
        collected.Add(key);
        if ((opened & bit) == 0)
            inventory |= bit;
    }

    private List<string> PlanKeysStateSearch(string start, string egress, Dictionary<string, int> colours)
    {
        ulong InitialInventory(string location)
        {
            if (graph[location].KeyColour != null && colours.TryGetValue(graph[location].KeyColour!, out int idx))
                return 1UL << idx;
            return 0;
        }

        var initial = new KeyState(start, InitialInventory(start), 0);
        var queue = new Queue<KeyState>();
        var seen = new HashSet<KeyState> { initial };
        var prev = new Dictionary<KeyState, (KeyState parent, string exit)>();
        queue.Enqueue(initial);

        KeyState? found = null;
        int expansions = 0;
        const int expansionLimit = 200_000;

        while (queue.Count > 0 && expansions++ < expansionLimit)
        {
            KeyState state = queue.Dequeue();
            if (state.Location == egress)
            {
                found = state;
                break;
            }

            foreach (EdgeInfo edge in graph[state.Location].Exits.Values)
            {
                if (edge.To == null)
                    continue;

                ulong inventory = state.Inventory;
                ulong opened = state.Opened;

                if (edge.LockColour != null)
                {
                    int colourIndex = colours[edge.LockColour];
                    ulong bit = 1UL << colourIndex;
                    if ((opened & bit) == 0)
                    {
                        if ((inventory & bit) == 0)
                            continue;

                        inventory &= ~bit;
                        opened |= bit;
                    }
                }

                NodeInfo destination = graph[edge.To];
                if (destination.KeyColour != null && colours.TryGetValue(destination.KeyColour, out int keyIndex))
                {
                    ulong bit = 1UL << keyIndex;
                    if ((opened & bit) == 0)
                        inventory |= bit;
                }

                var next = new KeyState(edge.To, inventory, opened);
                if (seen.Add(next))
                {
                    prev[next] = (state, edge.ExitName);
                    queue.Enqueue(next);
                }
            }
        }

        if (found == null)
            return ShortestPath(start, egress, e => e.LockColour == null).Exits;

        var result = new List<string>();
        KeyState cursor = found.Value;
        while (!cursor.Equals(initial))
        {
            var p = prev[cursor];
            result.Add(p.exit);
            cursor = p.parent;
        }
        result.Reverse();
        return result;
    }

    private List<string> PlanRopesTreasure(string start, string egress)
    {
        BuildAreas();
        HashSet<string> selectedRopes = BuildRopeMst(start, egress);
        Func<EdgeInfo, bool> allowed = e => e.RopeCost == 0 || selectedRopes.Contains(e.Id);

        List<string> route = PlanTreasureRoute(start, egress, _ => 1, allowed);
        if (route.Count > 0 || graph.Values.Count(n => n.Treasure) == 0)
            return route;

        return PlanTreasureRoute(start, egress, e => e.RopeCost, null);
    }

    private void BuildAreas()
    {
        areaOf = new Dictionary<string, int>();
        areaNodes = new List<List<string>>();

        foreach (string start in graph.Keys)
        {
            if (areaOf.ContainsKey(start))
                continue;

            int area = areaNodes.Count;
            areaNodes.Add(new List<string>());

            var queue = new Queue<string>();
            queue.Enqueue(start);
            areaOf[start] = area;

            while (queue.Count > 0)
            {
                string node = queue.Dequeue();
                areaNodes[area].Add(node);

                foreach (EdgeInfo edge in graph[node].Exits.Values)
                {
                    if (edge.To == null || edge.LockColour != null || edge.Toll != 0 || edge.RopeCost != 0)
                        continue;

                    if (!areaOf.ContainsKey(edge.To))
                    {
                        areaOf[edge.To] = area;
                        queue.Enqueue(edge.To);
                    }
                }
            }
        }
    }

    private HashSet<string> BuildRopeMst(string start, string egress)
    {
        var required = new HashSet<int>();
        if (areaOf.TryGetValue(start, out int startArea))
            required.Add(startArea);
        if (areaOf.TryGetValue(egress, out int egressArea))
            required.Add(egressArea);

        foreach (NodeInfo node in graph.Values)
            if (node.Treasure && areaOf.TryGetValue(node.Name, out int area))
                required.Add(area);

        var areaEdges = new List<AreaEdge>();
        var seenPhysical = new HashSet<string>();

        foreach (NodeInfo node in graph.Values)
        {
            foreach (EdgeInfo edge in node.Exits.Values)
            {
                if (edge.To == null || edge.RopeCost <= 0)
                    continue;

                int a = areaOf[edge.From];
                int b = areaOf[edge.To];
                if (a == b)
                    continue;

                string physical = CanonicalPair(edge.From, edge.To);
                if (!seenPhysical.Add(physical))
                    continue;

                areaEdges.Add(new AreaEdge(a, b, edge.RopeCost, edge));
            }
        }

        var selected = new HashSet<string>();
        if (required.Count <= 1 || areaEdges.Count == 0)
            return selected;

        var connected = new HashSet<int> { startArea };
        while (!required.IsSubsetOf(connected))
        {
            AreaEdge? best = null;
            foreach (AreaEdge edge in areaEdges)
            {
                bool crosses = connected.Contains(edge.A) ^ connected.Contains(edge.B);
                if (!crosses)
                    continue;

                if (best == null || edge.Cost < best.Cost)
                    best = edge;
            }

            if (best == null)
                break;

            selected.Add(best.Edge.Id);
            EdgeInfo? reverse = ReverseOf(best.Edge);
            if (reverse != null)
                selected.Add(reverse.Id);

            connected.Add(best.A);
            connected.Add(best.B);
        }

        return selected;
    }

    private EdgeInfo? ReverseOf(EdgeInfo edge)
    {
        if (edge.To == null || !graph.TryGetValue(edge.To, out NodeInfo? destination))
            return null;

        foreach (EdgeInfo candidate in destination.Exits.Values)
        {
            if (candidate.To == edge.From
                && candidate.LockColour == edge.LockColour
                && candidate.Toll == edge.Toll
                && candidate.RopeCost == edge.RopeCost)
            {
                return candidate;
            }
        }

        return null;
    }

    private static string EdgeId(string from, string exitName)
    {
        return from + "\u0000" + exitName;
    }

    private static string CanonicalPair(string a, string b)
    {
        return string.CompareOrdinal(a, b) <= 0 ? a + "\u0000" + b : b + "\u0000" + a;
    }

    private class NodeInfo
    {
        public string Name { get; }
        public bool Treasure { get; set; }
        public string? KeyColour { get; set; }
        public Dictionary<string, EdgeInfo> Exits { get; } = new();

        public NodeInfo(string name)
        {
            Name = name;
        }
    }

    private class EdgeInfo
    {
        public string Id { get; set; } = "";
        public string From { get; set; } = "";
        public string ExitName { get; set; } = "";
        public string? To { get; set; }
        public string? LockColour { get; set; }
        public int Toll { get; set; }
        public int RopeCost { get; set; }
    }

    private readonly struct PathResult
    {
        public static PathResult Empty => new(new List<string>(), long.MaxValue / 4, int.MaxValue / 4);

        public List<string> Exits { get; }
        public long Primary { get; }
        public int Moves { get; }
        public bool Exists => Primary < long.MaxValue / 8;

        public PathResult(List<string> exits, long primary, int moves)
        {
            Exits = exits;
            Primary = primary;
            Moves = moves;
        }
    }

    private readonly struct KeyState : IEquatable<KeyState>
    {
        public string Location { get; }
        public ulong Inventory { get; }
        public ulong Opened { get; }

        public KeyState(string location, ulong inventory, ulong opened)
        {
            Location = location;
            Inventory = inventory;
            Opened = opened;
        }

        public bool Equals(KeyState other)
        {
            return Location == other.Location && Inventory == other.Inventory && Opened == other.Opened;
        }

        public override bool Equals(object? obj)
        {
            return obj is KeyState other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Location, Inventory, Opened);
        }
    }

    private class AreaEdge
    {
        public int A { get; }
        public int B { get; }
        public int Cost { get; }
        public EdgeInfo Edge { get; }

        public AreaEdge(int a, int b, int cost, EdgeInfo edge)
        {
            A = a;
            B = b;
            Cost = cost;
            Edge = edge;
        }
    }
}
