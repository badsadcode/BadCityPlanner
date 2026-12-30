using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Geometry;

/// <summary>
/// Cuts flat shapes along the terrain grid, so that every piece lies on exactly one terrain triangle.
/// Lifting the corners to the ground then makes the shape follow the hills without gaps.
/// </summary>
public static class Drape
{
    private const int Cell = TerrainTile.CellSize;
    // A triangle gains at most one corner for each of the five cuts.
    private const int MaxCorners = 8;

    /// <summary>Adds the pieces of triangle a, b, c to <paramref name="output"/>, three corners each.</summary>
    public static void Triangle(Ground ground, Vector2 a, Vector2 b, Vector2 c, List<Vector2> output)
    {
        Vector2 min = Vector2.Min(a, Vector2.Min(b, c)), max = Vector2.Max(a, Vector2.Max(b, c));
        if (ground.TilesUnder(min, max).Count == 0)
        {
            output.AddRange([a, b, c]);
            return;
        }

        ReadOnlySpan<Vector2> triangle = [a, b, c];
        Span<Vector2> scratch = stackalloc Vector2[MaxCorners], row = stackalloc Vector2[MaxCorners],
            square = stackalloc Vector2[MaxCorners], half = stackalloc Vector2[MaxCorners];
        for (var z = Index(min.Y); z <= Index(max.Y); z++)
        {
            var count = Cut(triangle, scratch, Vector2.UnitY, z * Cell);
            count = Cut(scratch[..count], row, -Vector2.UnitY, -(z + 1) * Cell);
            if (count < 3) continue;
            var inRow = row[..count];
            float west = float.MaxValue, east = float.MinValue;
            foreach (var p in inRow) (west, east) = (Math.Min(west, p.X), Math.Max(east, p.X));

            for (var x = Index(west); x <= Index(east); x++)
            {
                count = Cut(inRow, scratch, Vector2.UnitX, x * Cell);
                count = Cut(scratch[..count], square, -Vector2.UnitX, -(x + 1) * Cell);
                if (count < 3) continue;
                var inCell = square[..count];
                var diagonal = (x - z) * Cell;
                AddFan(half[..Cut(inCell, half, new(1, -1), diagonal)], output);
                AddFan(half[..Cut(inCell, half, new(-1, 1), -diagonal)], output);
            }
        }
    }

    /// <summary>Adds the part of triangle a, b, c inside a rectangle to <paramref name="output"/>, as triangles.</summary>
    public static void Clip(Vector2 a, Vector2 b, Vector2 c, Vector2 min, Vector2 max, List<Vector2> output)
    {
        Span<Vector2> one = stackalloc Vector2[MaxCorners], two = stackalloc Vector2[MaxCorners];
        var count = Cut([a, b, c], one, Vector2.UnitX, min.X);
        count = Cut(one[..count], two, -Vector2.UnitX, -max.X);
        count = Cut(two[..count], one, Vector2.UnitY, min.Y);
        count = Cut(one[..count], two, -Vector2.UnitY, -max.Y);
        AddFan(two[..count], output);
    }

    private static int Index(float metres) => (int)MathF.Floor(metres / Cell);

    /// <summary>Keeps the part of a convex shape where dot(normal, p) is at least <paramref name="limit"/>.</summary>
    private static int Cut(ReadOnlySpan<Vector2> shape, Span<Vector2> kept, Vector2 normal, float limit)
    {
        var count = 0;
        for (var i = 0; i < shape.Length; i++)
        {
            Vector2 p = shape[i], next = shape[(i + 1) % shape.Length];
            float side = Vector2.Dot(normal, p) - limit, nextSide = Vector2.Dot(normal, next) - limit;
            if (side >= 0) kept[count++] = p;
            if (side > 0 && nextSide < 0 || side < 0 && nextSide > 0) kept[count++] = Vector2.Lerp(p, next, side / (side - nextSide));
        }
        return count;
    }

    private static void AddFan(ReadOnlySpan<Vector2> shape, List<Vector2> output)
    {
        for (var i = 1; i < shape.Length - 1; i++)
        {
            Vector2 a = shape[0], ab = shape[i] - a, ac = shape[i + 1] - a;
            if (Math.Abs(ab.X * ac.Y - ab.Y * ac.X) < 1e-6f) continue;
            output.Add(a);
            output.Add(shape[i]);
            output.Add(shape[i + 1]);
        }
    }
}
