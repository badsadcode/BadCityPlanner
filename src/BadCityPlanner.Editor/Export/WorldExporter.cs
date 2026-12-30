using System.Numerics;
using System.Text.Json.Nodes;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.Models;
using BadCityPlanner.Editor.Viewport;

namespace BadCityPlanner.Editor.Export;

/// <summary>
/// Writes a world as a binary glTF file. Every object, road, area and note becomes a node that
/// carries its data; docs/gltf-export.md describes the result.
/// </summary>
public static class WorldExporter
{
    private const int Tile = TerrainTile.Metres;
    /// <summary>How far the flat ground or sea goes on around the world.</summary>
    private const float Surroundings = 8 * Tile;
    private const float RaisedCell = 16;
    private static readonly Vector2 WindowSize = new(3, 3.4f);

    /// <summary>Writes the file. When that fails, a file that was there before is still intact.</summary>
    public static void Export(World world, string path)
    {
        var temporary = path + ".tmp";
        try
        {
            using (var stream = File.Create(temporary)) Export(world, stream);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static void Export(World world, Stream output)
    {
        var file = new GltfFile();
        var library = world.Info.Library;
        var (ground, meshes) = AddSurfaces(world, file);

        var roots = new List<int> { file.Node("Ground", children: ground) };
        AddGroup("Roads", world.All<Road>().Select(r => file.Node(NameOf(r, "Road"), MeshOf(r), extras: Data(r, "road"))));
        AddGroup("Areas", world.All<Area>().Select(a => file.Node(NameOf(a, $"{library.SurfaceOf(a.Surface).Name} area"), MeshOf(a), extras: Data(a, "area"))));
        var objects = new ObjectExporter(file, library);
        foreach (var group in world.All<WorldObject>().GroupBy(o => library.FindObject(o.Type)?.Category ?? "Other").OrderBy(g => g.Key, StringComparer.Ordinal))
            AddGroup(group.Key, group.Select(o => file.Node(NameOf(o, library.FindObject(o.Type)?.Name ?? o.Type),
                objects.MeshFor(o), o.Position, o.Rotation, Data(o, "object"), objects.ModelFor(o))));
        AddGroup("Notes", world.All<Note>().Select(n => file.Node(NameOf(n, "Note"), position: n.Position, extras: Data(n, "note"))));
        file.Write(output, world.Info.Name, [file.Node(world.Info.Name, children: roots)]);

        int? MeshOf(Entity entity) => meshes.TryGetValue(entity.Id, out var parts) ? file.Mesh(entity.Id, parts.Finish(file)) : null;

        void AddGroup(string name, IEnumerable<int> nodes)
        {
            var list = nodes.ToList();
            if (list.Count > 0) roots.Add(file.Node(name, children: list));
        }
    }

    /// <summary>The ID comes last, so that scripts can find a node by it and people can still read the name.</summary>
    private static string NameOf(Entity entity, string kind) => $"{(entity.Name.Length > 0 ? entity.Name : kind)} {entity.Id}";

    private static JsonObject Data(Entity entity, string kind)
    {
        var data = WorldStore.ToJson(entity);
        data["kind"] = kind;
        return data;
    }

    /// <summary>Makes the ground, and collects what belongs to roads and water areas by the ID of their entity.</summary>
    private static (List<int> Nodes, Dictionary<string, Surface> ByOwner) AddSurfaces(World world, GltfFile file)
    {
        var ground = world.Ground;
        var library = world.Info.Library;
        SurfaceCutter onGround = new(ground), raised = new(ground);
        var byOwner = new Dictionary<string, Surface>();

        foreach (var area in world.All<Area>().OrderBy(a => a.Layer).ThenBy(a => a.Id, StringComparer.Ordinal))
        {
            var paint = Paint.Of(library.SurfaceOf(area.Surface));
            onGround.Add(new(paint.IsLiquid ? LayerKind.Water : LayerKind.Ground, paint, paint.IsLiquid ? area.Id : "", area.WaterLevel),
                Polygon.Triangulate(area.Points).Select(i => area.Points[i]));
        }
        var roads = RoadPaint.RoadsOf(world);
        foreach (var coat in RoadPaint.Coats(world, roads))
        {
            var layer = new Layer(LayerKind.Ground, coat.Paint);
            if (coat.Outline is not null) onGround.AddOutline(layer, coat.Outline);
            else onGround.Add(layer, coat.Triangles());
        }
        new StructureBuilder(ground, AddStructure).Add(world, roads);

        var baseSurface = library.SurfaceOf(world.Info.BaseSurface);
        var isSea = baseSurface.Liquid;
        var land = new Layer(LayerKind.Ground, isSea ? Paint.BedOf(baseSurface, library) : Paint.Of(baseSurface));
        var sea = new Layer(LayerKind.Water, Paint.Of(baseSurface));
        var (min, max) = Extent(world);
        var nodes = new List<int>();
        var level = new Surface();
        var pieces = new List<(Surface Target, Layer Layer, Vector3[] Outline)>();
        var tiles = new List<(string Name, Surface Surface)>();
        foreach (var (corner, cut) in onGround.CutGround(min, max, Tile, isSea ? [land, sea] : [land]))
        {
            var tile = new Surface();
            tiles.Add(($"Ground {corner.X / Tile:0} {corner.Y / Tile:0}", tile));
            foreach (var (layer, outline) in cut)
                pieces.Add((layer.Owner.Length > 0 ? OwnedBy(layer.Owner) : layer.Kind == LayerKind.Water ? level : tile, layer, outline));
        }
        // In squares like the rest: triangles that are kilometres long show cracks when seen from close by.
        for (var z = min.Y - Surroundings; z < max.Y + Surroundings; z += Tile)
            for (var x = min.X - Surroundings; x < max.X + Surroundings; x += Tile)
                if (x < min.X || z < min.Y || x >= max.X || z >= max.Y)
                    pieces.Add((level, isSea ? sea : land, [.. Convex.Rectangle(new(x, z), new(x + Tile, z + Tile)).Select(p => p.Lift(0))]));
        foreach (var (layer, outline) in raised.CutRaised(RaisedCell)) pieces.Add((OwnedBy(layer.Owner), layer, outline));

        var stitcher = new Stitcher();
        for (var i = 0; i < pieces.Count; i++) pieces[i] = pieces[i] with { Outline = stitcher.Weld(pieces[i].Layer.Kind, pieces[i].Outline) };
        foreach (var (target, layer, outline) in pieces)
            target.Add(layer.Paint, stitcher.Triangles(layer.Kind, outline), p => layer.Kind == LayerKind.Ground ? ground.Normal(p.Flat()) : Vector3.UnitY);

        foreach (var (name, tile) in tiles)
            if (file.Mesh(name, tile.Finish(file)) is { } mesh) nodes.Add(file.Node(name, mesh));
        var surroundings = isSea ? "Sea" : "Surroundings";
        nodes.Add(file.Node(surroundings, file.Mesh(surroundings, level.Finish(file))));
        return (nodes, byOwner);

        void AddStructure(Road owner, object key, FlatPass pass, List<TerrainTile> tiles, Func<IEnumerable<SurfaceVertex>> build)
        {
            var vertices = build().ToArray();
            for (var i = 0; i < vertices.Length; i += 3)
            {
                Vector3[] corners = [vertices[i].Position, vertices[i + 1].Position, vertices[i + 2].Position];
                var (normal, paint) = (vertices[i].Normal, vertices[i].Paint);
                if (pass == FlatPass.Hole) onGround.Add(new(LayerKind.Hole, default), corners);
                else if (normal != Vector3.UnitY) OwnedBy(owner.Id).AddFacing(paint, corners, normal);
                else
                {
                    var layer = new Layer(LayerKind.Raised, paint, owner.Id);
                    raised.Add(layer, corners);
                    onGround.Add(layer, corners);
                }
            }
        }

        Surface OwnedBy(string id)
        {
            if (!byOwner.TryGetValue(id, out var surface)) byOwner[id] = surface = new Surface();
            return surface;
        }
    }

    /// <summary>The part of the map that needs more than flat ground, in whole tiles.</summary>
    private static (Vector2 Min, Vector2 Max) Extent(World world)
    {
        const float margin = 64;
        var points = world.All<WorldObject>().Select(o => o.Position.Flat())
            .Concat(world.All<Road>().SelectMany(r =>
            {
                var (min, max) = RoadPaint.Bounds(world.CurveOf(r), r.GetHalfDeck());
                return new[] { min, max };
            }))
            .Concat(world.All<Area>().SelectMany(a => a.Points)).ToList();
        var corners = points.SelectMany(p => new[] { (p - new Vector2(margin)) / Tile, (p + new Vector2(margin)) / Tile })
            .Select(p => new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y)))
            .Concat(world.Ground.ShapedTiles().Select(t => new Vector2(t.X, t.Z))).DefaultIfEmpty().ToList();
        return (corners.Aggregate(Vector2.Min) * Tile, (corners.Aggregate(Vector2.Max) + Vector2.One) * Tile);
    }

