using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>How to lay out a grid of roads.</summary>
public sealed record GridSettings
{
    /// <summary>Metres between two roads, from edge to edge, along the longest side of the outline. Stretched a little to fit.</summary>
    public float BlockWidth { get; init; } = 80;
    /// <summary>The same at a right angle to the longest side.</summary>
    public float BlockDepth { get; init; } = 50;
    /// <summary>Degrees that the grid is turned away from the longest side.</summary>
    public float Turn { get; init; }
    /// <summary>0 makes all blocks alike, 1 makes them as different as possible.</summary>
    public float Variation { get; init; }
    /// <summary>Whether a road follows the outline.</summary>
    public bool Border { get; init; } = true;
    /// <summary>Leaves out roads that would run into water or objects.</summary>
    public bool KeepClear { get; init; } = true;
    /// <summary>The same seed gives the same result.</summary>
    public int Seed { get; init; }
}

/// <param name="Count">How many roads were built, counted from junction to junction.</param>
/// <param name="TooMany">Nothing was built, because there would be too many.</param>
public readonly record struct GridResult(int Count, bool TooMany);

public static class GridOperations
{
    /// <summary>More blocks than this at once are most likely a mistake, and hard to work with.</summary>
    public const int Limit = 1500;

    /// <summary>
    /// Builds a grid of roads inside an outline. It joins the roads that are there already, does not double them, and has no dead ends.
    /// </summary>
    /// <param name="edit">The edit to add them to.</param>
    /// <param name="outline">Corners, without repeating the first one.</param>
    /// <param name="style">Supplies lanes, widths and so on. Its ID, ends and shape are ignored.</param>
    /// <param name="settings">How to lay it out.</param>
    /// <param name="levelGround">Whether the ground is fitted to the roads.</param>
    public static GridResult BuildGrid(this WorldEdit edit, IReadOnlyList<Vector2> outline, Road style, GridSettings settings, bool levelGround)
    {
        if (outline.Count < 3) return default;
        // The whole plan is made before anything changes, so that existing roads are split only where a new one really joins them.
        var plan = new Plan(edit, outline, style, settings);
        if (!plan.AddLines()) return new(0, true);
        plan.CutIntoPieces();
        plan.RemoveDeadEnds();
        plan.JoinStraightPieces();

        var ids = new Dictionary<int, string>();
        // Joining looks for the nearest road, which has to be an old one.
        foreach (var node in plan.UsedNodes.Where(n => plan.Nodes[n].IsOnRoad)) ids[node] = edit.NodeAt(plan.Nodes[node].Position.Lift(), 1);
        foreach (var node in plan.UsedNodes.Where(n => !plan.Nodes[n].IsOnRoad))
        {
            var created = new RoadNode { Id = EntityId.New<RoadNode>(), Position = edit.Ground.Drop(plan.Nodes[node].Position) };
            edit.Put(created);
            ids[node] = created.Id;
        }
        var built = new List<string>();
        foreach (var (a, b) in plan.Pieces)
        {
            if (ids[a] == ids[b]) continue;
            var road = style with
            {
                Id = EntityId.New<Road>(), StartNode = ids[a], EndNode = ids[b], StartHandle = null, EndHandle = null, Structure = RoadStructure.Ground, Arch = 0
            };
            edit.Put(road);
            built.Add(road.Id);
        }
        if (levelGround && built.Count > 0) edit.LevelUnder(built);
        return new(built.Count, false);
    }

    /// <param name="From">One end.</param>
    /// <param name="To">The other end.</param>
    /// <param name="TooClose">An older road that runs along it within this distance takes its place.</param>
    private readonly record struct Line(Vector2 From, Vector2 To, float TooClose);

    /// <summary>A straight bit of a road that new ones may join or have to stay away from.</summary>
    private readonly record struct OldRoad(Vector2 From, Vector2 To, float Half);

    private sealed class Plan
    {
        private readonly IReadOnlyList<Vector2> _outline;
        private readonly GridSettings _settings;
        private readonly FreeSpace _space;
        private readonly float _half;
        /// <summary>Junctions closer together than this become one.</summary>
        private readonly float _merge;
        private readonly List<Line> _border = [], _streets = [];
        private readonly List<OldRoad> _old = [];
        private readonly List<Vector2> _oldNodes = [];
        private readonly Dictionary<(int X, int Z), List<int>> _nodesIn = [];

