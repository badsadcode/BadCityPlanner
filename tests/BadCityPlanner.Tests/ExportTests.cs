using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Samples;
using BadCityPlanner.Editor.Export;

namespace BadCityPlanner.Tests;

public class ExportTests
{
    /// <summary>Reads an exported file back, the way an engine would.</summary>
    private sealed class Glb
    {
        public readonly record struct Triangle(string Node, string Material, Vector3 A, Vector3 B, Vector3 C)
        {
            public float? HeightAt(Vector2 p)
            {
                Vector2 a = A.Flat(), ab = B.Flat() - a, ac = C.Flat() - a, ap = p - a;
                var area = ab.X * ac.Y - ab.Y * ac.X;
                if (Math.Abs(area) < 1e-6f) return null;
                float u = (ap.X * ac.Y - ap.Y * ac.X) / area, v = (ab.X * ap.Y - ab.Y * ap.X) / area;
                return u < 0 || v < 0 || u + v > 1 ? null : A.Y + u * (B.Y - A.Y) + v * (C.Y - A.Y);
            }
        }

        public JsonNode Json { get; }
        public List<Triangle> Triangles { get; } = [];
        private readonly byte[] _data;

        public Glb(World world)
        {
            using var stream = new MemoryStream();
            WorldExporter.Export(world, stream);
            var bytes = stream.ToArray();
            Assert.Equal("glTF"u8, bytes.AsSpan(0, 4));
            Assert.Equal(bytes.Length, Int(bytes, 8));
            var jsonLength = Int(bytes, 12);
            Json = JsonNode.Parse(bytes.AsSpan(20, jsonLength))!;
            _data = bytes[(28 + jsonLength)..];

            foreach (var node in Nodes.Where(n => n["mesh"] is not null))
                foreach (var part in Json["meshes"]![(int)node["mesh"]!]!["primitives"]!.AsArray())
                {
                    var at = node["translation"] is JsonArray t ? new Vector3((float)t[0]!, (float)t[1]!, (float)t[2]!) : default;
                    var points = Read<Vector3>((int)part!["attributes"]!["POSITION"]!);
                    var indices = Read<uint>((int)part["indices"]!);
                    var material = (string)Json["materials"]![(int)part["material"]!]!["name"]!;
                    for (var i = 0; i < indices.Length; i += 3)
                        Triangles.Add(new((string)node["name"]!, material, points[indices[i]] + at, points[indices[i + 1]] + at, points[indices[i + 2]] + at));
                }
        }

        public IEnumerable<JsonNode> Nodes => Json["nodes"]!.AsArray()!;
        public JsonNode NodeOf(string id) => Nodes.Single(n => ((string)n["name"]!).EndsWith(id, StringComparison.Ordinal));

        /// <summary>Upward faces at a spot, the highest first.</summary>
        public List<(float Height, string Material)> Stack(Vector2 p) => Stack(Triangles, p);

        public static List<(float Height, string Material)> Stack(IEnumerable<Triangle> triangles, Vector2 p) =>
        [
            .. triangles.Where(t => Vector3.Cross(t.B - t.A, t.C - t.A).Y > 0).Select(t => (Height: t.HeightAt(p), t.Material))
                .Where(h => h.Height is not null).Select(h => (h.Height!.Value, h.Material)).OrderByDescending(h => h.Value)
        ];

        private T[] Read<T>(int accessor) where T : unmanaged
        {
            var info = Json["accessors"]![accessor]!;
            var view = Json["bufferViews"]![(int)info["bufferView"]!]!;
            return MemoryMarshal.Cast<byte, T>(_data.AsSpan((int)view["byteOffset"]!, (int)view["byteLength"]!))[..(int)info["count"]!].ToArray();
        }

