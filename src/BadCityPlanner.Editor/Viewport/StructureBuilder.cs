using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>A corner of a bridge or tunnel triangle, not shaded yet.</summary>
internal readonly record struct SurfaceVertex(Vector3 Position, Vector3 Normal, Paint Paint);

/// <summary>Receives a piece of a road. Everything apart from the owner is explained at <see cref="SceneBuilder"/>.</summary>
internal delegate void AddStructurePiece(Road owner, object key, FlatPass pass, List<TerrainTile> tiles, Func<IEnumerable<SurfaceVertex>> build);

/// <summary>Builds bridges and tunnels: everything about roads that do not lie on the ground.</summary>
internal sealed class StructureBuilder(Ground ground, AddStructurePiece addPiece)
{
    private const float DeckThickness = 1, RailingHeight = 1, RailingThickness = 0.25f;
    private const float PillarSpacing = 28, PillarMinimumHeight = 3;
    private const float TunnelHeight = 5.5f, TunnelRoof = 0.8f, TunnelStep = 2;
    // The ceiling faces down, where shading makes it a lot darker.
    internal static readonly Paint Concrete = new("Bridge concrete", new(0.70f, 0.69f, 0.70f)), Portal = new("Tunnel portal", new(0.60f, 0.57f, 0.56f)),
        TunnelWall = new("Tunnel wall", new(0.44f, 0.42f, 0.44f)), TunnelCeiling = new("Tunnel ceiling", new(0.53f, 0.51f, 0.58f));
    private Library _library = Library.Standard;

    public void Add(World world, List<(Road Road, RoadCurve Curve)> all)
    {
        _library = world.Info.Library;
        var ends = RoadPaint.EndsOf(all);
        var raised = all.Where(r => !r.Road.FollowsGround()).ToList();
        if (raised.Count == 0) return;
        // Where two or more meet, their ends need something round between them.
        var joints = raised.SelectMany(r => new[] { r.Road.StartNode, r.Road.EndNode }).GroupBy(n => n).Where(g => g.Count() > 1)
            .Select(g => (At: world.Get<RoadNode>(g.Key).Position, Roads: ends[g.Key].Where(r => !r.FollowsGround()).ToList())).ToList();

        var leaving = all.SelectMany(r => new[]
        {
            (Node: r.Road.StartNode, r.Road, Way: WayOut(r.Curve, 0)), (Node: r.Road.EndNode, r.Road, Way: WayOut(r.Curve, 1))
        }).ToLookup(x => x.Node);

        // Openings before solids and solids before paint: each pass relies on the one before.
        foreach (var (road, curve) in raised)
            if (road.Structure == RoadStructure.Tunnel)
                addPiece(road, ("hole", curve, road.GetHalfDeck()), FlatPass.Hole, TilesUnder(curve, road), () => TunnelOpenings(curve, road.GetHalfDeck()));

        foreach (var (road, curve) in raised)
        {
            float trimStart = Trim(road.StartNode), trimEnd = Trim(road.EndNode);
            if (road.Structure == RoadStructure.Tunnel)
            {
                var openings = (Start: OpenSides(road, curve, 0, trimStart), End: OpenSides(road, curve, 1, trimEnd));
                addPiece(road, ("tunnel", curve, road.GetHalfDeck(), openings), FlatPass.Structure, TilesUnder(curve, road),
                    () => Tunnel(curve, road.GetHalfDeck(), openings.Start, openings.End));
            }
            else
            {
                addPiece(road, ("deck", curve, road.GetHalfDeck(), trimStart, trimEnd), FlatPass.Structure, [], () => Deck(curve, road.GetHalfDeck(), trimStart, trimEnd));
                AddPillars(road, curve, all);
            }
        }
        foreach (var (at, roads) in joints)
        {
            var radius = roads.Max(r => r.GetHalfDeck());
            if (roads.Any(r => r.Structure == RoadStructure.Bridge))
                addPiece(roads[0], ("joint", at, radius), FlatPass.Structure, [], () => JointSlab(at, radius));
        }

        // The same order as on the ground: pavements, surfaces, lines.
        foreach (var (road, curve) in raised) AddRibbon(road, curve, road.GetHalfDeck(), RoadPaint.Sidewalk);
        foreach (var (at, roads) in joints) AddDisc(roads[0], at, roads.Max(r => r.GetHalfDeck()), RoadPaint.Sidewalk);
        AddMouths(leaving, raised);
        foreach (var (road, curve) in raised) AddRibbon(road, curve, road.GetWidth() / 2, PaintOf(road));
        foreach (var (at, roads) in joints) AddDisc(roads[0], at, roads.Max(r => r.GetWidth() / 2), PaintOf(roads[0]));
        foreach (var (road, curve) in raised)
        {
            if (!road.Lines) continue;
            float trimStart = Trim(road.StartNode), trimEnd = Trim(road.EndNode);
            foreach (var centre in new[] { false, true })
                addPiece(road, ("deck lines", centre, curve, road, trimStart, trimEnd), FlatPass.DeckPaint, [], () =>
                {
                    var line = LineOf(road, curve);
                    return Lifted(line, RoadPaint.LaneLines(road, Flat(line), centre, trimStart, trimEnd),
                        centre ? RoadPaint.YellowLine : RoadPaint.WhiteLine);
                });
        }

        // How long the left and the right wall stay away from a junction: only where a road leaves on that side.
        (float Left, float Right) OpenSides(Road road, RoadCurve curve, float t, float trim)
        {
            var along = WayOut(curve, t) * (t == 0 ? 1 : -1);
            var right = new Vector2(-along.Y, along.X);
            var sides = leaving[t == 0 ? road.StartNode : road.EndNode].Where(l => l.Road != road).Select(l => Vector2.Dot(l.Way, right)).ToList();
            return (sides.Any(s => s < -0.3f) ? trim : 0, sides.Any(s => s > 0.3f) ? trim : 0);
        }

        float Trim(string node) => ends[node].Count() < 3 ? 0 : ends[node].Max(r => r.GetHalfDeck()) + 1;
    }

