using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Geometry;

/// <summary>A turned rectangle, seen from above.</summary>
/// <param name="Center">Its middle.</param>
/// <param name="AxisX">Direction of its width, with length 1. Its depth is at a right angle to it.</param>
/// <param name="Half">Half its width and depth.</param>
public readonly record struct Footprint(Vector2 Center, Vector2 AxisX, Vector2 Half)
{
    public static Footprint Of(WorldObject obj)
    {
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(obj.Rotation));
        return new(obj.Position.Flat(), new(cos, -sin), obj.Size.Flat() / 2);
    }

    /// <summary>A strip along a line, such as a piece of road.</summary>
    public static Footprint Along(Vector2 from, Vector2 to, float halfWidth)
    {
        var length = Vector2.Distance(from, to);
        return new((from + to) / 2, length > 0 ? (to - from) / length : Vector2.UnitX, new(length / 2, halfWidth));
    }

    public Vector2 AxisZ => new(-AxisX.Y, AxisX.X);
    /// <summary>Half the size of the upright rectangle around it.</summary>
    public Vector2 Reach => Vector2.Abs(AxisX) * Half.X + Vector2.Abs(AxisZ) * Half.Y;

    public Vector2[] Corners()
    {
        Vector2 x = AxisX * Half.X, z = AxisZ * Half.Y;
        return [Center - x - z, Center + x - z, Center + x + z, Center - x + z];
    }

    /// <summary>Whether two rectangles are closer together than a gap. Exact, except that corners keep slightly more distance.</summary>
    public bool IsCloserThan(float gap, Footprint other)
    {
        var between = other.Center - Center;
        foreach (var axis in (ReadOnlySpan<Vector2>)[AxisX, AxisZ, other.AxisX, other.AxisZ])
            if (Math.Abs(Vector2.Dot(between, axis)) - Extent(axis) - other.Extent(axis) >= gap - 0.001f) return false;
        return true;
    }

    private float Extent(Vector2 axis) => Math.Abs(Vector2.Dot(AxisX, axis)) * Half.X + Math.Abs(Vector2.Dot(AxisZ, axis)) * Half.Y;
}
