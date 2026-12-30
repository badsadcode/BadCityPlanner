using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <param name="Name">Name of the material in exports.</param>
/// <param name="Color">Colour on screen.</param>
/// <param name="IsLiquid">Whether it looks wet.</param>
internal readonly record struct Paint(string Name, Vector3 Color, bool IsLiquid = false)
{
    public static Paint Of(SurfaceType surface) => new(surface.Name, WorldColor.Parse(surface.Color), surface.Liquid);

    /// <summary>What lies under a liquid that is the base ground.</summary>
    public static Paint BedOf(SurfaceType liquid, Library library) => liquid.Bed is { } bed && !library.IsLiquid(bed)
        ? Of(library.SurfaceOf(bed)) : new($"{liquid.Name} bed", WorldColor.Parse(liquid.Color) * 0.6f);
}

/// <summary>Flat triangles for the ground, before they follow its shape. Later coats cover earlier ones.</summary>
/// <param name="Key">Everything the triangles depend on.</param>
/// <param name="Min">North-west corner of a box around them.</param>
/// <param name="Max">South-east corner of that box.</param>
/// <param name="Paint">What the whole coat is made of.</param>
/// <param name="Triangles">Makes the corners, three per triangle.</param>
internal readonly record struct Coat(object Key, Vector2 Min, Vector2 Max, Paint Paint, Func<List<Vector2>> Triangles)
{
    /// <summary>The same shape as one convex outline, when it is one.</summary>
    public Vector2[]? Outline { get; init; }
}

/// <summary>What roads look like from above: pavements, surfaces and lines. The editor and the exporter share it.</summary>
internal static class RoadPaint
{
    public static readonly Paint Sidewalk = new("Pavement", new(0.66f, 0.65f, 0.66f)),
        WhiteLine = new("White line", new(0.85f, 0.85f, 0.85f)), YellowLine = new("Yellow line", new(0.93f, 0.72f, 0.25f));

    public static List<(Road Road, RoadCurve Curve)> RoadsOf(World world) => [.. world.All<Road>().Select(r => (r, world.CurveOf(r)))];

    /// <summary>The coats of all ground roads, in painting order. Bridges and tunnels only count for the size of junctions.</summary>
    public static IEnumerable<Coat> Coats(World world, List<(Road Road, RoadCurve Curve)> allRoads)
    {
        var roads = allRoads.Where(r => r.Road.FollowsGround()).ToList();
        var allEnds = EndsOf(allRoads);
        var ends = EndsOf(roads);

        // All pavements first, then the surfaces on top: they cut the junctions open by themselves.
        foreach (var (road, curve) in roads)
            if (road.SidewalkWidth > 0) yield return RibbonCoat(curve, road.GetWidth() / 2 + road.SidewalkWidth, Sidewalk);
        foreach (var node in ends)
            if (node.Any(r => r.SidewalkWidth > 0))
                yield return DiscCoat(world.Get<RoadNode>(node.Key).Position.Flat(),
                    node.Where(r => r.SidewalkWidth > 0).Max(r => r.GetWidth() / 2 + r.SidewalkWidth), Sidewalk);

        var library = world.Info.Library;
        foreach (var surface in roads.Select(r => r.Road.Surface).Distinct().OrderBy(s => library.FindSurface(s) is { } found ? library.Surfaces.IndexOf(found) : -1))
        {
            var paint = Paint.Of(library.SurfaceOf(surface));
            foreach (var (road, curve) in roads)
                if (road.Surface == surface) yield return RibbonCoat(curve, road.GetWidth() / 2, paint);
            foreach (var node in ends)
                if (node.Any(r => r.Surface == surface))
                    yield return DiscCoat(world.Get<RoadNode>(node.Key).Position.Flat(),
                        node.Where(r => r.Surface == surface).Max(r => r.GetWidth() / 2), paint);
        }

        foreach (var (road, curve) in roads)
        {
            if (!road.Lines) continue;
            float trimStart = JunctionRadius(road.StartNode), trimEnd = JunctionRadius(road.EndNode);
            var (min, max) = Bounds(curve, road.GetWidth() / 2);
            foreach (var centre in new[] { false, true })
                yield return new(("lines", centre, curve, road, trimStart, trimEnd), min, max, centre ? YellowLine : WhiteLine,
                    () => LaneLines(road, FlatLine(curve), centre, trimStart, trimEnd));
        }

        float JunctionRadius(string node) =>
            allEnds[node].Count() < 3 ? 0 : allEnds[node].Max(r => r.GetWidth() / 2 + r.SidewalkWidth) + 1;
    }