    /// <summary>Triangles by paint, which become the parts of one mesh.</summary>
    private sealed class Surface
    {
        private readonly Dictionary<Paint, MeshPart> _parts = [];

        /// <summary>Adds one triangle whose corners may be in any order.</summary>
        public void AddFacing(Paint paint, Vector3[] corners, Vector3 normal) =>
            PartOf(paint).AddFacingNormal(new(corners[0], normal, default), new(corners[1], normal, default), new(corners[2], normal, default));

        /// <summary>Adds triangles that already face the right way, three corners each.</summary>
        public void Add(Paint paint, IReadOnlyList<Vector3> corners, Func<Vector3, Vector3> normal)
        {
            var part = PartOf(paint);
            for (var i = 0; i < corners.Count; i += 3) part.Add(Vertex(corners[i]), Vertex(corners[i + 1]), Vertex(corners[i + 2]));

            MeshVertex Vertex(Vector3 p) => new(p, normal(p), default);
        }

        private MeshPart PartOf(Paint paint)
        {
            if (!_parts.TryGetValue(paint, out var part)) _parts[paint] = part = new MeshPart();
            return part;
        }

        public IEnumerable<(int, MeshPart)> Finish(GltfFile file) => _parts.Select(p => (MaterialFor(file, p.Key), p.Value));

