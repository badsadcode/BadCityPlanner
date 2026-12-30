using System.Numerics;
using System.Runtime.InteropServices;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <param name="Position">World position.</param>
/// <param name="Color">RGB plus a <see cref="FlatStyle"/> in W.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct FlatVertex(Vector3 Position, Vector4 Color);

/// <param name="Transform">From the unit shape to the world.</param>
/// <param name="Color">RGB plus a <see cref="SolidStyle"/> in W.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct SolidInstance(Matrix4x4 Transform, Vector4 Color);

/// <summary>Numbers are shared with the shaders.</summary>
public static class FlatStyle { public const float Paint = 0, Ground = 1, Water = 2; }
public static class SolidStyle { public const float Plain = 0, Windows = 1, Glow = 2; }

/// <summary>How a run of flat triangles gets along with what is already on screen.</summary>
public enum FlatPass
{
    /// <summary>Behind everything. Hides hairline gaps where big triangles meet small ones.</summary>
    Backdrop,
    /// <summary>The ground itself.</summary>
    Terrain,
    /// <summary>Lies on the ground; later paint covers earlier paint.</summary>
    Paint,
    /// <summary>Like paint, but also hides everything below its surface.</summary>
    Water,
    /// <summary>Not drawn: opens the ground here, so that a tunnel entrance can be looked into.</summary>
    Hole,
    /// <summary>Solid parts of bridges and tunnels.</summary>
    Structure,
    /// <summary>Lies on the solid parts, like paint on the ground.</summary>
    DeckPaint
}

/// <summary>
/// Triangles that never change. The same object coming back in the next scene tells the renderer
/// that it already has them.
/// </summary>
public sealed class FlatPiece(FlatVertex[] vertices)
{
    public FlatVertex[] Vertices { get; } = vertices;
}

/// <summary>Triangles ready for the renderer. Flat pieces are in drawing order.</summary>
public sealed class SceneGeometry
{
    public List<(FlatPass Pass, FlatPiece Piece)> Flat { get; } = [];
    public Dictionary<SolidMesh, List<SolidInstance>> Solids { get; } =
        Enum.GetValues<SolidMesh>().ToDictionary(m => m, _ => new List<SolidInstance>());
}

/// <summary>
/// Turns the world into triangles. Draping paint over hills is the expensive part, so finished
/// pieces are kept and reused until the piece itself or the ground below it changes.
/// </summary>
public sealed class SceneBuilder
{
    private const float BaseExtent = 40000;
    internal static readonly Vector3 SidewalkColor = new(0.66f, 0.65f, 0.66f), AsphaltColor = new(0.21f, 0.21f, 0.25f),
        DirtColor = new(0.55f, 0.43f, 0.31f), WhiteLine = new(0.85f, 0.85f, 0.85f), YellowLine = new(0.93f, 0.72f, 0.25f);
    private static readonly Vector3 SunDirection = Vector3.Normalize(new(0.45f, 0.75f, 0.35f));

    private Dictionary<object, (List<TerrainTile> Tiles, FlatPiece Piece)> _pieces = [], _previousPieces = [];
    private SceneGeometry _scene = new();
    private Ground _ground = new([]);

    public SceneGeometry Build(World world)
    {
        _scene = new SceneGeometry();
        _ground = world.Ground;
        // Pieces that are not asked for in this round are dropped after it.
        (_previousPieces, _pieces) = (_pieces, []);

        AddTerrain(world.Info.BaseSurface);
        foreach (var area in world.All<Area>().OrderBy(a => a.Layer).ThenBy(a => a.Id, StringComparer.Ordinal)) AddArea(area);
        AddRoads(world);
        foreach (var obj in world.All<WorldObject>()) AddObject(obj);
        _previousPieces = [];
        return _scene;
    }

    public static Vector3 ColorOf(GroundSurface surface) => surface switch
    {
        GroundSurface.Grass => new(0.40f, 0.60f, 0.34f),
        GroundSurface.Sand => new(0.92f, 0.82f, 0.62f),
        GroundSurface.Concrete => new(0.62f, 0.62f, 0.64f),
        GroundSurface.Dirt => new(0.56f, 0.44f, 0.32f),
        _ => new(0.13f, 0.52f, 0.66f)
    };

    // ---- Pieces ----

