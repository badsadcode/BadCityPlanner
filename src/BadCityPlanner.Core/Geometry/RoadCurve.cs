using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Geometry;

/// <summary>The centre line of a road as a cubic Bezier. Straight roads get evenly spaced control points.</summary>
public readonly record struct RoadCurve(Vector3 P0, Vector3 P1, Vector3 P2, Vector3 P3)
{
    public static RoadCurve Of(Road road, Vector3 start, Vector3 end)
    {
        // Lifting both inner control points by 4/3 lifts the middle of the curve by exactly 1.
        var lift = new Vector3(0, road.FollowsGround() ? 0 : road.Arch * 4 / 3, 0);
        return new(
            start,
            start + (road.StartHandle ?? (end - start) / 3) + lift,
            end + (road.EndHandle ?? (start - end) / 3) + lift,
            end);
    }

    public Vector3 Point(float t)
    {
        var u = 1 - t;
        return u * u * u * P0 + 3 * u * u * t * P1 + 3 * u * t * t * P2 + t * t * t * P3;
    }

    /// <summary>Points along the curve at evenly spaced t. Straight curves need only their two ends.</summary>
    public Vector3[] Sample()
    {
        var points = new Vector3[SegmentCount + 1];
        for (var i = 0; i < points.Length; i++) points[i] = Point(i / (float)SegmentCount);
        return points;
    }

    /// <summary>Finds the closest point to <paramref name="position"/>, ignoring height.</summary>
    public (float T, Vector3 Point, float Distance) Closest(Vector3 position)
    {
        var points = Sample();
        var target = position.Flat();
        var best = (T: 0f, Point: P0, Distance: float.MaxValue);
        for (var i = 0; i < points.Length - 1; i++)
        {
            Vector2 a = points[i].Flat(), ab = points[i + 1].Flat() - a;
            var s = ab.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(target - a, ab) / ab.LengthSquared(), 0, 1);
            var distance = Vector2.Distance(target, a + ab * s);
            if (distance < best.Distance) best = ((i + s) / SegmentCount, default, distance);
        }
        return best with { Point = Point(best.T) };
    }

    /// <summary>Where the straight line from a to b crosses this curve, sorted along the curve.</summary>
    public List<(float CurveT, float LineT)> Crossings(Vector3 a, Vector3 b)
    {
        var result = new List<(float, float)>();
        var points = Sample();
        Vector2 origin = a.Flat(), line = b.Flat() - origin;
        for (var i = 0; i < points.Length - 1; i++)
        {
            Vector2 start = points[i].Flat(), piece = points[i + 1].Flat() - start;
            var cross = Cross(line, piece);
            // Compared to the lengths: roads that continue each other would otherwise cross somewhere because of rounding.
            if (Math.Abs(cross) <= 1e-4f * line.Length() * piece.Length()) continue;
            var lineT = Cross(start - origin, piece) / cross;
            var pieceT = Cross(start - origin, line) / cross;
            var isLast = i == points.Length - 2;
            if (lineT is >= 0 and <= 1 && pieceT >= 0 && (isLast ? pieceT <= 1 : pieceT < 1))
                result.Add(((i + pieceT) / SegmentCount, lineT));
        }
        return result;
    }

    public (RoadCurve First, RoadCurve Second) Split(float t)
    {
        Vector3 a = Vector3.Lerp(P0, P1, t), b = Vector3.Lerp(P1, P2, t), c = Vector3.Lerp(P2, P3, t);
        Vector3 ab = Vector3.Lerp(a, b, t), bc = Vector3.Lerp(b, c, t);
        var middle = Vector3.Lerp(ab, bc, t);
        return (new(P0, a, ab, middle), new(middle, bc, c, P3));
    }

    /// <summary>The stretch between two places on the curve, with exactly the same shape.</summary>
    public RoadCurve Part(float from, float to)
    {
        var start = to <= 0 ? this : Split(to).First;
        return from <= 0 ? start : start.Split(from / to).Second;
    }

    /// <summary>Quick test: false means that no part of the curve is this close to the position, seen from above.</summary>
    public bool MayReach(Vector3 position, float distance)
    {
        // The curve stays inside the box around its control points.
        Vector3 min = Vector3.Min(Vector3.Min(P0, P1), Vector3.Min(P2, P3)), max = Vector3.Max(Vector3.Max(P0, P1), Vector3.Max(P2, P3));
        return position.X >= min.X - distance && position.X <= max.X + distance
            && position.Z >= min.Z - distance && position.Z <= max.Z + distance;
    }

    /// <summary>Where a ray meets the road surface, when the surface is at the height of the curve.</summary>
    public Vector3? Hit(Ray ray, float halfWidth)
    {
        // Start from a level plane and correct its height until it fits the curve at that place.
        var height = Point(0.5f).Y;
        for (var i = 0; i < 12; i++)
        {
            if (ray.HitGround(height) is not { } hit) return null;
            var closest = Closest(hit);
            if (Math.Abs(closest.Point.Y - height) < 0.05f) return closest.Distance <= halfWidth ? hit : null;
            height = closest.Point.Y;
        }
        return null;
    }

    private int SegmentCount => IsStraight ? 1 : 24;
    private bool IsStraight =>
        Vector3.DistanceSquared(P1, Vector3.Lerp(P0, P3, 1 / 3f)) < 1e-4f &&
        Vector3.DistanceSquared(P2, Vector3.Lerp(P0, P3, 2 / 3f)) < 1e-4f;

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}

public static class VectorExtensions
{
    /// <summary>Drops the height: world X/Z becomes 2D X/Y.</summary>
    public static Vector2 Flat(this Vector3 v) => new(v.X, v.Z);
    public static Vector3 Lift(this Vector2 v, float height = 0) => new(v.X, height, v.Y);
}