        private static int MaterialFor(GltfFile file, Paint paint) =>
            // Walls that end above the ground show their back.
            file.Material(paint.Name, paint.Color, roughness: paint.IsLiquid ? 0.15f : 0.95f,
                twoSided: paint == StructureBuilder.Portal || paint == StructureBuilder.TunnelWall || paint == StructureBuilder.TunnelCeiling);
    }

    /// <summary>Makes one mesh for all objects that look the same.</summary>
    private sealed class ObjectExporter(GltfFile file, Library library)
    {
        private readonly Dictionary<(string Type, Vector3 Size, string Color), int?> _meshes = [];
        private readonly Dictionary<(BuildingModel Building, string Color), int?> _buildings = [];
        private int? _windows;

        public int? MeshFor(WorldObject obj)
        {
            var key = (obj.Type, obj.Size, obj.Color);
            // Markers tell a script where something is. Nobody should bump into them.
            var type = library.FindObject(obj.Type);
            if (type?.Shape == ObjectShape.Marker || ModelOf(obj) is not null || BuildingOf(obj) is not null) return null;
            if (_meshes.TryGetValue(key, out var mesh)) return mesh;
            var parts = new Dictionary<int, MeshPart>();
            foreach (var part in ObjectParts.Of(obj, type?.Shape ?? ObjectShape.Box)) Add(part, parts);
            return _meshes[key] = file.Mesh($"{obj.Type} {obj.Color}", parts.Select(p => (p.Key, p.Value)));
        }

        /// <summary>The node with the model of an object, stretched to its size, or null when it has no model.</summary>
        public List<int>? ModelFor(WorldObject obj)
        {
            if (ModelOf(obj) is not var (model, turn)) return BuildingOf(obj) is { } building ? [NodeFor(building, obj)] : null;
            var isSideways = turn / 90 % 2 != 0;
            var size = isSideways ? new Vector3(obj.Size.Z, obj.Size.Y, obj.Size.X) : obj.Size;
            var scale = new Vector3(Scale(size.X, model.Size.X), Scale(size.Y, model.Size.Y), Scale(size.Z, model.Size.Z));
            var rotation = turn == 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(turn));
            // The middle of its base goes to the position of the object.
            var foot = model.Min + new Vector3(model.Size.X / 2, 0, model.Size.Z / 2);
            return [file.ModelNode(model, Vector3.Transform(foot * -scale, rotation), rotation, scale)];

            // A size that was not changed should come out as exactly 1.
            static float Scale(float wanted, float actual) => actual <= 0 || Math.Abs(wanted - actual) < 0.0006f ? 1 : wanted / actual;
        }

