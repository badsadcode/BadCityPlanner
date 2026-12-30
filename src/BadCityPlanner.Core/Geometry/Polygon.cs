using System.Numerics;

namespace BadCityPlanner.Core.Geometry;

public static class Polygon
{
    public static float SignedArea(IReadOnlyList<Vector2> points)
    {
        var sum = 0f;
        for (var i = 0; i < points.Count; i++)
        {
            Vector2 a = points[i], b = points[(i + 1) % points.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2;
    }

    public static bool Contains(IReadOnlyList<Vector2> points, Vector2 p)
    {
        var inside = false;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
        {
            Vector2 a = points[i], b = points[j];
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>
    /// Ear clipping. Returns indices, three per triangle. Self-intersecting outlines give an
    /// imperfect fill rather than an error, because users draw them all the time by accident.
    /// </summary>
    public static List<int> Triangulate(IReadOnlyList<Vector2> points)
    {
        var triangles = new List<int>();
        var left = Enumerable.Range(0, points.Count).ToList();
        if (SignedArea(points) < 0) left.Reverse();

        while (left.Count > 3)
        {
            var ear = left.FindIndex(i => IsEar(points, left, left.IndexOf(i)));
            if (ear < 0) ear = 0;
            Clip(ear);
        }
        if (left.Count == 3) triangles.AddRange(left);
        return triangles;

        void Clip(int at)
        {
            triangles.AddRange([left[(at + left.Count - 1) % left.Count], left[at], left[(at + 1) % left.Count]]);
            left.RemoveAt(at);
        }
    }

    private static bool IsEar(IReadOnlyList<Vector2> points, List<int> left, int at)
    {
        int ia = left[(at + left.Count - 1) % left.Count], ib = left[at], ic = left[(at + 1) % left.Count];
        Vector2 a = points[ia], b = points[ib], c = points[ic];
        if (Side(a, b, c) <= 0) return false;
        foreach (var i in left)
        {
            if (i == ia || i == ib || i == ic) continue;
            var p = points[i];
            if (Side(a, b, p) >= 0 && Side(b, c, p) >= 0 && Side(c, a, p) >= 0) return false;
        }
        return true;
    }

    private static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
}