    /// <param name="key">Everything the piece depends on, apart from the ground.</param>
    /// <param name="pass">When to draw it.</param>
    /// <param name="tiles">The ground it depends on.</param>
    /// <param name="build">Makes the triangles when there is no usable old piece.</param>
    private void AddPiece(object key, FlatPass pass, List<TerrainTile> tiles, Func<IEnumerable<FlatVertex>> build)
    {
        if (!_pieces.TryGetValue(key, out var known) &&
            !(_previousPieces.TryGetValue(key, out known) && SameTiles(known.Tiles, tiles)))
            known = (tiles, new FlatPiece([.. build()]));
        _pieces[key] = known;
        if (known.Piece.Vertices.Length > 0) _scene.Flat.Add((pass, known.Piece));
    }

    private static bool SameTiles(List<TerrainTile> a, List<TerrainTile> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    private void Append(FlatPass pass, FlatVertex[] vertices) => _scene.Flat.Add((pass, new FlatPiece(vertices)));

    /// <summary>Lays triangles, given as X/Z corners between min and max, on the ground.</summary>
    private void AddPaint(object key, Vector2 min, Vector2 max, Vector3 color, float style, Func<List<Vector2>> build)
    {
        AddPiece(key, FlatPass.Paint, _ground.TilesUnder(min, max), () =>
        {
            var triangles = build();
            var draped = new List<Vector2>();
            for (var i = 0; i < triangles.Count; i += 3) Drape.Triangle(_ground, triangles[i], triangles[i + 1], triangles[i + 2], draped);
            return draped.Select(p => OnGround(p, color, style));
        });
    }

    private FlatVertex OnGround(Vector2 p, Vector3 color, float style) =>
        new(_ground.Drop(p), new(color * Shade(_ground.Normal(p)), style));

    /// <summary>Brightness of a slope, where level ground is exactly 1.</summary>
    internal static float Shade(Vector3 normal) => 0.45f + 0.55f * Math.Max(0, Vector3.Dot(normal, SunDirection)) / SunDirection.Y;

    // ---- Ground ----

    private void AddTerrain(GroundSurface baseSurface)
    {
        // Under a sea the ground is sand, which shows wherever it is raised above the water.
        var color = ColorOf(baseSurface == GroundSurface.Water ? GroundSurface.Sand : baseSurface);
        const float e = BaseExtent, size = TerrainTile.Metres;
        Append(FlatPass.Backdrop, Level(new(-e), new(e), 0, color, FlatStyle.Ground));

        var shaped = _ground.ShapedTiles();
        if (shaped.Count == 0) Append(FlatPass.Terrain, Plane(new(-e), new(e), 0, color, FlatStyle.Ground));
        else
        {
            int west = shaped.Min(t => t.X), east = shaped.Max(t => t.X) + 1, north = shaped.Min(t => t.Z), south = shaped.Max(t => t.Z) + 1;
            Append(FlatPass.Terrain,
            [
                .. Plane(new(-e, -e), new(e, north * size), 0, color, FlatStyle.Ground),
                .. Plane(new(-e, south * size), new(e, e), 0, color, FlatStyle.Ground),
                .. Plane(new(-e, north * size), new(west * size, south * size), 0, color, FlatStyle.Ground),
                .. Plane(new(east * size, north * size), new(e, south * size), 0, color, FlatStyle.Ground)
            ]);
            for (var z = north; z < south; z++)
                for (var x = west; x < east; x++)
                {
                    Vector2 min = new Vector2(x, z) * size, max = min + new Vector2(size);
                    if (!shaped.Contains((x, z))) Append(FlatPass.Terrain, Level(min, max, 0, color, FlatStyle.Ground));
                    else AddPiece(("terrain", min, color), FlatPass.Terrain, _ground.TilesUnder(min, max), () => TerrainCells(min, color));
                }
        }
        if (baseSurface == GroundSurface.Water)
            Append(FlatPass.Water, Plane(new(-e), new(e), 0, ColorOf(GroundSurface.Water), FlatStyle.Water));
    }

    private IEnumerable<FlatVertex> TerrainCells(Vector2 min, Vector3 color)
    {
        const int cell = TerrainTile.CellSize, side = TerrainTile.Points + 1;
        var corners = new FlatVertex[side * side];
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++) corners[z * side + x] = OnGround(min + new Vector2(x, z) * cell, color, FlatStyle.Ground);
        for (var z = 0; z < side - 1; z++)
            for (var x = 0; x < side - 1; x++)
            {
                var i = z * side + x;
                foreach (var corner in new[] { i, i + 1, i + side + 1, i, i + side + 1, i + side }) yield return corners[corner];
            }
    }

