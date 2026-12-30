using System.Numerics;
using BadCityPlanner.Core.Geometry;

namespace BadCityPlanner.Editor.Export;

/// <summary>Cutting convex outlines. All outlines have a positive <see cref="Polygon.SignedArea"/>.</summary>
internal static class Convex
{
    /// <summary>Square metres below which a shape is a rounding error.</summary>
    private const float Nothing = 1e-6f;

    /// <summary>An outline with the right direction, or null when the triangle is flat.</summary>
    public static Vector2[]? Triangle(Vector2 a, Vector2 b, Vector2 c) => Polygon.SignedArea([a, b, c]) switch
    {
        > Nothing => [a, b, c],
        < -Nothing => [a, c, b],
        _ => null
    };

    public static Vector2[] Rectangle(Vector2 min, Vector2 max) => [min, new(max.X, min.Y), max, new(min.X, max.Y)];

    public static Vector2 Center(Vector2[] shape) => shape.Aggregate(Vector2.Add) / shape.Length;

    /// <summary>The part of a shape inside the cutter, or null. Returns the same array when all of it is inside.</summary>
    public static Vector2[]? Inside(Vector2[] shape, Vector2[] cutter, List<Vector2[]>? outside = null)
    {
        for (var i = 0; i < cutter.Length; i++)
        {
            Vector2 from = cutter[i], edge = cutter[(i + 1) % cutter.Length] - from;
            var inward = new Vector2(-edge.Y, edge.X);
            var distances = new float[shape.Length];
            float lowest = 0, highest = 0;
            // Closer than this counts as on the edge, or shared edges would leave splinters.
            var tolerance = 1e-4f * edge.Length();
            for (var k = 0; k < shape.Length; k++)
            {
                var d = Vector2.Dot(shape[k] - from, inward);
                distances[k] = Math.Abs(d) < tolerance ? 0 : d;
                (lowest, highest) = (Math.Min(lowest, distances[k]), Math.Max(highest, distances[k]));
            }
            if (highest <= 0) return null;
            if (lowest >= 0) continue;
            if (outside is not null && Half(shape, distances, -1) is { } rest) outside.Add(rest);
            if (Half(shape, distances, 1) is not { } kept) return null;
            shape = kept;
        }
        return shape;
    }

    /// <summary>The part of a shape where a linear function is not negative, or null.</summary>
    public static Vector2[]? Where(Vector2[] shape, Func<Vector2, float> function)
    {
        var distances = Array.ConvertAll(shape, p => Math.Abs(function(p)) < 1e-4f ? 0 : function(p));
        return distances.Max() <= 0 && distances.Min() < 0 ? null : distances.Min() >= 0 ? shape : Half(shape, distances, 1);
    }

    private static Vector2[]? Half(Vector2[] shape, float[] distances, int side)
    {
        var kept = new List<Vector2>(shape.Length + 1);
        for (var i = 0; i < shape.Length; i++)
        {
            var next = (i + 1) % shape.Length;
            float d = distances[i] * side, dNext = distances[next] * side;
            if (d >= 0) kept.Add(shape[i]);
            if (d > 0 && dNext < 0 || d < 0 && dNext > 0) kept.Add(Vector2.Lerp(shape[i], shape[next], d / (d - dNext)));
        }
        return kept.Count >= 3 && Polygon.SignedArea(kept) > Nothing ? [.. kept] : null;
    }
}
