using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Edits that shape the ground. Whatever stands on it moves up and down with it.</summary>
public static class TerrainOperations
{
    private const int Cell = TerrainTile.CellSize, Points = TerrainTile.Points;
    private const float HeightLimit = 1000;
    /// <summary>Levelled ground reaches this far past the edge, so that whole grid cells end up flat.</summary>
    private const float LevelMargin = Cell * 1.5f;
    /// <summary>Width of the slope between levelled and untouched ground.</summary>
    private const float LevelSlope = 10;

    /// <summary>Raises the ground under a round, soft brush. Negative amounts dig.</summary>
    public static void Raise(this WorldEdit edit, Vector2 center, float radius, float amount) =>
        Brush(edit, center, radius, (_, height, weight) => height + amount * weight);

    /// <param name="strength">0 to 1: how far to go towards the target height.</param>
    public static void Flatten(this WorldEdit edit, Vector2 center, float radius, float height, float strength) =>
        Brush(edit, center, radius, (_, old, weight) => float.Lerp(old, height, strength * weight));

    /// <param name="strength">0 to 1: how far to go towards the average of the surroundings.</param>
    public static void Smooth(this WorldEdit edit, Vector2 center, float radius, float strength)
    {
        var before = edit.Ground;
        Brush(edit, center, radius, (p, old, weight) =>
        {
            int x = (int)MathF.Round(p.X / Cell), z = (int)MathF.Round(p.Y / Cell);
            var average = (before[x - 1, z] + before[x + 1, z] + before[x, z - 1] + before[x, z + 1]) / 4;
            return float.Lerp(old, average, strength * weight);
        });
    }

    /// <summary>
    /// Fits the ground to things instead of the other way round: flat under objects, and an even
    /// climb from end to end under roads (not bridges and tunnels). Those things keep their height; their surroundings adapt.
    /// </summary>
    public static void LevelUnder(this WorldEdit edit, IEnumerable<string> ids)
    {
        var fixedIds = ids.ToHashSet();
        var shapes = new List<(Vector2 Min, Vector2 Max, Func<Vector2, (float Distance, float Height)> At)>();
        foreach (var id in fixedIds.ToList())
        {
            if (!edit.CanLevelUnder(id)) continue;
            if (edit.TryGet<WorldObject>(id, out var obj)) shapes.Add(Footprint(obj));
            if (!edit.TryGet<Road>(id, out var road)) continue;
            shapes.Add(Roadbed(edit, road));
            fixedIds.Add(road.StartNode);
            fixedIds.Add(road.EndNode);
        }
        if (shapes.Count == 0) return;

        var reach = new Vector2(LevelMargin + LevelSlope);
        // Which shapes can matter where, so that levelling a whole town does not compare everything with everything.
        const float block = 32;
        var shapesIn = new Dictionary<(int X, int Z), List<int>>();
        for (var i = 0; i < shapes.Count; i++)
        {
            Vector2 min = (shapes[i].Min - reach) / block, max = (shapes[i].Max + reach) / block;
            for (var x = (int)MathF.Floor(min.X); x <= max.X; x++)
                for (var z = (int)MathF.Floor(min.Y); z <= max.Y; z++)
                {
                    if (!shapesIn.TryGetValue((x, z), out var list)) shapesIn[(x, z)] = list = [];
                    list.Add(i);
                }
        }
        Reshape(edit, shapes.Select(s => s.Min).Aggregate(Vector2.Min) - reach, shapes.Select(s => s.Max).Aggregate(Vector2.Max) + reach,
            (p, old) =>
            {
                float strongest = 0, weights = 0, heights = 0;
                if (!shapesIn.TryGetValue(((int)MathF.Floor(p.X / block), (int)MathF.Floor(p.Y / block)), out var near)) return old;
                foreach (var i in near)
                {
                    var (min, max, at) = shapes[i];
                    if (p.X < min.X - reach.X || p.Y < min.Y - reach.Y || p.X > max.X + reach.X || p.Y > max.Y + reach.Y) continue;
                    var (distance, height) = at(p);
                    var weight = SmoothStep(1 - (distance - LevelMargin) / LevelSlope);
                    strongest = Math.Max(strongest, weight);
                    weights += weight;
                    heights += weight * height;
                }
                return weights <= 0 ? old : float.Lerp(old, heights / weights, strongest);
            }, fixedIds);
    }

    /// <summary>The highest level at which water stays inside an outline: that of its lowest point.</summary>
    public static float LevelForWater(this World world, IEnumerable<Vector2> outline) => outline.Min(world.Ground.Height);

    /// <summary>Whether an entity stands on the ground at all. Bridges, tunnels and the things in or on them do not.</summary>
    public static bool CanLevelUnder(this WorldEdit edit, string id) =>
        edit.TryGet<WorldObject>(id, out var obj) ? edit.DeckUnder(obj.Position) is null || edit.Ground.Carries(obj.Position)
        : edit.TryGet<Road>(id, out var road) && road.FollowsGround();