        public Plan(WorldEdit edit, IReadOnlyList<Vector2> outline, Road style, GridSettings settings)
        {
            (_outline, _settings) = (outline, settings);
            _space = new FreeSpace(edit, outline, settings.KeepClear);
            _half = style.GetWidth() / 2 + style.SidewalkWidth;
            _merge = Math.Max(2, _half);

            var reach = new Vector2(Math.Max(settings.BlockWidth, settings.BlockDepth) + _half);
            Vector2 min = outline.Aggregate(Vector2.Min) - reach, max = outline.Aggregate(Vector2.Max) + reach;
            foreach (var road in edit.All<Road>().Where(r => r.FollowsGround()))
            {
                var points = edit.CurveOf(road).Sample().Select(p => p.Flat()).ToArray();
                for (var i = 0; i + 1 < points.Length; i++)
                    if (IsNear(points[i], points[i + 1])) _old.Add(new(points[i], points[i + 1], road.GetWidth() / 2 + road.SidewalkWidth));
                foreach (var end in new[] { points[0], points[^1] })
                    if (IsNear(end, end)) _oldNodes.Add(end);
            }

            bool IsNear(Vector2 a, Vector2 b)
            {
                Vector2 low = Vector2.Min(a, b), high = Vector2.Max(a, b);
                return low.X <= max.X && low.Y <= max.Y && high.X >= min.X && high.Y >= min.Y;
            }
        }

        public List<(Vector2 Position, bool IsOnRoad)> Nodes { get; } = [];
        public List<(int A, int B)> Pieces { get; private set; } = [];
        public IEnumerable<int> UsedNodes => Pieces.SelectMany(p => new[] { p.A, p.B }).Distinct().Order();

        /// <summary>Returns false when there would be too many.</summary>
        public bool AddLines()
        {
            var sides = Enumerable.Range(0, _outline.Count).Select(i => (From: _outline[i], To: _outline[(i + 1) % _outline.Count])).ToList();
            var (from, to) = sides.MaxBy(s => Vector2.DistanceSquared(s.From, s.To));
            if (Vector2.Distance(from, to) < 1) return true;
            if (_settings.Border)
                foreach (var side in sides)
                    if (Vector2.Distance(side.From, side.To) > 0.1f) _border.Add(new(side.From, side.To, _half * 2));

            // Counter-clockwise from above, like every rotation.
            var x = Vector2.Transform(Vector2.Normalize(to - from), Matrix3x2.CreateRotation(-float.DegreesToRadians(_settings.Turn)));
            var z = new Vector2(-x.Y, x.X);
            var random = new Random(_settings.Seed);
            var across = Places(x, _settings.BlockWidth, random);
            var along = Places(z, _settings.BlockDepth, random);
            if (across is null || along is null || (long)(across.Value.At.Count + 1) * (along.Value.At.Count + 1) > Limit) return false;
            foreach (var at in across.Value.At) AddStreets(x, z, at, across.Value.Step, along.Value.Step);
            foreach (var at in along.Value.At) AddStreets(z, -x, at, along.Value.Step, across.Value.Step);
            return true;
        }

        /// <summary>Where the roads across one direction go, and how far apart they are.</summary>
        private (List<float> At, float Step)? Places(Vector2 direction, float block, Random random)
        {
            float min = _outline.Min(p => Vector2.Dot(p, direction)), max = _outline.Max(p => Vector2.Dot(p, direction));
            // Without a road on the outline, the outermost ones lie just inside.
            if (!_settings.Border) (min, max) = (min + _half, max - _half);
            if (max <= min) return ([], block);
            var wanted = MathF.Round((max - min) / Math.Max(1, block + _half * 2));
            if (wanted > Limit) return null;
            var count = Math.Max(1, (int)wanted);
            var step = (max - min) / count;
            // Neighbours may come closer by both of their shifts, which has to leave a usable block.
            var shift = Math.Max(0, (step - _half * 2) * 0.4f) * Math.Clamp(_settings.Variation, 0, 1);
            var places = new List<float>();
            for (var i = _settings.Border ? 1 : 0; i <= (_settings.Border ? count - 1 : count); i++)
                places.Add(min + i * step + (i > 0 && i < count ? (random.NextSingle() * 2 - 1) * shift : 0));
            return (places, step);
        }

