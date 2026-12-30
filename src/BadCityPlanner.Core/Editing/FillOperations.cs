using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Scattered at random, in straight rows, or next to the roads and facing them.</summary>
public enum FillPattern { Scattered, Rows, AlongRoads }

/// <summary>What to fill an outline with, and how.</summary>
/// <param name="Mix">Types with how often each is chosen, compared to the others.</param>
public sealed record FillSettings(ImmutableArray<(ObjectType Type, float Share)> Mix)
{
    public FillPattern Pattern { get; init; }
    /// <summary>Free space between objects, in metres.</summary>
    public float Spacing { get; init; } = 2;
    /// <summary>Distance from the edge of the road, for objects along roads.</summary>
    public float Setback { get; init; } = 3;
    /// <summary>0.2 makes objects up to 20% smaller or larger.</summary>
    public float SizeVariation { get; init; }
    /// <summary>Turns every object by a random angle. Objects along roads always face their road.</summary>
    public bool RandomTurn { get; init; }
    /// <summary>Leaves out places with roads, water or other objects.</summary>
    public bool KeepClear { get; init; } = true;
    /// <summary>The same seed gives the same result.</summary>
    public int Seed { get; init; }
}

/// <param name="Count">How many objects were placed.</param>
/// <param name="ReachedLimit">There was room for more.</param>
public readonly record struct FillResult(int Count, bool ReachedLimit);

public static class FillOperations
{
    /// <summary>More than this at once is most likely a mistake, and hard to work with.</summary>
    public const int Limit = 5000;
    private const int MaxRowSpots = 2_000_000;

    /// <summary>Places many objects inside an outline.</summary>
    /// <param name="edit">The edit to add them to.</param>
    /// <param name="outline">Corners, without repeating the first one.</param>
    /// <param name="settings">What to place, and how.</param>
    /// <param name="levelGround">Whether types that need level ground get it.</param>
    public static FillResult Fill(this WorldEdit edit, IReadOnlyList<Vector2> outline, FillSettings settings, bool levelGround)
    {
        settings = settings with { Mix = [.. settings.Mix.Where(m => m.Share > 0)] };
        if (settings.Mix.IsEmpty || outline.Count < 3) return default;
        var space = new FreeSpace(edit, outline, settings.KeepClear);
        var random = new Random(settings.Seed);
        var spots = settings.Pattern switch
        {
            FillPattern.Rows => Rows(outline, settings, space, random),
            FillPattern.AlongRoads => AlongRoads(edit, settings, space, random),
            _ => Scattered(outline, settings, space, random)
        };

        var placed = spots.Take(Limit + 1).ToList();
        var reachedLimit = placed.Count > Limit;
        if (reachedLimit) placed.RemoveAt(Limit);
        var toLevel = new List<string>();
        foreach (var spot in placed)
        {
            var obj = spot.Type.Create(edit.Ground.Drop(spot.Position), spot.Rotation) with { Size = spot.Size };
            if (levelGround && spot.Type.LevelGround)
            {
                // At the height of its road, so that levelling does not leave the road on a slope.
                if (spot.RoadHeight is { } height) obj = obj with { Position = obj.Position with { Y = height } };
                toLevel.Add(obj.Id);
            }
            edit.Put(obj);
        }
        if (toLevel.Count > 0) edit.LevelUnder(toLevel);
        return new(placed.Count, reachedLimit);
    }

    /// <summary>A place for an object.</summary>
    private readonly record struct Spot(ObjectType Type, Vector2 Position, float Rotation, Vector3 Size, float? RoadHeight = null)
    {
        public Footprint Footprint => Footprint.Of(new WorldObject { Id = "", Type = "", Position = Position.Lift(), Rotation = Rotation, Size = Size });
    }

    // Each pattern finds its places one by one, so that it stops as soon as there are enough.

    private static IEnumerable<Spot> Scattered(IReadOnlyList<Vector2> outline, FillSettings settings, FreeSpace space, Random random)
    {
        const int tries = 40, giveUpAfter = 12;
        var triangles = Polygon.Triangulate(outline);
        // Large triangles have to be hit more often.
        var sizes = new float[triangles.Count / 3];
        for (var i = 0; i < sizes.Length; i++)
        {
            Vector2 a = outline[triangles[i * 3]], ab = outline[triangles[i * 3 + 1]] - a, ac = outline[triangles[i * 3 + 2]] - a;
            sizes[i] = Math.Abs(ab.X * ac.Y - ab.Y * ac.X);
        }
        if (sizes.Sum() <= 0) yield break;

        // When a type finds no room it counts as a failure, rather than trying a smaller type: that keeps the mix as it was asked for.
        for (var failures = 0; failures < giveUpAfter;)
        {
            var (type, size) = Choose(settings, random);
            Spot? found = null;
            for (var i = 0; i < tries && found is null; i++)
            {
                var spot = new Spot(type, RandomPoint(), settings.RandomTurn ? random.Next(360) : 0, size);
                if (space.TryTake(spot.Footprint, settings.Spacing)) found = spot;
            }
            if (found is null) failures++;
            else yield return found.Value;
        }

        Vector2 RandomPoint()
        {
            var triangle = Pick(sizes, random) * 3;
            var (u, v) = (random.NextSingle(), random.NextSingle());
            if (u + v > 1) (u, v) = (1 - u, 1 - v);
            var a = outline[triangles[triangle]];
            return a + (outline[triangles[triangle + 1]] - a) * u + (outline[triangles[triangle + 2]] - a) * v;
        }
    }