    /// <summary>Height of the water surface at a place, or of the ground where that is higher.</summary>
    public static float SurfaceHeight(this World world, Vector2 position)
    {
        var height = world.Ground.Height(position);
        if (world.Info.Library.IsLiquid(world.Info.BaseSurface)) height = Math.Max(height, 0);
        foreach (var area in world.All<Area>())
            if (area.WaterLevel > height && world.Info.Library.IsLiquid(area.Surface) && Polygon.Contains(area.Points, position)) height = area.WaterLevel;
        return height;
    }

    private static (Vector2, Vector2, Func<Vector2, (float, float)>) Footprint(WorldObject obj)
    {
        var center = obj.Position.Flat();
        var half = obj.Size.Flat() / 2;
        var radius = new Vector2(half.Length());
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(obj.Rotation));
        return (center - radius, center + radius, p =>
        {
            var d = p - center;
            var local = Vector2.Abs(new(d.X * cos - d.Y * sin, d.X * sin + d.Y * cos));
            return (Vector2.Max(local - half, Vector2.Zero).Length(), obj.Position.Y);
        });
    }

    private static (Vector2, Vector2, Func<Vector2, (float, float)>) Roadbed(WorldEdit edit, Road road)
    {
        var curve = edit.CurveOf(road);
        var half = road.GetWidth() / 2 + road.SidewalkWidth;
        var line = curve.Sample().Select(p => p.Flat()).ToList();
        return (line.Aggregate(Vector2.Min) - new Vector2(half), line.Aggregate(Vector2.Max) + new Vector2(half), p =>
        {
            var closest = curve.Closest(p.Lift());
            return (Math.Max(0, closest.Distance - half), closest.Point.Y);
        });
    }

    private static void Brush(WorldEdit edit, Vector2 center, float radius, Func<Vector2, float, float, float> change) =>
        Reshape(edit, center - new Vector2(radius), center + new Vector2(radius), (p, old) =>
        {
            var weight = SmoothStep(1 - Vector2.Distance(p, center) / radius);
            return weight <= 0 ? old : change(p, old, weight);
        }, []);

    /// <summary>Gives every grid point in a rectangle a new height, then lets everything on it settle.</summary>
    private static void Reshape(
        WorldEdit edit, Vector2 min, Vector2 max, Func<Vector2, float, float> newHeight, HashSet<string> fixedIds)
    {
        var before = edit.Ground;
        var changed = new Dictionary<(int X, int Z), float[]>();
        for (var z = (int)MathF.Ceiling(min.Y / Cell); z <= max.Y / Cell; z++)
            for (var x = (int)MathF.Ceiling(min.X / Cell); x <= max.X / Cell; x++)
            {
                var old = before[x, z];
                var height = Math.Clamp(newHeight(new(x * Cell, z * Cell), old), -HeightLimit, HeightLimit);
                if (Math.Abs(height - old) < 1e-4f) continue;
                var key = (x >> 6, z >> 6);
                if (!changed.TryGetValue(key, out var heights))
                    changed[key] = heights = before.TileAt(key.Item1, key.Item2)?.Heights.ToArray() ?? new float[Points * Points];
                heights[(z & Points - 1) * Points + (x & Points - 1)] = height;
            }
        if (changed.Count == 0) return;

        foreach (var ((x, z), heights) in changed)
        {
            // Ground that is flat again needs no tile.
            if (heights.All(h => Math.Abs(h) < 0.0005f)) edit.Remove(TerrainTile.IdOf(x, z));
            else edit.Put(TerrainTile.Create(x, z, [.. heights]));
        }
        Settle(edit, before, min - new Vector2(Cell), max + new Vector2(Cell), fixedIds);
    }

    private static void Settle(WorldEdit edit, Ground before, Vector2 min, Vector2 max, HashSet<string> fixedIds)
    {
        var after = edit.Ground;
        var objectShifts = new Dictionary<string, float>();
        foreach (var obj in edit.All<WorldObject>())
        {
            var shift = fixedIds.Contains(obj.Id) ? 0 : Shift(obj.Position);
            if (shift == 0 || edit.DeckUnder(obj.Position) is not null) continue;
            objectShifts[obj.Id] = shift;
            edit.Put(obj with { Position = obj.Position + new Vector3(0, shift, 0) });
        }
        foreach (var node in edit.All<RoadNode>())
        {
            var shift = fixedIds.Contains(node.Id) || !before.Carries(node.Position) ? 0 : Shift(node.Position);
            if (shift != 0) edit.Put(node with { Position = node.Position + new Vector3(0, shift, 0) });
        }
        foreach (var note in edit.All<Note>())
        {
            // A note on an object goes where the object goes, even when it hangs off the edge.
            var shift = edit.TryGet<WorldObject>(note.Target, out _) ? objectShifts.GetValueOrDefault(note.Target!) : Shift(note.Position);
            if (shift != 0) edit.Put(note with { Position = note.Position + new Vector3(0, shift, 0) });
        }

        float Shift(Vector3 p) =>
            p.X < min.X || p.Z < min.Y || p.X > max.X || p.Z > max.Y ? 0 : after.Height(p) - before.Height(p);
    }

    private static float SmoothStep(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
