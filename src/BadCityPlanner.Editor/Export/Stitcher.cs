using System.Numerics;
using BadCityPlanner.Core.Geometry;

namespace BadCityPlanner.Editor.Export;

/// <summary>
/// Makes neighbouring pieces share their corners. Where a corner of one piece touches the middle of
/// another one's edge, rounding would leave pinholes that sparkle; so that edge gets a corner there too.
/// </summary>
internal sealed class Stitcher
{
    /// <summary>Corners closer than this, seen from above, are the same corner.</summary>
    private const float Same = 0.002f;
    private const float Cell = 4;

    private readonly Dictionary<(int X, int Z), List<(Vector3 Position, LayerKind Kind)>> _corners = [];

    /// <summary>Registers a piece and returns it with its corners moved onto known ones. Do this for all pieces first.</summary>
    public Vector3[] Weld(LayerKind kind, Vector3[] outline)
    {
        var result = new List<Vector3>(outline.Length);
        foreach (var corner in outline)
        {
            var welded = Weld(kind, corner);
            if (result.Count == 0 || result[^1] != welded && result[0] != welded) result.Add(welded);
        }
        return [.. result];
    }

    /// <summary>The upward facing triangles of a welded piece, with all corners that others have on its edges.</summary>
    public List<Vector3> Triangles(LayerKind kind, Vector3[] outline)
    {
        // Welding turns a splinter into a line, and its neighbours then touch each other.
        if (outline.Length < 3) return [];
        var full = new List<Vector3>();
        for (var i = 0; i < outline.Length; i++)
        {
            full.Add(outline[i]);
            AddBetween(kind, outline[i], outline[(i + 1) % outline.Length], full);
        }

        var triangles = new List<Vector3>();
        if (full.Count == outline.Length)
            for (var i = 1; i < full.Count - 1; i++) triangles.AddRange([full[0], full[i + 1], full[i]]);
        else
        {
            // Several corners on one line: only a fan around the middle has no flat triangles.
            var center = full.Aggregate(Vector3.Add) / full.Count;
            for (var i = 0; i < full.Count; i++) triangles.AddRange([center, full[(i + 1) % full.Count], full[i]]);
        }
        return triangles;
    }

    private Vector3 Weld(LayerKind kind, Vector3 corner)
    {
        for (var z = Index(corner.Z - Same); z <= Index(corner.Z + Same); z++)
            for (var x = Index(corner.X - Same); x <= Index(corner.X + Same); x++)
                foreach (var (position, other) in _corners.GetValueOrDefault((x, z), []))
                    if (Vector2.DistanceSquared(position.Flat(), corner.Flat()) < Same * Same && Touches(kind, other, position.Y - corner.Y)) return position;
        var key = (Index(corner.X), Index(corner.Z));
        if (!_corners.TryGetValue(key, out var list)) _corners[key] = list = [];
        list.Add((corner, kind));
        return corner;
    }

    private void AddBetween(LayerKind kind, Vector3 from, Vector3 to, List<Vector3> output)
    {
        Vector2 start = from.Flat(), edge = to.Flat() - start;
        var length = edge.Length();
        var found = new List<(float T, Vector3 Position)>();
        Vector2 min = Vector2.Min(start, to.Flat()) - new Vector2(Same), max = Vector2.Max(start, to.Flat()) + new Vector2(Same);
        for (var z = Index(min.Y); z <= Index(max.Y); z++)
            for (var x = Index(min.X); x <= Index(max.X); x++)
                foreach (var (position, other) in _corners.GetValueOrDefault((x, z), []))
                {
                    var offset = position.Flat() - start;
                    var along = Vector2.Dot(offset, edge) / length;
                    if (along <= Same || along >= length - Same) continue;
                    if (Math.Abs(offset.X * edge.Y - offset.Y * edge.X) / length > Same) continue;
                    if (Touches(kind, other, position.Y - float.Lerp(from.Y, to.Y, along / length))) found.Add((along, position));
                }
        output.AddRange(found.OrderBy(f => f.T).Select(f => f.Position));
    }

    /// <summary>Decks only roughly match the ground and each other. The bottom of shallow water must stay below it.</summary>
    private static bool Touches(LayerKind a, LayerKind b, float gap) => Math.Abs(gap) < (a, b) switch
    {
        (LayerKind.Raised, not LayerKind.Water) or (not LayerKind.Water, LayerKind.Raised) => SurfaceCutter.SameDeck,
        (LayerKind.Water, LayerKind.Ground) or (LayerKind.Ground, LayerKind.Water) => SurfaceCutter.SeaReach + SurfaceCutter.SameHeight,
        _ => SurfaceCutter.SameHeight
    };

    private static int Index(float metres) => (int)MathF.Floor(metres / Cell);
}