        /// <summary>Buildings of one type and colour share their mesh, whatever their size.</summary>
        private int NodeFor(BuildingModel building, WorldObject obj)
        {
            if (!_buildings.TryGetValue((building, obj.Color), out var mesh))
            {
                var parts = new List<(int, MeshPart)>();
                foreach (var (paint, corners) in building.Mesh.Triangles)
                {
                    var color = WorldColor.Parse(paint.Color ?? obj.Color);
                    var part = new MeshPart();
                    for (var i = 0; i < corners.Count; i += 3)
                    {
                        var normal = Vector3.Normalize(Vector3.Cross(corners[i + 1] - corners[i], corners[i + 2] - corners[i]));
                        // In metres, so that a texture for bricks or tiles has the same size everywhere.
                        var across = Math.Abs(normal.Y) > 0.99f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
                        var down = Vector3.Cross(across, normal);
                        part.Add(Vertex(corners[i]), Vertex(corners[i + 1]), Vertex(corners[i + 2]));

                        MeshVertex Vertex(Vector3 p) => new(p, normal, new(Vector3.Dot(p, across), Vector3.Dot(p, down)));
                    }
                    parts.Add((file.Material($"{paint.Name} {HexOf(color)}", color, roughness: paint.Name == "Glass" ? 0.15f : 0.95f), part));
                }
                _buildings[(building, obj.Color)] = mesh = file.Mesh($"{obj.Type} {obj.Color}", parts);
            }
            var scale = obj.Size / building.Size;
            // A size that was not changed should come out as exactly 1.
            if (Vector3.Distance(scale, Vector3.One) < 0.0001f) scale = Vector3.One;
            return file.Stretched(file.Node("Model", mesh), Quaternion.Identity, scale);
        }

        private BuildingModel? BuildingOf(WorldObject obj) =>
            library.FindObject(obj.Type) is { Shape: not ObjectShape.Marker, Building: { } design } ? BuildingModel.Of(design) : null;

        private static string HexOf(Vector3 color) => $"#{(int)MathF.Round(color.X * 255):x2}{(int)MathF.Round(color.Y * 255):x2}{(int)MathF.Round(color.Z * 255):x2}";

        private (Model Model, int Turn)? ModelOf(WorldObject obj) =>
            library.FindObject(obj.Type) is { Shape: not ObjectShape.Marker } type && ModelCache.Find(library, type) is { } model ? (model, type.ModelTurn) : null;

        private void Add(ObjectPart part, Dictionary<int, MeshPart> parts)
        {
            var hex = HexOf(part.Color);
            var plain = part.Style == SolidStyle.Glow ? file.Material($"{hex} glow", part.Color, glows: true) : file.Material(hex, part.Color);
            Matrix4x4.Invert(part.Transform, out var inverse);
            var forNormals = Matrix4x4.Transpose(inverse);
            // Parts with windows are not rotated, so their size is on the diagonal.
            var size = new Vector3(part.Transform.M11, part.Transform.M22, part.Transform.M33);

            var vertices = SolidMeshes.Build(part.Mesh);
            for (var i = 0; i < vertices.Count; i += 3)
            {
                var hasWindows = part.Style == SolidStyle.Windows && Math.Abs(vertices[i].Normal.Y) < 0.5f;
                var material = hasWindows ? file.Material($"{hex} windows", part.Color, texture: _windows ??= file.Texture("Windows", 64, WindowPixel)) : plain;
                if (!parts.TryGetValue(material, out var target)) parts[material] = target = new MeshPart();
                target.AddFacingNormal(Vertex(vertices[i]), Vertex(vertices[i + 1]), Vertex(vertices[i + 2]));

                MeshVertex Vertex(SolidVertex v)
                {
                    var metres = v.Position * size;
                    // Texture rows go down, floors go up.
                    var uv = hasWindows ? new Vector2(Math.Abs(v.Normal.X) > 0.5f ? metres.Z : metres.X, -metres.Y) / WindowSize : default;
                    return new(Vector3.Transform(v.Position, part.Transform), Vector3.Normalize(Vector3.TransformNormal(v.Normal, forNormals)), uv);
                }
            }
        }

        /// <summary>One window of one floor. White is wall, which the material gives its colour.</summary>
        private static Vector3 WindowPixel(int x, int y)
        {
            Vector2 p = new((x + 0.5f) / 64, 1 - (y + 0.5f) / 64);
            return p.X is > 0.2f and < 0.8f && p.Y is > 0.25f and < 0.8f ? new(0.30f, 0.36f, 0.46f) : Vector3.One;
        }
    }
}