        private static int Int(byte[] bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at));
    }

    private readonly TestWorld _t = new();

    [Fact]
    public void Surfaces_of_the_sample_never_share_a_spot_and_leave_no_gaps()
    {
        var world = SampleIsland.Create();
        var objects = world.All<WorldObject>().Select(o => o.Id).ToHashSet();
        var glb = new Glb(world);
        glb.Triangles.RemoveAll(t => t.Node == "Model" || objects.Contains(t.Node.Split(' ')[^1]));
        // Checking every triangle for every point would take ages.
        var near = glb.Triangles.SelectMany(t =>
        {
            Vector2 min = Vector2.Min(t.A.Flat(), Vector2.Min(t.B.Flat(), t.C.Flat())) / 32, max = Vector2.Max(t.A.Flat(), Vector2.Max(t.B.Flat(), t.C.Flat())) / 32;
            return from x in Enumerable.Range((int)MathF.Floor(min.X), (int)MathF.Floor(max.X) - (int)MathF.Floor(min.X) + 1)
                   from z in Enumerable.Range((int)MathF.Floor(min.Y), (int)MathF.Floor(max.Y) - (int)MathF.Floor(min.Y) + 1)
                   select (Cell: (x, z), Triangle: t);
        }).ToLookup(x => x.Cell, x => x.Triangle);
        var tunnel = world.All<Road>().Single(r => r.Structure == RoadStructure.Tunnel);
        var random = new Random(1);
        for (var i = 0; i < 3000; i++)
        {
            // Odd fractions keep the points off the edges between triangles.
            var p = new Vector2(random.NextSingle() * 640 - 240.0137f, random.NextSingle() * 440 - 220.0071f);
            var stack = Glb.Stack(near[((int)MathF.Floor(p.X / 32), (int)MathF.Floor(p.Y / 32))], p);
            Assert.True(stack.Count > 0, $"Nothing at {p}");
            for (var k = 1; k < stack.Count; k++)
                Assert.True(stack[k - 1].Height - stack[k].Height > 0.005f,
                    $"{stack[k - 1]} and {stack[k]} overlap at {p}");
            // Whatever is on top is never below the ground, except in the mouths of the tunnel.
            if (world.CurveOf(tunnel).Closest(p.Lift(0)).Distance > tunnel.GetHalfDeck())
                Assert.True(stack[0].Height > world.Ground.Height(p) - 0.01f, $"The ground is missing at {p}");
        }
    }

    [Fact]
    public void Designed_buildings_share_their_mesh_and_are_stretched()
    {
        var house = Library.Standard.FindObject("building.house")!;
        var (a, b) = (house.Create(Vector3.Zero), house.Create(new(40, 0, 0)));
        _t.Do(e => { e.Put(a); e.Put(b with { Size = b.Size * 2 }); });
        var glb = new Glb(_t.World);
        var (first, second) = (ModelOf(a.Id), ModelOf(b.Id));
        Assert.Equal((int)first["mesh"]!, (int)second["mesh"]!);
        Assert.Null(first["scale"]);
        Assert.Equal([2f, 2, 2], second["scale"]!.AsArray().Select(v => (float)v!));
        Assert.Contains(glb.Triangles, t => t.Material == "Wall #d9a77f");

        JsonNode ModelOf(string id) => glb.Nodes.ElementAt((int)glb.NodeOf(id)["children"]![0]!);
    }

    [Fact]
    public void Later_paint_replaces_what_is_below_it()
    {
        _t.Do(e => e.Put(new Area { Id = "area_a", Surface = "sand", Points = [new(-50, -50), new(50, -50), new(50, 50), new(-50, 50)] }));
        _t.Build(new(-40, 0, 0), new(40, 0, 0));
        _t.Do(e => e.Raise(new(0, 30), 30, 5));
        var glb = new Glb(_t.World);

        Assert.Equal("Asphalt", Assert.Single(glb.Stack(new(10.3f, 1.7f))).Material);
        Assert.Equal("Pavement", Assert.Single(glb.Stack(new(10.3f, 4.6f))).Material);
        Assert.Equal("Sand", Assert.Single(glb.Stack(new(10.3f, 30.1f))).Material);
        Assert.Equal("Grass", Assert.Single(glb.Stack(new(80.3f, 1.7f))).Material);
    }

    [Fact]
    public void Tunnels_open_the_ground_and_bridges_leave_it()
    {
        _t.Do(e => e.Raise(new(0, 0), 60, 20));
        _t.Do(e => e.Connect(e.NodeAt(new(-80, 0, 0), 1), e.NodeAt(new(80, 0, 0), 1), TestWorld.Street with { Structure = RoadStructure.Tunnel }));
        _t.Do(e => e.Connect(e.NodeAt(new(-80, 0, 150), 1), e.NodeAt(new(80, 0, 150), 1), TestWorld.Street with { Structure = RoadStructure.Bridge, Arch = 9 }));
        var glb = new Glb(_t.World);
        var mouth = Enumerable.Range(20, 60).Select(x => new Vector2(-x + 0.3f, 1.3f)).First(p => _t.World.Ground.Height(p) is > 1 and < 5);

        Assert.Equal(["Asphalt"], glb.Stack(mouth).Select(s => s.Material));
        Assert.Equal(["Grass", "Asphalt"], glb.Stack(new(0.3f, 1.3f)).Select(s => s.Material));
        Assert.Equal(["Asphalt", "Grass"], glb.Stack(new(10.3f, 151.3f)).Select(s => s.Material));
    }

    [Fact]
    public void The_surface_is_watertight()
    {
        _t.Do(e => e.Put(new Area { Id = "area_a", Surface = "sand", Points = [new(-61, -53), new(57, -49), new(43, 71), new(-38, 50)] }));
        _t.Do(e => e.Put(new Area { Id = "area_b", Surface = "water", Layer = 1, Points = [new(-33, -4), new(34, -3), new(37, 64), new(-35, 62)] }));
        _t.Build(new(-40, 0, -3), new(90, 0, 31));
        _t.Build(new(10, 0, -90), new(-13, 0, 80));
        _t.Do(e => e.Raise(new(0, 30), 30, -5));
        _t.Do(e => e.Raise(new(60, -30), 40, 7));

        // From above, every edge has to continue in exactly one neighbour that runs the other way,
        // apart from the outer border and the bottom, which starts a little below the shore.
        var edges = new Glb(_t.World).Triangles.SelectMany(t => new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) }).ToList();
        var known = edges.ToHashSet();
        var loose = edges.Where(e => !known.Contains((e.Item2, e.Item1)))
            .Where(e => Math.Abs(e.Item1.X) < 2000 && Math.Abs(e.Item1.Z) < 2000 && e.Item1.Y > -0.045f).ToList();
        Assert.True(loose.Count == 0, $"{loose.Count} of {edges.Count} edges are loose, e.g. {string.Join("; ", loose.Take(4))}");
    }

    [Theory, InlineData(0), InlineData(-3)]
    public void A_pond_covers_flat_ground_but_keeps_its_bottom(float depth)
    {
        _t.Do(e => e.Raise(Vector2.Zero, 60, depth));
        _t.Do(e => e.Put(new Area { Id = "area_pond", Surface = "water", Layer = 1, Points = [new(-20, -20), new(20, -20), new(20, 20), new(-20, 20)] }));
        var stack = new Glb(_t.World).Stack(new(1.3f, 0.4f)).Select(s => s.Material);
        Assert.Equal(depth == 0 ? ["Water"] : ["Water", "Grass"], stack);
    }

    [Fact]
    public void Every_entity_is_a_node_that_carries_its_data()
    {
        var world = SampleIsland.Create();
        var glb = new Glb(world);
        foreach (var entity in world.Entities.Where(e => e is WorldObject or Road or Area or Note))
            Assert.Equal(entity.Id, (string)glb.NodeOf(entity.Id)["extras"]!["id"]!);

        var light = _t.Place("prop.streetlight", new(3, 1, 2)) with
        {
            Rotation = 90, Properties = ImmutableSortedDictionary<string, PropertyValue>.Empty.Add("flickers", new BoolValue(true))
        };
        _t.Do(e => e.Put(light));
        var spawn = _t.Place("marker.spawn", new(5, 0, 5));
        glb = new Glb(_t.World);
        var node = glb.NodeOf(light.Id);
        Assert.True((bool)node["extras"]!["properties"]!["flickers"]!);
        Assert.Equal([3f, 1f, 2f], node["translation"]!.AsArray().Select(n => (float)n!));
        // The same turn that the editor uses.
        Assert.Equal(Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateRotationY(MathF.PI / 2)).Y, (float)node["rotation"]![1]!, 0.001f);
        Assert.Null(glb.NodeOf(spawn.Id)["mesh"]);
    }

    [Fact]
    public void An_empty_world_can_be_exported() => Assert.Equal("Grass", Assert.Single(new Glb(new World()).Stack(new(3.1f, 3.2f))).Material);
}