        /// <summary>Adds the parts of an endless line that are inside the outline.</summary>
        private void AddStreets(Vector2 normal, Vector2 direction, float at, float step, float length)
        {
            var cuts = new List<float>();
            for (var i = 0; i < _outline.Count; i++)
            {
                Vector2 a = _outline[i], b = _outline[(i + 1) % _outline.Count];
                float da = Vector2.Dot(a, normal) - at, db = Vector2.Dot(b, normal) - at;
                if (da > 0 != db > 0) cuts.Add(Vector2.Dot(Vector2.Lerp(a, b, da / (da - db)), direction));
            }
            cuts.Sort();
            // An outline without a road leaves a gap to the roads around it, which the streets bridge.
            var reach = _settings.Border ? _half * 2 : length / 2;
            for (var i = 0; i + 1 < cuts.Count; i += 2)
            {
                Vector2 from = normal * at + direction * cuts[i], to = normal * at + direction * cuts[i + 1];
                if (Vector2.Distance(from, to) < 1) continue;
                _streets.Add(new(ToOldRoad(from, -direction), ToOldRoad(to, direction), Math.Max(_half * 2, step * 0.35f)));
            }

            Vector2 ToOldRoad(Vector2 end, Vector2 outwards)
            {
                var closest = _old.Select(o => Crossing(end, end + outwards * reach, o.From, o.To)?.T).Min();
                return closest is { } t ? end + outwards * reach * t : end;
            }
        }

        public void CutIntoPieces()
        {
            // Junctions with old roads and the corners of the outline keep their places. Others give way.
            var lines = _border.Concat(_streets).ToList();
            var stops = lines.Select(_ => new List<(float T, Vector2 At, int Rank)>()).ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                foreach (var old in _old)
                    if (Crossing(line.From, line.To, old.From, old.To) is { } c) stops[i].Add((c.T, c.At, 0));
                foreach (var node in _oldNodes)
                    if (Closest(line.From, line.To, node) is { Distance: < 1.5f } c) stops[i].Add((c.T, node, 0));
                var rank = i < _border.Count ? 1 : 2;
                stops[i].Add((0, line.From, rank));
                stops[i].Add((1, line.To, rank));
                for (var k = 0; k < i; k++)
                {
                    if (Crossing(line.From, line.To, lines[k].From, lines[k].To) is not { } c) continue;
                    stops[i].Add((c.T, c.At, 3));
                    stops[k].Add((c.OtherT, c.At, 3));
                }
            }
            var nodes = stops.Select(s => new int[s.Count]).ToList();
            foreach (var (line, stop) in stops.SelectMany((s, i) => s.Select((x, k) => (Line: i, Stop: k, x.Rank))).OrderBy(x => x.Rank).Select(x => (x.Line, x.Stop)))
                nodes[line][stop] = NodeAt(stops[line][stop].At);