    // ---- Paint ----

    private Paint PaintOf(Road road) => Paint.Of(_library.SurfaceOf(road.Surface));

    private void AddRibbon(Road road, RoadCurve curve, float halfWidth, Paint paint) =>
        addPiece(road, ("deck ribbon", road.Structure, curve, halfWidth, paint), FlatPass.DeckPaint, [], () =>
        {
            var line = LineOf(road, curve);
            var triangles = new List<Vector2>();
            RoadPaint.Ribbon(Flat(line), 0, halfWidth, triangles);
            return Lifted(line, triangles, paint);
        });

    /// <summary>
    /// Where a ground road comes in from the side at the end of a bridge or tunnel, its surface has to
    /// cross the pavement there. Roads that simply carry on need nothing.
    /// </summary>
    private void AddMouths(ILookup<string, (string Node, Road Road, Vector2 Way)> leaving, List<(Road Road, RoadCurve Curve)> raised)
    {
        foreach (var (road, curve) in raised)
            foreach (var (node, t) in new[] { (road.StartNode, 0f), (road.EndNode, 1f) })
                foreach (var (_, side, way) in leaving[node])
                {
                    if (!side.FollowsGround()) continue;
                    var along = WayOut(curve, t);
                    var cos = Vector2.Dot(along, way);
                    if (cos < -0.5f) continue;
                    // Far enough to reach the outer edge with both corners, however slanted the road is.
                    var sin = Math.Max(0.3f, Math.Abs(along.X * way.Y - along.Y * way.X));
                    Vector2 start = curve.Point(t).Flat(), end = start + way * ((road.GetHalfDeck() + side.GetWidth() / 2 * Math.Abs(cos)) / sin);
                    addPiece(road, ("mouth", curve, t, end, side.GetWidth(), PaintOf(side)), FlatPass.DeckPaint, [], () =>
                    {
                        var triangles = new List<Vector2>();
                        RoadPaint.Ribbon([start, end], 0, side.GetWidth() / 2, triangles);
                        return Lifted(LineOf(road, curve), triangles, PaintOf(side));
                    });
                }
    }

    /// <summary>Which way a road goes when it leaves its start (0) or end (1).</summary>
    private static Vector2 WayOut(RoadCurve curve, float t)
    {
        var way = (curve.Point(t == 0 ? 0.05f : 0.95f) - curve.Point(t)).Flat();
        return way.LengthSquared() < 1e-8f ? Vector2.UnitX : Vector2.Normalize(way);
    }

    private void AddDisc(Road owner, Vector3 center, float radius, Paint paint) =>
        addPiece(owner, ("deck disc", center, radius, paint), FlatPass.DeckPaint, [],
            () => RoadPaint.Disc(center.Flat(), radius).Select(p => new SurfaceVertex(p.Lift(center.Y), Vector3.UnitY, paint)));

