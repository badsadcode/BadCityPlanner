using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Geometry;

/// <summary>
/// The shape of the ground at one moment. Each grid cell is two flat triangles, split from its
/// north-west to its south-east corner; heights in between match those triangles exactly.
/// </summary>
public sealed class Ground
{
    private const int Cell = TerrainTile.CellSize, Points = TerrainTile.Points;
    private const float LongestRay = 12000, CarryTolerance = 0.5f;

    private readonly Dictionary<(int X, int Z), TerrainTile> _tiles;
    // Neighbouring lookups nearly always want the same tile.
    private (int X, int Z) _lastKey = (int.MinValue, 0);
    private TerrainTile? _lastTile;

    public Ground(IEnumerable<TerrainTile> tiles)
    {
        _tiles = tiles.ToDictionary(t => (t.X, t.Z));
        Lowest = _tiles.Values.Select(t => t.Lowest).Append(0).Min();
        Highest = _tiles.Values.Select(t => t.Highest).Append(0).Max();
    }

    public float Lowest { get; }
    public float Highest { get; }

    /// <summary>Height of a grid point.</summary>
    public float this[int x, int z] =>
        TileAt(x >> 6, z >> 6) is { } tile ? tile.Heights[(z & Points - 1) * Points + (x & Points - 1)] : 0;

    public TerrainTile? TileAt(int x, int z)
    {
        if (_lastKey == (x, z)) return _lastTile;
        _lastKey = (x, z);
        return _lastTile = _tiles.GetValueOrDefault((x, z));
    }

    public float Height(Vector2 position)
    {
        if (_tiles.Count == 0) return 0;
        var (x, z, u, v) = Locate(position);
        float corner = this[x, z], opposite = this[x + 1, z + 1];
        if (u >= v)
        {
            var east = this[x + 1, z];
            return corner + u * (east - corner) + v * (opposite - east);
        }
        var south = this[x, z + 1];
        return corner + v * (south - corner) + u * (opposite - south);
    }

    /// <summary>Whether something at this position is on the ground, rather than above or below it.</summary>
    public bool Carries(Vector3 position) => Math.Abs(position.Y - Height(position)) <= CarryTolerance;

    public float Height(Vector3 position) => Height(position.Flat());
    public Vector3 Drop(Vector3 position) => position with { Y = Height(position) };
    public Vector3 Drop(Vector2 position) => position.Lift(Height(position));

    /// <summary>A smooth upward normal, for shading.</summary>
    public Vector3 Normal(Vector2 position)
    {
        if (_tiles.Count == 0) return Vector3.UnitY;
        var (x, z, u, v) = Locate(position);
        var slope = Vector2.Lerp(
            Vector2.Lerp(Slope(x, z), Slope(x + 1, z), u),
            Vector2.Lerp(Slope(x, z + 1), Slope(x + 1, z + 1), u), v);
        return Vector3.Normalize(new(-slope.X, 1, -slope.Y));

        Vector2 Slope(int gx, int gz) =>
            new Vector2(this[gx + 1, gz] - this[gx - 1, gz], this[gx, gz + 1] - this[gx, gz - 1]) / (2 * Cell);
    }

    /// <summary>Where a ray first meets the ground, or null when it points at the sky.</summary>
    public Vector3? Hit(Ray ray)
    {
        if (_tiles.Count == 0) return ray.HitGround();
        var (origin, direction) = (ray.Origin, ray.Direction);
        var across = direction.Flat().Length();
        if (across < 1e-5f) return direction.Y < 0 ? Drop(origin) : null;

        // Only the part of the ray between the highest and the lowest ground matters.
        float start = 0, end = LongestRay;
        if (origin.Y > Highest)
        {
            if (direction.Y >= 0) return null;
            start = (Highest - origin.Y) / direction.Y;
        }
        if (direction.Y < 0) end = Math.Min(start + LongestRay, (Lowest - origin.Y) / direction.Y + 0.01f);

        // Steps of half a cell cannot jump over anything worth clicking.
        var step = Cell / 2f / across;
        var above = start;
        for (var t = start; t < end + step; t += step)
        {
            var here = Math.Min(t, end);
            if (!IsBelow(here))
            {
                above = here;
                continue;
            }
            var below = here;
            for (var i = 0; i < 16; i++)
            {
                var middle = (above + below) / 2;
                if (IsBelow(middle)) below = middle;
                else above = middle;
            }
            return Drop(origin + direction * below);
        }
        return null;

        bool IsBelow(float t)
        {
            var point = origin + direction * t;
            return point.Y <= Height(point);
        }
    }

    /// <summary>
    /// Tiles whose cells are not all flat at zero. That includes the northern and western neighbours
    /// of stored tiles, because their last cells touch the stored heights.
    /// </summary>
    public HashSet<(int X, int Z)> ShapedTiles() =>
        [.. _tiles.Keys.SelectMany(k => new[] { k, (k.X - 1, k.Z), (k.X, k.Z - 1), (k.X - 1, k.Z - 1) })];

    /// <summary>
    /// The stored tiles that decide what the ground looks like inside a rectangle. As long as this
    /// returns the same objects, anything draped over the rectangle is still right.
    /// </summary>
    public List<TerrainTile> TilesUnder(Vector2 min, Vector2 max)
    {
        var result = new List<TerrainTile>();
        if (_tiles.Count == 0) return result;
        const float margin = Cell * 2;
        for (var z = TileIndex(min.Y - margin); z <= TileIndex(max.Y + margin); z++)
            for (var x = TileIndex(min.X - margin); x <= TileIndex(max.X + margin); x++)
                if (TileAt(x, z) is { } tile) result.Add(tile);
        return result;

        static int TileIndex(float metres) => (int)MathF.Floor(metres / TerrainTile.Metres);
    }

    private static (int X, int Z, float U, float V) Locate(Vector2 position)
    {
        var cell = position / Cell;
        int x = (int)MathF.Floor(cell.X), z = (int)MathF.Floor(cell.Y);
        return (x, z, cell.X - x, cell.Y - z);
    }
}