            var pieces = new HashSet<(int, int)>();
            var older = _old.ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                // Streets also stay away from the road on the outline.
                if (i == _border.Count) older.AddRange(pieces.Select(p => new OldRoad(Nodes[p.Item1].Position, Nodes[p.Item2].Position, _half)));
                var order = Enumerable.Range(0, stops[i].Count).OrderBy(k => stops[i][k].T).Select(k => nodes[i][k]).ToList();
                foreach (var (a, b) in order.Zip(order.Skip(1)))
                {
                    Vector2 from = Nodes[a].Position, to = Nodes[b].Position;
                    if (a == b || RunsAlong(older, from, to, lines[i].TooClose) || !_space.IsStripFree(from, to, _half)) continue;
                    pieces.Add((Math.Min(a, b), Math.Max(a, b)));
                }
            }
            Pieces = [.. pieces];
        }

        /// <summary>Whether another road goes the same way at least half of the time.</summary>
        private static bool RunsAlong(List<OldRoad> older, Vector2 from, Vector2 to, float distance)
        {
            const float maxAngleCosine = 0.9f, step = 5;
            var direction = Vector2.Normalize(to - from);
            var count = Math.Max(3, (int)(Vector2.Distance(from, to) / step));
            Vector2 min = Vector2.Min(from, to) - new Vector2(distance), max = Vector2.Max(from, to) + new Vector2(distance);
            var close = older.Where(o => Math.Min(o.From.X, o.To.X) <= max.X && Math.Max(o.From.X, o.To.X) >= min.X
                && Math.Min(o.From.Y, o.To.Y) <= max.Y && Math.Max(o.From.Y, o.To.Y) >= min.Y
                && Math.Abs(Vector2.Dot(o.To - o.From, direction)) >= maxAngleCosine * Vector2.Distance(o.From, o.To)).ToList();
            if (close.Count == 0) return false;
            var hits = Enumerable.Range(0, count).Select(i => Vector2.Lerp(from, to, (i + 0.5f) / count))
                .Count(p => close.Any(o => Closest(o.From, o.To, p) is var c && c.T is > 0 and < 1 && c.Distance < distance));
            return hits * 2 >= count;
        }

        private int NodeAt(Vector2 position)
        {
            var old = _old.Select(o => (Closest(o.From, o.To, position), o.Half)).Where(o => o.Item1.Distance <= o.Half)
                .OrderBy(o => o.Item1.Distance).Select(o => (Vector2?)o.Item1.Point).FirstOrDefault();
            if (old is { } onRoad)
                position = _oldNodes.Where(n => Vector2.Distance(n, onRoad) < _merge).OrderBy(n => Vector2.Distance(n, onRoad)).Append(onRoad).First();

            var (x, z) = ((int)MathF.Floor(position.X / _merge), (int)MathF.Floor(position.Y / _merge));
            var best = (Index: -1, Distance: _merge);
            for (var dx = -1; dx <= 1; dx++)
                for (var dz = -1; dz <= 1; dz++)
                    foreach (var i in _nodesIn.GetValueOrDefault((x + dx, z + dz)) ?? [])
                        if (Vector2.Distance(Nodes[i].Position, position) is var distance && distance < best.Distance) best = (i, distance);
            if (best.Index >= 0) return best.Index;

            if (!_nodesIn.TryGetValue((x, z), out var list)) _nodesIn[(x, z)] = list = [];
            list.Add(Nodes.Count);
            Nodes.Add((position, old is not null));
            return Nodes.Count - 1;
        }

        public void RemoveDeadEnds()
        {
            while (true)
            {
                var uses = Pieces.SelectMany(p => new[] { p.A, p.B }).CountBy(n => n).ToDictionary();
                if (Pieces.RemoveAll(p => IsDead(p.A) || IsDead(p.B)) == 0) return;

                bool IsDead(int node) => uses[node] == 1 && !Nodes[node].IsOnRoad;
            }
        }

        /// <summary>Roads go straight on where nothing joins them.</summary>
        public void JoinStraightPieces()
        {
            var neighbours = new Dictionary<int, List<int>>();
            foreach (var (a, b) in Pieces)
            {
                (neighbours.TryGetValue(a, out var ofA) ? ofA : neighbours[a] = []).Add(b);
                (neighbours.TryGetValue(b, out var ofB) ? ofB : neighbours[b] = []).Add(a);
            }
            foreach (var (node, near) in neighbours.ToList())
            {
                if (near.Count != 2 || Nodes[node].IsOnRoad || neighbours[near[0]].Contains(near[1])) continue;
                var (a, b) = (near[0], near[1]);
                if (Closest(Nodes[a].Position, Nodes[b].Position, Nodes[node].Position).Distance > 0.05f) continue;
                neighbours[a][neighbours[a].IndexOf(node)] = b;
                neighbours[b][neighbours[b].IndexOf(node)] = a;
                neighbours.Remove(node);
            }
            Pieces = [.. from entry in neighbours from other in entry.Value where entry.Key < other select (entry.Key, other)];
        }
    }

    /// <summary>Where two stretches meet. Ends that just miss the other stretch count too.</summary>
    private static (float T, float OtherT, Vector2 At)? Crossing(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        const float slack = 0.05f;
        Vector2 ab = b - a, cd = d - c;
        float lengthAb = ab.Length(), lengthCd = cd.Length(), cross = Cross(ab, cd);
        if (lengthAb < 0.01f || lengthCd < 0.01f || Math.Abs(cross) < 0.01f * lengthAb * lengthCd) return null;
        float t = Cross(c - a, cd) / cross, u = Cross(c - a, ab) / cross;
        if (t < -slack / lengthAb || t > 1 + slack / lengthAb || u < -slack / lengthCd || u > 1 + slack / lengthCd) return null;
        return (Math.Clamp(t, 0, 1), Math.Clamp(u, 0, 1), a + ab * t);
    }

    private static (float T, Vector2 Point, float Distance) Closest(Vector2 a, Vector2 b, Vector2 p)
    {
        var ab = b - a;
        var t = ab.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        var point = a + ab * t;
        return (t, point, Vector2.Distance(point, p));
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