    /// <summary>Puts flat triangles on the road surface.</summary>
    private static IEnumerable<SurfaceVertex> Lifted(Vector3[] line, List<Vector2> triangles, Paint paint) =>
        triangles.Select(p => new SurfaceVertex(p.Lift(HeightOn(line, p)), Vector3.UnitY, paint));

    /// <summary>
    /// Height of the line next to a point. It uses the straight pieces that the solid parts are made
    /// of rather than the exact curve, or the paint would sink into the deck.
    /// </summary>
    private static float HeightOn(Vector3[] line, Vector2 p)
    {
        var best = (Distance: float.MaxValue, Height: 0f);
        for (var i = 1; i < line.Length; i++)
        {
            Vector2 a = line[i - 1].Flat(), ab = line[i].Flat() - a;
            var t = ab.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
            var distance = Vector2.DistanceSquared(p, a + ab * t);
            if (distance < best.Distance) best = (distance, float.Lerp(line[i - 1].Y, line[i].Y, t));
        }
        return best.Height;
    }

    private static Vector2[] Flat(Vector3[] line) => [.. line.Select(p => p.Flat())];
    private static Vector3[] LineOf(Road road, RoadCurve curve) => road.Structure == RoadStructure.Tunnel ? TunnelLine(curve) : curve.Sample();

    // ---- Bridges ----

    private static List<SurfaceVertex> Deck(RoadCurve curve, float half, float trimStart, float trimEnd)
    {
        var output = new List<SurfaceVertex>();
        var line = curve.Sample();
        var sides = Sides(line);
        Vector3 down = new(0, -DeckThickness, 0), up = new(0, RailingHeight, 0);
        for (var i = 1; i < line.Length; i++)
        {
            Vector3 a = line[i - 1], b = line[i], sa = sides[i - 1], sb = sides[i];
            Quad(output, a - sa * half, b - sb * half, b + sb * half, a + sa * half, Vector3.UnitY, Concrete);
            Quad(output, a - sa * half + down, b - sb * half + down, b + sb * half + down, a + sa * half + down, -Vector3.UnitY, Concrete);
            foreach (var hand in new[] { -1, 1 })
                Quad(output, a + sa * half * hand, b + sb * half * hand, b + sb * half * hand + down, a + sa * half * hand + down, sa * hand, Concrete);
        }
        foreach (var end in new[] { 0, line.Length - 1 })
        {
            Vector3 left = line[end] - sides[end] * half, right = line[end] + sides[end] * half;
            Quad(output, left, right, right + down, left + down, Vector3.Cross(sides[end], Vector3.UnitY) * (end == 0 ? 1 : -1), Concrete);
        }

        var railing = Trimmed(line, trimStart, trimEnd);
        var railingSides = Sides(railing);
        for (var i = 1; i < railing.Length; i++)
            foreach (var hand in new[] { -1, 1 })
            {
                Vector3 outA = railing[i - 1] + railingSides[i - 1] * half * hand, outB = railing[i] + railingSides[i] * half * hand;
                Vector3 inA = outA - railingSides[i - 1] * RailingThickness * hand, inB = outB - railingSides[i] * RailingThickness * hand;
                Quad(output, outA, outB, outB + up, outA + up, railingSides[i] * hand, Concrete);
                Quad(output, inA, inB, inB + up, inA + up, -railingSides[i] * hand, Concrete);
                Quad(output, outA + up, outB + up, inB + up, inA + up, Vector3.UnitY, Concrete);
            }
        return output;
    }

    private static List<SurfaceVertex> JointSlab(Vector3 center, float radius)
    {
        var output = new List<SurfaceVertex>();
        var disc = RoadPaint.Disc(center.Flat(), radius);
        foreach (var height in new[] { center.Y, center.Y - DeckThickness })
            output.AddRange(disc.Select(p => new SurfaceVertex(p.Lift(height), height == center.Y ? Vector3.UnitY : -Vector3.UnitY, Concrete)));
        for (var i = 0; i < disc.Count; i += 3)
        {
            Vector3 a = disc[i + 1].Lift(center.Y), b = disc[i + 2].Lift(center.Y), down = new(0, -DeckThickness, 0);
            Quad(output, a, b, b + down, a + down, Vector3.Normalize(a - center), Concrete);
        }
        return output;
    }