    /// <summary>
    /// A level of any size. It is cut into cells, because the depth of a triangle that is many kilometres
    /// long is too imprecise to compare with the things that lie on it.
    /// </summary>
    private static FlatVertex[] Plane(Vector2 min, Vector2 max, float height, Vector3 color, float style)
    {
        float[] x = Cuts(min.X, max.X), z = Cuts(min.Y, max.Y);
        return [.. from i in Enumerable.Range(1, x.Length - 1) from k in Enumerable.Range(1, z.Length - 1)
                   from vertex in Level(new(x[i - 1], z[k - 1]), new(x[i], z[k]), height, color, style) select vertex];

        // Fine where worlds are, coarse towards the horizon.
        static float[] Cuts(float from, float to) =>
        [
            from, .. Enumerable.Range(-8, 17).Select(i => i * 512f).Concat([-16384, 16384]).Where(c => c > from && c < to).Order(), to
        ];
    }

    private static FlatVertex[] Level(Vector2 min, Vector2 max, float height, Vector3 color, float style)
    {
        var paint = new Vector4(color, style);
        FlatVertex a = new(min.Lift(height), paint), b = new(new(max.X, height, min.Y), paint),
            c = new(max.Lift(height), paint), d = new(new(min.X, height, max.Y), paint);
        return [a, b, c, a, c, d];
    }

    private void AddArea(Area area)
    {
        var color = ColorOf(area.Surface);
        Vector2 min = area.Points.Aggregate(Vector2.Min), max = area.Points.Aggregate(Vector2.Max);
        // Level things do not depend on the ground at all.
        if (area.Surface == GroundSurface.Water)
            AddPiece(area, FlatPass.Water, [],
                () => Triangles().Select(p => new FlatVertex(p.Lift(area.WaterLevel), new(color, FlatStyle.Water))));
        else if (_ground.TilesUnder(min, max).Count == 0) AddPaint(area, min, max, color, FlatStyle.Ground, Triangles);
        else
        {
            // One piece per terrain tile: shaping a hill should not redo a whole island.
            const float size = TerrainTile.Metres;
            var all = new Lazy<List<Vector2>>(Triangles);
            for (var z = MathF.Floor(min.Y / size); z * size < max.Y; z++)
                for (var x = MathF.Floor(min.X / size); x * size < max.X; x++)
                {
                    Vector2 corner = new Vector2(x, z) * size, opposite = corner + new Vector2(size);
                    AddPaint((area, corner), corner, opposite, color, FlatStyle.Ground, () =>
                    {
                        var inside = new List<Vector2>();
                        for (var i = 0; i < all.Value.Count; i += 3)
                            Drape.Clip(all.Value[i], all.Value[i + 1], all.Value[i + 2], corner, opposite, inside);
                        return inside;
                    });
                }
        }

        List<Vector2> Triangles() => [.. Polygon.Triangulate(area.Points).Select(i => area.Points[i])];
    }

    // ---- Roads ----

    private void AddRoads(World world)
    {
        var allRoads = world.All<Road>().Select(r => (Road: r, Curve: world.CurveOf(r))).ToList();
        var roads = allRoads.Where(r => r.Road.FollowsGround()).ToList();
        var allEnds = allRoads.SelectMany(r => new[] { (Node: r.Road.StartNode, r.Road), (Node: r.Road.EndNode, r.Road) })
            .ToLookup(x => x.Node, x => x.Road);
        var ends = roads.SelectMany(r => new[] { (Node: r.Road.StartNode, r.Road), (Node: r.Road.EndNode, r.Road) })
            .ToLookup(x => x.Node, x => x.Road);

        // All pavements first, then all asphalt on top: the asphalt cuts the junctions open by itself.
        foreach (var (road, curve) in roads)
            if (road.SidewalkWidth > 0) AddRibbon(curve, road.GetWidth() / 2 + road.SidewalkWidth, SidewalkColor);
        foreach (var node in ends)
            if (node.Any(r => r.SidewalkWidth > 0))
                AddDisc(world.Get<RoadNode>(node.Key).Position.Flat(),
                    node.Where(r => r.SidewalkWidth > 0).Max(r => r.GetWidth() / 2 + r.SidewalkWidth), SidewalkColor);

        foreach (var surface in new[] { RoadSurface.Dirt, RoadSurface.Asphalt })
        {
            var color = surface == RoadSurface.Dirt ? DirtColor : AsphaltColor;
            foreach (var (road, curve) in roads)
                if (road.Surface == surface) AddRibbon(curve, road.GetWidth() / 2, color);
            foreach (var node in ends)
                if (node.Any(r => r.Surface == surface))
                    AddDisc(world.Get<RoadNode>(node.Key).Position.Flat(),
                        node.Where(r => r.Surface == surface).Max(r => r.GetWidth() / 2), color);
        }

        foreach (var (road, curve) in roads)
            if (road.Surface == RoadSurface.Asphalt)
                AddLaneLines(road, curve, JunctionRadius(road.StartNode), JunctionRadius(road.EndNode));

        new StructureBuilder(_ground, AddPiece).Add(world, allRoads);

        float JunctionRadius(string node) =>
            allEnds[node].Count() < 3 ? 0 : allEnds[node].Max(r => r.GetWidth() / 2 + r.SidewalkWidth) + 1;
    }