    /// <summary>The roads that start or end at each node.</summary>
    public static ILookup<string, Road> EndsOf(IEnumerable<(Road Road, RoadCurve Curve)> roads) =>
        roads.SelectMany(r => new[] { (Node: r.Road.StartNode, r.Road), (Node: r.Road.EndNode, r.Road) }).ToLookup(x => x.Node, x => x.Road);

    private static Coat RibbonCoat(RoadCurve curve, float halfWidth, Paint paint)
    {
        var (min, max) = Bounds(curve, halfWidth);
        return new(("ribbon", curve, halfWidth, paint), min, max, paint, () =>
        {
            var triangles = new List<Vector2>();
            Ribbon(FlatLine(curve), 0, halfWidth, triangles);
            return triangles;
        });
    }

    private static Coat DiscCoat(Vector2 center, float radius, Paint paint) =>
        new(("disc", center, radius, paint), center - new Vector2(radius), center + new Vector2(radius), paint, () => Disc(center, radius))
        {
            Outline = Circle(center, radius)
        };

    /// <summary>The line between directions (centre) or the ones between lanes of the same direction.</summary>
    public static List<Vector2> LaneLines(Road road, Vector2[] line, bool centre, float trimStart, float trimEnd)
    {
        var triangles = new List<Vector2>();
        for (var i = 1; i < road.Lanes; i++)
        {
            if (centre != (!road.OneWay && i * 2 == road.Lanes)) continue;
            var offset = (i - road.Lanes / 2f) * road.LaneWidth;
            var dash = centre && road.Lanes > 2 ? float.MaxValue : 3f;
            Dashes(line, offset, dash, 5, trimStart, trimEnd, triangles);
        }
        return triangles;
    }

    /// <summary>A curve never leaves the box around its four control points.</summary>
    public static (Vector2 Min, Vector2 Max) Bounds(RoadCurve curve, float margin)
    {
        Vector2[] points = [curve.P0.Flat(), curve.P1.Flat(), curve.P2.Flat(), curve.P3.Flat()];
        return (points.Aggregate(Vector2.Min) - new Vector2(margin), points.Aggregate(Vector2.Max) + new Vector2(margin));
    }

    private static void Dashes(Vector2[] line, float offset, float dash, float gap, float trimStart, float trimEnd, List<Vector2> output)
    {
        var lengths = new float[line.Length];
        for (var i = 1; i < line.Length; i++) lengths[i] = lengths[i - 1] + Vector2.Distance(line[i - 1], line[i]);
        var end = lengths[^1] - trimEnd;
        for (var start = trimStart; start < end; start += dash + gap)
        {
            var stop = Math.Min(start + dash, end);
            var piece = new List<Vector2> { At(start) };
            for (var i = 0; i < line.Length; i++)
                if (lengths[i] > start && lengths[i] < stop) piece.Add(line[i]);
            piece.Add(At(stop));
            Ribbon([.. piece], offset, 0.09f, output);
        }

        Vector2 At(float distance)
        {
            var i = 1;
            while (i < line.Length - 1 && lengths[i] < distance) i++;
            var length = lengths[i] - lengths[i - 1];
            return length <= 0 ? line[i] : Vector2.Lerp(line[i - 1], line[i], (distance - lengths[i - 1]) / length);
        }
    }

    private static Vector2[] FlatLine(RoadCurve curve) => [.. curve.Sample().Select(p => p.Flat())];

    public static void Ribbon(Vector2[] line, float offset, float halfWidth, List<Vector2> output)
    {
        Vector2 previousLeft = default, previousRight = default;
        for (var i = 0; i < line.Length; i++)
        {
            var along = line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)];
            if (along.LengthSquared() < 1e-8f) along = Vector2.UnitX;
            var side = Vector2.Normalize(new(-along.Y, along.X));
            Vector2 left = line[i] + side * (offset - halfWidth), right = line[i] + side * (offset + halfWidth);
            if (i > 0) output.AddRange([previousLeft, left, right, previousLeft, right, previousRight]);
            (previousLeft, previousRight) = (left, right);
        }
    }

    public static List<Vector2> Disc(Vector2 center, float radius)
    {
        var circle = Circle(center, radius);
        return [.. Enumerable.Range(0, circle.Length).SelectMany(i => new[] { center, circle[i], circle[(i + 1) % circle.Length] })];
    }

    private static Vector2[] Circle(Vector2 center, float radius) => [.. Enumerable.Range(0, 32).Select(i =>
    {
        var (sin, cos) = MathF.SinCos(i * MathF.Tau / 32);
        return center + new Vector2(cos, sin) * radius;
    })];
}