    private void AddPillars(Road road, RoadCurve curve, List<(Road Road, RoadCurve Curve)> all)
    {
        var length = Length(curve.Sample());
        var spans = Math.Max(1, (int)MathF.Round(length / PillarSpacing));
        // The ends count too: a bridge may be a chain of several roads.
        for (var i = 0; i <= spans; i++)
        {
            var t = i / (float)spans;
            var top = curve.Point(t) - new Vector3(0, DeckThickness, 0);
            var foot = ground.Drop(top);
            if (top.Y - foot.Y < PillarMinimumHeight || StandsOnRoad(foot)) continue;
            var ahead = curve.Point(Math.Min(1, t + 0.01f)) - curve.Point(Math.Max(0, t - 0.01f));
            var along = Vector3.Normalize(ahead with { Y = 0 });
            var half = Math.Min(road.GetHalfDeck() * 0.55f, 5);
            addPiece(road, ("pillar", top, foot, along, half), FlatPass.Structure, [], () => Pillar(top, foot, along, half));
        }

        bool StandsOnRoad(Vector3 foot)
        {
            foreach (var (other, otherCurve) in all)
            {
                if (ReferenceEquals(other, road)) continue;
                var reach = other.GetHalfDeck() + 1.5f;
                if (!otherCurve.MayReach(foot, reach)) continue;
                var closest = otherCurve.Closest(foot);
                var height = other.FollowsGround() ? foot.Y : closest.Point.Y;
                if (closest.Distance < reach && height > foot.Y - 1 && height < curve.Closest(foot).Point.Y - 1) return true;
            }
            return false;
        }
    }

    private static List<SurfaceVertex> Pillar(Vector3 top, Vector3 foot, Vector3 along, float half)
    {
        var output = new List<SurfaceVertex>();
        // A little into the ground, so that it also stands firmly on a slope.
        var down = new Vector3(0, foot.Y - top.Y - 2, 0);
        var side = new Vector3(-along.Z, 0, along.X);
        Vector3[] corners = [side * half + along * 0.7f, side * -half + along * 0.7f, side * -half - along * 0.7f, side * half - along * 0.7f];
        Vector3[] normals = [along, -side, -along, side];
        for (var i = 0; i < 4; i++)
        {
            Vector3 a = top + corners[i], b = top + corners[(i + 1) % 4];
            Quad(output, a, b, b + down, a + down, normals[i], Concrete);
        }
        return output;
    }

    // ---- Tunnels ----

    /// <summary>
    /// One slice through a tunnel. Where there is enough ground on top, the tunnel is closed; where there
    /// is less, it is an open cutting with walls up to the ground.
    /// </summary>
    private readonly record struct Slice(Vector3 Left, Vector3 Center, Vector3 Right, float GroundLeft, float GroundCenter, float GroundRight)
    {
        public float Floor => Center.Y;
        public bool IsClosed => Math.Min(GroundLeft, Math.Min(GroundCenter, GroundRight)) >= Floor + TunnelHeight + TunnelRoof;
        public bool IsBelowGround => Math.Max(GroundLeft, Math.Max(GroundCenter, GroundRight)) > Floor + 0.02f;
    }

    private static Vector3[] TunnelLine(RoadCurve curve)
    {
        // Short steps, because the shape depends on the ground above and not only on the curve.
        var steps = Math.Max(1, (int)(Length(curve.Sample()) / TunnelStep));
        return [.. Enumerable.Range(0, steps + 1).Select(i => curve.Point(i / (float)steps))];
    }

    private Slice[] Slices(RoadCurve curve, float half)
    {
        var line = TunnelLine(curve);
        var sides = Sides(line);
        return [.. line.Select((p, i) =>
        {
            Vector3 left = p - sides[i] * half, right = p + sides[i] * half;
            return new Slice(left, p, right, ground.Height(left), ground.Height(p), ground.Height(right));
        })];
    }

    private List<SurfaceVertex> TunnelOpenings(RoadCurve curve, float half)
    {
        var pieces = new List<Vector2>();
        var slices = Slices(curve, half);
        for (var i = 1; i < slices.Length; i++)
        {
            Slice a = slices[i - 1], b = slices[i];
            if (a.IsClosed && b.IsClosed || !a.IsBelowGround && !b.IsBelowGround) continue;
            Drape.Triangle(ground, a.Left.Flat(), b.Left.Flat(), b.Right.Flat(), pieces);
            Drape.Triangle(ground, a.Left.Flat(), b.Right.Flat(), a.Right.Flat(), pieces);
        }
        return [.. pieces.Select(p => new SurfaceVertex(ground.Drop(p), Vector3.UnitY, default))];
    }