    private static IEnumerable<Spot> Rows(IReadOnlyList<Vector2> outline, FillSettings settings, FreeSpace space, Random random)
    {
        // Rows follow the longest side of the outline.
        var (from, to) = Enumerable.Range(0, outline.Count).Select(i => (From: outline[i], To: outline[(i + 1) % outline.Count]))
            .MaxBy(side => Vector2.DistanceSquared(side.From, side.To));
        var x = Vector2.Normalize(to - from);
        if (float.IsNaN(x.X)) yield break;
        var z = new Vector2(-x.Y, x.X);
        var rotation = WholeDegrees(MathF.Atan2(-x.Y, x.X));

        var largest = settings.Mix.Select(m => m.Type.Size.Flat()).Aggregate(Vector2.Max) * (1 + settings.SizeVariation);
        if (settings.RandomTurn) largest = new(Math.Max(largest.X, largest.Y));
        var step = Vector2.Max(largest + new Vector2(settings.Spacing), new(0.1f));
        var local = outline.Select(p => new Vector2(Vector2.Dot(p, x), Vector2.Dot(p, z))).ToList();
        Vector2 min = local.Aggregate(Vector2.Min), extent = local.Aggregate(Vector2.Max) - min;
        // What is left over goes to both ends.
        var (columns, rows) = (Fitting(extent.X, step.X), Fitting(extent.Y, step.Y));
        var start = min + (extent - new Vector2((columns - 1) * step.X, (rows - 1) * step.Y)) / 2;
        for (long i = 0; i < Math.Min((long)columns * rows, MaxRowSpots); i++)
        {
            var at = start + new Vector2(i % columns, i / columns) * step;
            var (type, size) = Choose(settings, random);
            var spot = new Spot(type, x * at.X + z * at.Y, settings.RandomTurn ? random.Next(360) : rotation, size);
            // The grid already keeps them apart from each other.
            if (space.IsFree(spot.Footprint)) yield return spot;
        }

        int Fitting(float length, float each) => Math.Max(1, (int)((length + settings.Spacing) / each + 0.001f));
    }

    private static IEnumerable<Spot> AlongRoads(WorldEdit edit, FillSettings settings, FreeSpace space, Random random)
    {
        const float step = 0.5f, giveUpAfter = 20;
        foreach (var road in edit.All<Road>().Where(r => r.FollowsGround()).OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var line = edit.CurveOf(road).Sample().Select(p => p.Flat()).ToArray();
            if (!space.IsNear(line, 50 + settings.Setback)) continue;
            var length = line.Zip(line.Skip(1), Vector2.Distance).Sum();
            var edge = road.GetWidth() / 2 + road.SidewalkWidth;
            foreach (var side in new[] { 1, -1 })
            {
                var (type, size) = Choose(settings, random);
                float at = size.X / 2, blocked = 0;
                while (at <= length - size.X / 2)
                {
                    var (point, direction) = PointAt(line, at);
                    var away = new Vector2(-direction.Y, direction.X) * side;
                    // The front of an object is its north side.
                    var rotation = WholeDegrees(MathF.Atan2(away.X, away.Y));
                    var spot = new Spot(type, point + away * (edge + settings.Setback + size.Z / 2), rotation, size, edit.Ground.Height(point + away * edge));
                    if (space.TryTake(spot.Footprint, settings.Spacing))
                    {
                        yield return spot;
                        var last = size.X;
                        (type, size) = Choose(settings, random);
                        at += last / 2 + settings.Spacing + size.X / 2;
                        blocked = 0;
                        continue;
                    }
                    at += step;
                    blocked += step;
                    if (blocked < giveUpAfter) continue;
                    // Something this large may not fit anywhere here.
                    (type, size) = Choose(settings, random);
                    blocked = 0;
                }
            }
        }
    }

    private static (Vector2 Point, Vector2 Direction) PointAt(Vector2[] line, float distance)
    {
        for (var i = 0; ; i++)
        {
            var length = Vector2.Distance(line[i], line[i + 1]);
            if (distance > length && i < line.Length - 2)
            {
                distance -= length;
                continue;
            }
            var direction = length > 0 ? (line[i + 1] - line[i]) / length : Vector2.UnitX;
            return (line[i] + direction * distance, direction);
        }
    }

    private static (ObjectType Type, Vector3 Size) Choose(FillSettings settings, Random random)
    {
        var type = settings.Mix[Pick([.. settings.Mix.Select(m => m.Share)], random)].Type;
        if (settings.SizeVariation <= 0) return (type, type.Size);
        var size = type.Size * (1 + (random.NextSingle() * 2 - 1) * settings.SizeVariation);
        return (type, new(MathF.Round(size.X, 3), MathF.Round(size.Y, 3), MathF.Round(size.Z, 3)));
    }

    /// <summary>Returns an index; one with twice the weight comes up twice as often.</summary>
    private static int Pick(ReadOnlySpan<float> weights, Random random)
    {
        var sum = 0f;
        foreach (var weight in weights) sum += weight;
        var at = random.NextSingle() * sum;
        for (var i = 0; i < weights.Length - 1; i++)
            if ((at -= weights[i]) < 0) return i;
        return weights.Length - 1;
    }

    private static float WholeDegrees(float radians) => (MathF.Round(float.RadiansToDegrees(radians), 1) + 360) % 360;

    /// <summary>Knows where there is still room inside an outline.</summary>
    private sealed class FreeSpace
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
}
