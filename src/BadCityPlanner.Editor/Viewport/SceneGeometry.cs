using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Editor.Models;

namespace BadCityPlanner.Editor.Viewport;

/// <param name="Position">World position.</param>
/// <param name="Color">RGB plus a <see cref="FlatStyle"/> in W.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct FlatVertex(Vector3 Position, Vector4 Color);

/// <param name="Transform">From the unit shape to the world.</param>
/// <param name="Color">RGB plus a <see cref="SolidStyle"/> in W, which models do not use.</param>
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
    /// <summary>Where each model stands, and in which colour.</summary>
    public Dictionary<TriangleMesh, List<SolidInstance>> Models { get; } = [];
}

/// <summary>
/// Turns the world into triangles. Draping paint over hills is the expensive part, so finished
/// pieces are kept and reused until the piece itself or the ground below it changes.
/// </summary>
public sealed class SceneBuilder
{
    private const float BaseExtent = 40000;
    private static readonly Vector3 SunDirection = Vector3.Normalize(new(0.45f, 0.75f, 0.35f));

    private Dictionary<object, (List<TerrainTile> Tiles, FlatPiece Piece)> _pieces = [], _previousPieces = [];
    private SceneGeometry _scene = new();
    private Ground _ground = new([]);
    private Library _library = Library.Standard;
    /// <summary>What the kept pieces were painted with.</summary>
    private ImmutableArray<SurfaceType> _surfaces = [];

    public SceneGeometry Build(World world)
    {
        _scene = new SceneGeometry();
        _ground = world.Ground;
        _library = world.Info.Library;
        if (_library.Surfaces != _surfaces) _pieces = [];
        _surfaces = _library.Surfaces;
        // Pieces that are not asked for in this round are dropped after it.
        (_previousPieces, _pieces) = (_pieces, []);

        AddTerrain(_library.SurfaceOf(world.Info.BaseSurface));
        foreach (var area in world.All<Area>().OrderBy(a => a.Layer).ThenBy(a => a.Id, StringComparer.Ordinal)) AddArea(area);
        AddRoads(world);
        foreach (var obj in world.All<WorldObject>()) AddObject(obj);
        _previousPieces = [];
        return _scene;
    }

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
    private static float Shade(Vector3 normal) => 0.45f + 0.55f * Math.Max(0, Vector3.Dot(normal, SunDirection)) / SunDirection.Y;

    // ---- Ground ----

    private void AddTerrain(SurfaceType baseSurface)
    {
        // The bed of a sea shows wherever it is raised above the water.
        var color = (baseSurface.Liquid ? Paint.BedOf(baseSurface, _library) : Paint.Of(baseSurface)).Color;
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
        if (baseSurface.Liquid) Append(FlatPass.Water, Plane(new(-e), new(e), 0, Paint.Of(baseSurface).Color, FlatStyle.Water));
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
        var (_, color, isLiquid) = Paint.Of(_library.SurfaceOf(area.Surface));
        Vector2 min = area.Points.Aggregate(Vector2.Min), max = area.Points.Aggregate(Vector2.Max);
        // Level things do not depend on the ground at all.
        if (isLiquid)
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

    // ---- Roads and objects ----

    private void AddRoads(World world)
    {
        var roads = RoadPaint.RoadsOf(world);
        foreach (var coat in RoadPaint.Coats(world, roads)) AddPaint(coat.Key, coat.Min, coat.Max, coat.Paint.Color, FlatStyle.Paint, coat.Triangles);
        new StructureBuilder(_ground, (_, key, pass, tiles, build) => AddPiece(key, pass, tiles,
            () => build().Select(v => new FlatVertex(v.Position, new(v.Paint.Color * Shade(v.Normal), FlatStyle.Paint))))).Add(world, roads);
    }

    private void AddObject(WorldObject obj)
    {
        var placement = Matrix4x4.CreateRotationY(float.DegreesToRadians(obj.Rotation)) * Matrix4x4.CreateTranslation(obj.Position);
        var type = _library.FindObject(obj.Type);
        if (type is not null && ModelCache.MeshOf(_library, type) is { } mesh)
        {
            if (!_scene.Models.TryGetValue(mesh, out var instances)) _scene.Models[mesh] = instances = [];
            var turn = mesh is Model ? Matrix4x4.CreateRotationY(float.DegreesToRadians(type.ModelTurn)) : Matrix4x4.Identity;
            instances.Add(new(turn * Matrix4x4.CreateScale(obj.Size) * placement, new(WorldColor.Parse(obj.Color), 1)));
            return;
        }
        foreach (var part in ObjectParts.Of(obj, type?.Shape ?? ObjectShape.Box)) _scene.Solids[part.Mesh].Add(new(part.Transform * placement, new(part.Color, part.Style)));
    }
}