    private List<SurfaceVertex> Tunnel(RoadCurve curve, float half, (float Left, float Right) openStart, (float Left, float Right) openEnd)
    {
        var output = new List<SurfaceVertex>();
        var slices = Slices(curve, half);
        var length = Length([.. slices.Select(s => s.Center)]);
        var travelled = 0f;
        for (var i = 1; i < slices.Length; i++)
        {
            Slice a = slices[i - 1], b = slices[i];
            var closed = a.IsClosed && b.IsClosed;
            var side = Vector3.Normalize((a.Right - a.Left) with { Y = 0 });
            Quad(output, a.Left, b.Left, b.Right, a.Right, Vector3.UnitY, Concrete);

            travelled += Vector3.Distance(a.Center, b.Center);
            // No walls across the mouths of a junction.
            if (travelled >= openStart.Left && travelled <= length - openEnd.Left) Wall(a.Left, b.Left, a.GroundLeft, b.GroundLeft, side);
            if (travelled >= openStart.Right && travelled <= length - openEnd.Right) Wall(a.Right, b.Right, a.GroundRight, b.GroundRight, -side);
            if (closed) Quad(output, Roof(a.Left), Roof(b.Left), Roof(b.Right), Roof(a.Right), -Vector3.UnitY, TunnelCeiling);

            // The portal: a wall above the opening, from the tunnel roof up to the ground.
            var wasClosed = i > 1 && slices[i - 2].IsClosed && a.IsClosed;
            if (i > 1 && closed != wasClosed)
            {
                var outward = Vector3.Normalize((closed ? a.Center - b.Center : b.Center - a.Center) with { Y = 0 });
                Quad(output, Roof(a.Left), Roof(a.Center), a.Center with { Y = a.GroundCenter }, a.Left with { Y = a.GroundLeft }, outward, Portal);
                Quad(output, Roof(a.Center), Roof(a.Right), a.Right with { Y = a.GroundRight }, a.Center with { Y = a.GroundCenter }, outward, Portal);
            }

            void Wall(Vector3 start, Vector3 end, float groundStart, float groundEnd, Vector3 normal)
            {
                // Where the floor is above the ground, the wall becomes a foundation below it.
                Vector3 topStart = closed ? Roof(start) : start with { Y = groundStart }, topEnd = closed ? Roof(end) : end with { Y = groundEnd };
                Quad(output, start, end, topEnd, topStart, normal, closed ? TunnelWall : Portal);
            }
        }
        return output;

        static Vector3 Roof(Vector3 floor) => floor + new Vector3(0, TunnelHeight, 0);
    }

    private List<TerrainTile> TilesUnder(RoadCurve curve, Road road)
    {
        var (min, max) = RoadPaint.Bounds(curve, road.GetHalfDeck());
        return ground.TilesUnder(min, max);
    }

    // ---- Helpers ----

    private static float Length(Vector3[] line) => line.Zip(line.Skip(1), Vector3.Distance).Sum();

    /// <summary>Level unit vectors to the right of each point of a line.</summary>
    private static Vector3[] Sides(Vector3[] line) => [.. line.Select((_, i) =>
    {
        var along = (line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)]) with { Y = 0 };
        return along.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(new(-along.Z, 0, along.X));
    })];

    /// <summary>Cuts a length off both ends. Returns nothing when nothing is left.</summary>
    private static Vector3[] Trimmed(Vector3[] line, float start, float end)
    {
        if (start <= 0 && end <= 0) return line;
        var stop = Length(line) - end;
        if (start >= stop) return [];
        var result = new List<Vector3>();
        var travelled = 0f;
        for (var i = 1; i < line.Length; i++)
        {
            var length = Vector3.Distance(line[i - 1], line[i]);
            float first = Math.Max(start - travelled, 0), last = Math.Min(stop - travelled, length);
            if (first < last)
            {
                if (result.Count == 0) result.Add(Vector3.Lerp(line[i - 1], line[i], first / length));
                result.Add(Vector3.Lerp(line[i - 1], line[i], last / length));
            }
            travelled += length;
        }
        return [.. result];
    }

    private static void Quad(List<SurfaceVertex> output, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Paint paint)
        => output.AddRange([new(a, normal, paint), new(b, normal, paint), new(c, normal, paint), new(a, normal, paint), new(c, normal, paint), new(d, normal, paint)]);
}