    private void AddLaneLines(Road road, RoadCurve curve, float trimStart, float trimEnd)
    {
        var (min, max) = Bounds(curve, road.GetWidth() / 2);
        foreach (var centre in new[] { false, true })
            AddPaint(("lines", centre, curve, road, trimStart, trimEnd), min, max, centre ? YellowLine : WhiteLine, FlatStyle.Paint,
                () => LaneLines(road, FlatLine(curve), centre, trimStart, trimEnd));
    }

    /// <summary>The line between directions (centre) or the ones between lanes of the same direction.</summary>
    internal static List<Vector2> LaneLines(Road road, Vector2[] line, bool centre, float trimStart, float trimEnd)
    {
        var triangles = new List<Vector2>();
        for (var i = 1; i < road.Lanes; i++)
        {
            if (centre != (!road.OneWay && i * 2 == road.Lanes)) continue;
            var offset = (i - road.Lanes / 2f) * road.LaneWidth;
            var dash = centre && road.Lanes > 2 ? float.MaxValue : 3f;
            Dashes(line, offset, dash, 5, trimStart, trimEnd, triangles);
        }
        return triangles;
    }

    /// <summary>A curve never leaves the box around its four control points.</summary>
    internal static (Vector2 Min, Vector2 Max) Bounds(RoadCurve curve, float margin)
    {
        Vector2[] points = [curve.P0.Flat(), curve.P1.Flat(), curve.P2.Flat(), curve.P3.Flat()];
        return (points.Aggregate(Vector2.Min) - new Vector2(margin), points.Aggregate(Vector2.Max) + new Vector2(margin));
    }

    private static void Dashes(Vector2[] line, float offset, float dash, float gap, float trimStart, float trimEnd, List<Vector2> output)
    {
        var lengths = new float[line.Length];
        for (var i = 1; i < line.Length; i++) lengths[i] = lengths[i - 1] + Vector2.Distance(line[i - 1], line[i]);
        var end = lengths[^1] - trimEnd;
        for (var start = trimStart; start < end; start += dash + gap)
        {
            var stop = Math.Min(start + dash, end);
            var piece = new List<Vector2> { At(start) };
            for (var i = 0; i < line.Length; i++)
                if (lengths[i] > start && lengths[i] < stop) piece.Add(line[i]);
            piece.Add(At(stop));
            Ribbon([.. piece], offset, 0.09f, output);
        }

        Vector2 At(float distance)
        {
            var i = 1;
            while (i < line.Length - 1 && lengths[i] < distance) i++;
            var length = lengths[i] - lengths[i - 1];
            return length <= 0 ? line[i] : Vector2.Lerp(line[i - 1], line[i], (distance - lengths[i - 1]) / length);
        }
    }

    private static Vector2[] FlatLine(RoadCurve curve) => [.. curve.Sample().Select(p => p.Flat())];

    private void AddRibbon(RoadCurve curve, float halfWidth, Vector3 color)
    {
        var (min, max) = Bounds(curve, halfWidth);
        AddPaint(("ribbon", curve, halfWidth, color), min, max, color, FlatStyle.Paint, () =>
        {
            var triangles = new List<Vector2>();
            Ribbon(FlatLine(curve), 0, halfWidth, triangles);
            return triangles;
        });
    }

