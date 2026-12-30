using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.Export;
using BadCityPlanner.Editor.Models;

namespace BadCityPlanner.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("badcity-").FullName;
    private readonly TestWorld _t = new();

    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly ObjectType Barn = new() { Key = "farm.barn", Name = "Barn", Category = "Farm", Model = "barn.glb", Size = new(2, 4, 6) };

    private static Library WithBarn(string material = "Brick", ObjectType? type = null) => Library.Standard with
    {
        Objects = Library.Standard.Objects.Add(type ?? Barn), Models = Library.Standard.Models.Add("barn.glb", new ModelFile(TestModel.Box(material)))
    };

    [Fact]
    public void A_library_with_models_and_properties_survives_a_round_trip()
    {
        var properties = ImmutableSortedDictionary<string, PropertyValue>.Empty.Add("doors", new NumberValue(2));
        var library = WithBarn(type: Barn with { Properties = properties, ModelTurn = 90, LevelGround = true });
        WorldStore.Save(new World(new WorldInfo { Library = library }), _folder);

        var loaded = WorldStore.Load(_folder);
        Assert.Empty(loaded.Warnings);
        Assert.True(library.SameAs(loaded.World.Info.Library));
        Assert.False(Library.Standard.SameAs(loaded.World.Info.Library));
        // The same folder works as a library to add to another world.
        Assert.True(library.SameAs(LibraryStore.Load(_folder)));
    }

    [Fact]
    public void A_missing_model_is_a_warning_and_a_path_as_model_is_refused()
    {
        WorldStore.Save(new World(new WorldInfo { Library = WithBarn() }), _folder);
        File.Delete(Path.Combine(_folder, "models", "barn.glb"));
        Assert.Contains("barn.glb", Assert.Single(WorldStore.Load(_folder).Warnings));

        var path = Path.Combine(_folder, "library.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"barn.glb\"", "\"../barn.glb\""));
        Assert.Contains("farm.barn", Assert.Throws<WorldFormatException>(() => WorldStore.Load(_folder)).Message);
    }

    [Fact]
    public void Worlds_from_before_the_library_get_the_standard_one()
    {
        _t.Build(Vector3.Zero, new(50, 0, 0));
        WorldStore.Save(_t.World, _folder);
        File.Delete(Path.Combine(_folder, "library.json"));
        foreach (var path in Directory.GetFiles(_folder, "*.json", SearchOption.AllDirectories))
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"formatVersion\": 4", "\"formatVersion\": 3").Replace("\"surface\": \"asphalt\"", "\"surface\": \"dirt\""));

        var loaded = WorldStore.Load(_folder);
        Assert.Empty(loaded.Warnings);
        Assert.True(loaded.World.Info.Library.SameAs(Library.Standard));
        // Dirt roads had no lines, but nothing in the file said so.
        var road = Assert.Single(loaded.World.All<Road>());
        Assert.Equal(("dirt", false), (road.Surface, road.Lines));
    }

    [Fact]
    public void Objects_follow_their_type_except_for_what_was_changed_on_them()
    {
        var (plain, tall) = (_t.Place("prop.generic", Vector3.Zero), _t.Place("prop.generic", new(10, 0, 0)));
        _t.Do(e => e.Put(tall with { Size = new(1, 9, 1) }));
        var old = Library.Standard.FindObject("prop.generic")!;
        var now = old with { Size = new(3), Color = "#123456", Properties = old.Properties.Add("new", new BoolValue(true)) };
        var library = Library.Standard with { Objects = Library.Standard.Objects.Replace(old, now) };
        _t.Do(e => e.ChangeLibrary(library));

        plain = _t.World.Get<WorldObject>(plain.Id);
        tall = _t.World.Get<WorldObject>(tall.Id);
        Assert.Equal((new Vector3(3), "#123456"), (plain.Size, plain.Color));
        Assert.Equal((new Vector3(1, 9, 1), "#123456"), (tall.Size, tall.Color));
        Assert.Contains("new", tall.Properties.Keys);

        _t.History.Undo();
        Assert.Same(Library.Standard, _t.World.Info.Library);
        Assert.Equal(old.Size, _t.World.Get<WorldObject>(plain.Id).Size);
    }

    [Fact]
    public void Deleting_a_type_deletes_its_objects_and_undo_brings_both_back()
    {
        var (box, tree) = (_t.Place("prop.generic", Vector3.Zero), _t.Place(Library.Standard.Objects.First(o => o.Shape == ObjectShape.Tree).Key, new(5, 0, 0)));
        _t.Do(e => e.ChangeLibrary(Library.Standard with { Objects = Library.Standard.Objects.RemoveAll(o => o.Key == "prop.generic") }));
        Assert.Equal([tree.Id], _t.World.All<WorldObject>().Select(o => o.Id));
        _t.History.Undo();
        Assert.Contains(box.Id, _t.World.All<WorldObject>().Select(o => o.Id));
    }

    [Theory]
    [InlineData(false, "Barn", "barn.glb")]
    [InlineData(true, "Other barn", "barn-2.glb")]
    public void Merging_keeps_both_models_apart_when_their_files_have_the_same_name(bool replace, string name, string model)
    {
        var other = WithBarn("Wood", Barn with { Name = "Other barn" });
        var shed = Barn with { Key = "farm.shed" };
        other = other with { Objects = other.Objects.Add(shed) };
        var merged = WithBarn().Merge(other, replace);

        Assert.Equal((name, model), (merged.FindObject("farm.barn")!.Name, merged.FindObject("farm.barn")!.Model));
        Assert.True(merged.Models[merged.FindObject("farm.shed")!.Model!].SameAs(other.Models["barn.glb"]));
        Assert.Equal(replace ? 1 : 2, merged.Models.Count);
        Assert.Equal(Library.Standard.Surfaces.Length, merged.Surfaces.Length);
    }

    [Fact]
    public void Models_are_measured_with_all_their_nodes()
    {
        var model = new Model(TestModel.Box());
        Assert.Equal((new Vector3(10, 0, 0), new Vector3(2, 4, 6)), (model.Min, model.Size));
        Assert.Equal(new Vector3(6, 4, 2), model.SizeFor(90));
        Assert.All(model.Vertices, v => Assert.True(v.Position is { X: 0.5f or -0.5f, Y: 0 or 1, Z: 0.5f or -0.5f }));
        // Every triangle faces outwards, also when a mirrored node turns them around.
        foreach (var m in new[] { model, new Model(TestModel.Box(node: "\"scale\":[-2,2,2]")) })
            for (var i = 0; i < m.Indices.Count; i += 3)
            {
                Vector3 a = At(i), b = At(i + 1), c = At(i + 2), outwards = (a + b + c) / 3 - new Vector3(0, 0.5f, 0);
                Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), outwards) > 0);
                Assert.True(Vector3.Dot(m.Vertices[(int)m.Indices[i]].Normal, outwards) > 0);
                Vector3 At(int index) => m.Vertices[(int)m.Indices[index]].Position;
            }
    }

    [Fact]
    public void Files_that_cannot_be_used_are_explained()
    {
        Assert.Contains("not a .glb", Assert.Throws<ModelException>(() => new Model("Hello, I am a text file"u8.ToArray())).Message);
        Assert.Contains("compress", Assert.Throws<ModelException>(() => new Model(TestModel.Box(extra: ",\"extensionsRequired\":[\"KHR_draco_mesh_compression\"]"))).Message);
        Assert.Contains("other files", Assert.Throws<ModelException>(() => new Model(TestModel.Box(extra: ",\"images\":[{\"uri\":\"wall.png\"}]"))).Message);
        var good = TestModel.Box();
        // Wherever the file breaks off or a byte is wrong, there is an explanation and no crash.
        for (var length = 0; length < good.Length; length += 7) Assert.Throws<ModelException>(() => new Model(good[..length]));
        for (var i = 0; i < good.Length; i++)
        {
            var bad = (byte[])good.Clone();
            bad[i] ^= 0x15;
            try { _ = new Model(bad); }
            catch (ModelException) { }
        }
    }

    [Fact]
    public void Exported_objects_contain_their_model_once_and_at_the_right_place()
    {
        // Stretched to twice its width, and turned.
        var turned = Barn with { ModelTurn = 90, Size = new(6, 4, 4) };
        _t.Do(e => e.ChangeLibrary(WithBarn("Pavement", turned)));
        _t.Do(e =>
        {
            e.Put(turned.Create(new(100, 0, 50)));
            e.Put(turned.Create(new(-100, 0, 50), 90));
        });
        using var stream = new MemoryStream();
        WorldExporter.Export(_t.World, stream);
        var source = new GlbReader(stream.ToArray());

        Assert.Single(source.List("meshes"), m => m!["name"] is null);
        var names = source.List("materials").Select(m => (string)m!["name"]!).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());

        var boxes = source.PlacedMeshes().Where(p => p.Mesh["name"] is null).Select(p =>
        {
            var points = source.Numbers((int)p.Mesh["primitives"]![0]!["attributes"]!["POSITION"]!, 3).Chunk(3).Select(c => Vector3.Transform(new(c[0], c[1], c[2]), p.Transform)).ToList();
            return (Min: points.Aggregate(Vector3.Min), Max: points.Aggregate(Vector3.Max));
        }).OrderBy(b => b.Min.X).ToList();
        AssertBox(new(-102, 0, 47), new(-98, 4, 53), boxes[0]);
        AssertBox(new(97, 0, 48), new(103, 4, 52), boxes[1]);

        static void AssertBox(Vector3 min, Vector3 max, (Vector3 Min, Vector3 Max) box) =>
            Assert.True(Vector3.Distance(min, box.Min) < 0.01f && Vector3.Distance(max, box.Max) < 0.01f, $"{box}");
    }

    [Fact]
    public void Own_liquids_and_surfaces_reach_the_export()
    {
        var library = Library.Standard with
        {
            Surfaces = [.. Library.Standard.Surfaces, new SurfaceType { Key = "lava", Name = "Lava", Color = "#ff3300", Liquid = true }, new SurfaceType { Key = "snow", Name = "Snow", Color = "#ffffff" }]
        };
        _t.Do(e => e.ChangeLibrary(library));
        _t.Do(e =>
        {
            e.Info = e.Info with { BaseSurface = "lava" };
            e.Raise(new(200, 0), 60, 10);
            e.Put(new Area { Id = "area_a", Surface = "snow", Points = [new(-50, -50), new(50, -50), new(50, 50), new(-50, 50)] });
        });
        using var stream = new MemoryStream();
        WorldExporter.Export(_t.World, stream);
        var names = new GlbReader(stream.ToArray()).List("materials").Select(m => (string)m!["name"]!).ToList();
        Assert.Contains("Lava", names);
        Assert.Contains("Lava bed", names);
        Assert.Contains("Snow", names);
    }
}
