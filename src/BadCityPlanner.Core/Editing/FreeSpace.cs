using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Knows where there is still room inside an outline.</summary>
internal sealed class FreeSpace
{
    private const float CellSize = 16;
    /// <summary>Where a tunnel has less ground than this above its road, it is open or shows.</summary>
    private const float TunnelCover = 6.5f;

    private readonly WorldEdit _edit;
    private readonly IReadOnlyList<Vector2> _outline;
    private readonly Vector2 _min, _max;
    private readonly bool _keepClear;
    private readonly List<(Footprint Shape, bool IsRoad)> _taken = [];
    private readonly Dictionary<(int X, int Z), List<int>> _cells = [];
    /// <summary>From the top layer down.</summary>
    private readonly List<(Area Area, bool IsLiquid)> _areas = [];
    private readonly bool _isSea;

    public FreeSpace(WorldEdit edit, IReadOnlyList<Vector2> outline, bool keepClear)
    {
        (_edit, _outline, _keepClear) = (edit, outline, keepClear);
        (_min, _max) = (outline.Aggregate(Vector2.Min), outline.Aggregate(Vector2.Max));
        if (!keepClear) return;

        var library = edit.Info.Library;
        _isSea = library.IsLiquid(edit.Info.BaseSurface);
        _areas = [.. edit.All<Area>().OrderByDescending(a => a.Layer).Select(a => (a, library.IsLiquid(a.Surface)))];
        foreach (var obj in edit.All<WorldObject>())
            if (edit.Ground.Carries(obj.Position)) Take(Footprint.Of(obj), isRoad: false);
        foreach (var road in edit.All<Road>())
        {
            var line = edit.CurveOf(road).Sample();
            var half = road.FollowsGround() ? road.GetWidth() / 2 + road.SidewalkWidth : road.GetHalfDeck();
            // Roads have round ends.
            (line[0], line[^1]) = (Extended(line[0], line[1], half), Extended(line[^1], line[^2], half));
            for (var i = 0; i + 1 < line.Length; i++)
                foreach (var piece in Pieces(line[i], line[i + 1]))
                    if (road.Structure != RoadStructure.Tunnel || edit.Ground.Height(piece.From) - piece.From.Y < TunnelCover || edit.Ground.Height(piece.To) - piece.To.Y < TunnelCover)
                        Take(Footprint.Along(piece.From.Flat(), piece.To.Flat(), half), isRoad: true);
        }
    }

    private static Vector3 Extended(Vector3 end, Vector3 next, float length)
    {
        var direction = (end - next).Flat();
        return direction.Length() > 0 ? end + (Vector2.Normalize(direction) * length).Lift() : end;
    }

    /// <summary>Long straight roads are cut up, so that a tunnel is only in the way where it is shallow.</summary>
    private static IEnumerable<(Vector3 From, Vector3 To)> Pieces(Vector3 from, Vector3 to)
    {
        var count = Math.Clamp((int)(Vector3.Distance(from, to) / CellSize), 1, 10_000);
        for (var i = 0; i < count; i++) yield return (Vector3.Lerp(from, to, i / (float)count), Vector3.Lerp(from, to, (i + 1f) / count));
    }

    public bool IsNear(Vector2[] line, float distance)
    {
        Vector2 min = line.Aggregate(Vector2.Min) - new Vector2(distance), max = line.Aggregate(Vector2.Max) + new Vector2(distance);
        return min.X <= _max.X && min.Y <= _max.Y && max.X >= _min.X && max.Y >= _min.Y;
    }

    public bool TryTake(Footprint shape, float gap)
    {
        if (!IsFree(shape, gap)) return false;
        Take(shape, isRoad: false);
        return true;
    }

    /// <param name="shape">What should fit.</param>
    /// <param name="gap">Distance from other objects. Only roads may be closer.</param>
    public bool IsFree(Footprint shape, float gap = 0)
    {
        if (!Polygon.Contains(_outline, shape.Center)) return false;
        var corners = shape.Corners();
        foreach (var corner in corners)
            if (!Polygon.Contains(_outline, corner)) return false;
        foreach (var cell in CellsUnder(shape, gap))
            if (_cells.TryGetValue(cell, out var taken))
                foreach (var i in taken)
                    if (_taken[i].Shape.IsCloserThan(_taken[i].IsRoad ? 0 : gap, shape)) return false;
        return !_keepClear || !IsWet(shape.Center) && !corners.Any(IsWet);
    }

    /// <summary>Whether a road can go somewhere without running into objects or water. Other roads are not in its way.</summary>
    public bool IsStripFree(Vector2 from, Vector2 to, float halfWidth)
    {
        if (!_keepClear) return true;
        var strip = Footprint.Along(from, to, halfWidth);
        foreach (var cell in CellsUnder(strip, 0))
            if (_cells.TryGetValue(cell, out var taken))
                foreach (var i in taken)
                    if (!_taken[i].IsRoad && _taken[i].Shape.IsCloserThan(0, strip)) return false;
        const float step = 4;
        var count = (int)MathF.Ceiling(Vector2.Distance(from, to) / step);
        var side = strip.AxisZ * halfWidth;
        for (var i = 0; i <= count; i++)
        {
            var middle = Vector2.Lerp(from, to, count == 0 ? 0 : i / (float)count);
            if (IsWet(middle) || IsWet(middle + side) || IsWet(middle - side)) return false;
        }
        return true;
    }

    private void Take(Footprint shape, bool isRoad)
    {
        var reach = shape.Reach + new Vector2(CellSize);
        if (shape.Center.X + reach.X < _min.X || shape.Center.Y + reach.Y < _min.Y || shape.Center.X - reach.X > _max.X || shape.Center.Y - reach.Y > _max.Y) return;
        foreach (var cell in CellsUnder(shape, 0))
        {
            if (!_cells.TryGetValue(cell, out var list)) _cells[cell] = list = [];
            list.Add(_taken.Count);
        }
        _taken.Add((shape, isRoad));
    }

    private static IEnumerable<(int X, int Z)> CellsUnder(Footprint shape, float gap)
    {
        var reach = shape.Reach + new Vector2(gap);
        Vector2 min = (shape.Center - reach) / CellSize, max = (shape.Center + reach) / CellSize;
        for (var x = (int)MathF.Floor(min.X); x <= max.X; x++)
            for (var z = (int)MathF.Floor(min.Y); z <= max.Y; z++) yield return (x, z);
    }

    /// <summary>Whether liquid is what you see at a place.</summary>
    private bool IsWet(Vector2 position)
    {
        var ground = _edit.Ground.Height(position);
        var isCovered = false;
        foreach (var (area, isLiquid) in _areas)
        {
            if (!Polygon.Contains(area.Points, position)) continue;
            if (!isLiquid) isCovered = true;
            else if (IsUnder(area.WaterLevel)) return true;
        }
        return _isSea && IsUnder(0);

        // Land that is painted over water is dry when it is level with it, as islands are.
        bool IsUnder(float level) => isCovered ? ground < level - 0.05f : ground <= level + 0.01f;
    }
}