    internal static void Ribbon(Vector2[] line, float offset, float halfWidth, List<Vector2> output)
    {
        Vector2 previousLeft = default, previousRight = default;
        for (var i = 0; i < line.Length; i++)
        {
            var along = line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)];
            if (along.LengthSquared() < 1e-8f) along = Vector2.UnitX;
            var side = Vector2.Normalize(new(-along.Y, along.X));
            Vector2 left = line[i] + side * (offset - halfWidth), right = line[i] + side * (offset + halfWidth);
            if (i > 0) output.AddRange([previousLeft, left, right, previousLeft, right, previousRight]);
            (previousLeft, previousRight) = (left, right);
        }
    }

    private void AddDisc(Vector2 center, float radius, Vector3 color)
    {
        AddPaint(("disc", center, radius, color), center - new Vector2(radius), center + new Vector2(radius), color, FlatStyle.Paint,
            () => Disc(center, radius));
    }

    internal static List<Vector2> Disc(Vector2 center, float radius)
    {
        const int steps = 32;
        var triangles = new List<Vector2>();
        for (var i = 0; i < steps; i++) triangles.AddRange([center, OnCircle(i), OnCircle(i + 1)]);
        return triangles;

        Vector2 OnCircle(int i)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / steps);
            return center + new Vector2(cos, sin) * radius;
        }
    }

    // ---- Objects ----

    private void AddObject(WorldObject obj)
    {
        var shape = ObjectCatalog.Find(obj.Type)?.Shape ?? ObjectShape.Box;
        var color = WorldColor.Parse(obj.Color);
        var placement = Matrix4x4.CreateRotationY(float.DegreesToRadians(obj.Rotation)) * Matrix4x4.CreateTranslation(obj.Position);
        var (trunk, metal) = (new Vector3(0.42f, 0.30f, 0.21f), new Vector3(0.30f, 0.31f, 0.35f));

        // Positions and sizes are fractions of the object's size, so every shape stretches with it.
        switch (shape)
        {
            case ObjectShape.Building:
                Part(SolidMesh.Box, new(0, 0, 0), new(1, 1, 1), color, SolidStyle.Windows);
                Part(SolidMesh.Box, new(0.15f, 1, 0.1f), new(0.35f, 2.5f / obj.Size.Y, 0.35f), color * 0.75f);
                break;
            case ObjectShape.House:
                Part(SolidMesh.Box, new(0, 0, 0), new(0.92f, 0.6f, 0.94f), color, SolidStyle.Windows);
                Part(SolidMesh.Roof, new(0, 0.6f, 0), new(1, 0.4f, 1), Vector3.Lerp(new(0.62f, 0.31f, 0.27f), color, 0.5f));
                break;
            case ObjectShape.Tree:
                Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.09f, 0.4f, 0.09f), trunk);
                Part(SolidMesh.Sphere, new(0, 0.28f, 0), new(1, 0.72f, 1), color);
                break;
            case ObjectShape.Palm:
                Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.07f, 0.88f, 0.07f), trunk * 1.35f);
                for (var i = 0; i < 7; i++)
                {
                    var turn = Matrix4x4.CreateRotationY(i * MathF.Tau / 7);
                    var leaf = Matrix4x4.CreateScale(0.5f, 0.035f, 0.13f) * Matrix4x4.CreateTranslation(0.25f, 0, 0) *
                               Matrix4x4.CreateRotationZ(-0.3f) * turn * Matrix4x4.CreateTranslation(0, 0.9f, 0);
                    _scene.Solids[SolidMesh.Sphere].Add(new(leaf * Matrix4x4.CreateScale(obj.Size) * placement, new(color, SolidStyle.Plain)));
                }
                break;
            case ObjectShape.Bush or ObjectShape.Rock:
                Part(SolidMesh.Sphere, new(0, -0.25f, 0), new(1, 1.25f, 1), color);
                break;
            case ObjectShape.Streetlight:
                Part(SolidMesh.Cylinder, new(-0.45f, 0, 0), new(0.1f, 0.97f, 0.3f), metal);
                Part(SolidMesh.Box, new(0, 0.96f, 0), new(1, 0.02f, 0.25f), metal);
                Part(SolidMesh.Box, new(0.3f, 0.93f, 0), new(0.4f, 0.03f, 0.7f), color, SolidStyle.Glow);
                break;
            case ObjectShape.Marker:
                Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.12f, 0.6f, 0.12f), metal);
                Part(SolidMesh.Sphere, new(0, 0.5f, 0), new(1, 0.5f, 1), color, SolidStyle.Glow);
                break;
            default:
                Part(SolidMesh.Box, new(0, 0, 0), new(1, 1, 1), color);
                break;
        }

        void Part(SolidMesh mesh, Vector3 at, Vector3 size, Vector3 rgb, float style = SolidStyle.Plain) =>
            _scene.Solids[mesh].Add(new(
                Matrix4x4.CreateScale(size * obj.Size) * Matrix4x4.CreateTranslation(at * obj.Size) * placement, new(rgb, style)));
    }
}
