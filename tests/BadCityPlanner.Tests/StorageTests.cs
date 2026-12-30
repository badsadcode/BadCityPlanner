using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Samples;
using BadCityPlanner.Core.Storage;

namespace BadCityPlanner.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("badcity-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private Dictionary<string, string> Files(string? folder = null) => Directory
        .GetFiles(folder ?? _folder, "*", SearchOption.AllDirectories)
        .ToDictionary(p => Path.GetRelativePath(folder ?? _folder, p), File.ReadAllText);

    [Fact]
    public void The_sample_world_survives_a_round_trip()
    {
        var world = SampleIsland.Create();
        WorldStore.Save(world, _folder);
        var before = Files();
        var loaded = WorldStore.Load(_folder);

        Assert.Empty(loaded.Warnings);
        Assert.Equal(world.Info, loaded.World.Info with { Library = world.Info.Library });
        Assert.True(loaded.World.Info.Library.SameAs(world.Info.Library));
        Assert.Equal(world.Entities.Select(e => e.Id).Order(), loaded.World.Entities.Select(e => e.Id).Order());
        WorldStore.Save(loaded.World, _folder);
        Assert.Equal(before, Files());
        Assert.True(before.Count(f => f.Key.StartsWith("tiles")) > 1);
        Assert.Contains(before, f => f.Key.StartsWith("terrain"));
    }

    [Fact]
    public void Every_kind_of_property_survives()
    {
        var properties = ImmutableSortedDictionary<string, PropertyValue>.Empty
            .Add("label", new TextValue("Żabka \"24h\"")).Add("height", new NumberValue(12.345678))
            .Add("lit", new BoolValue(true)).Add("neon", new ColorValue("#ff00aa")).Add("owner", new ReferenceValue("obj_b"));
        WorldObject a = new() { Id = "obj_a", Type = "prop.generic", Properties = properties }, b = new() { Id = "obj_b", Type = "mod.unknown" };
        WorldStore.Save(new World(entities: [a, b]), _folder);

        var loaded = WorldStore.Load(_folder);
        Assert.Contains("mod.unknown", Assert.Single(loaded.Warnings));
        Assert.Equal(properties, loaded.World.Get<WorldObject>("obj_a").Properties);
        Assert.Equal("mod.unknown", loaded.World.Get<WorldObject>("obj_b").Type);
        Assert.Contains("Żabka", Files()[Path.Combine("tiles", "tile_0_0.json")]);
    }

    [Fact]
    public void Tiles_that_became_empty_are_deleted_but_other_files_are_left_alone()
    {
        var obj = new WorldObject { Id = "obj_a", Type = "prop.generic", Position = new(-1, 0, 300) };
        WorldStore.Save(new World(entities: [obj]), _folder);
        var tiles = Path.Combine(_folder, "tiles");
        Assert.True(File.Exists(Path.Combine(tiles, "tile_-1_1.json")));
        File.WriteAllText(Path.Combine(tiles, "my notes.json"), "mine");

        WorldStore.Save(new World(entities: [obj with { Position = Vector3.Zero }]), _folder);
        Assert.Equal(["my notes.json", "tile_0_0.json"], Directory.GetFiles(tiles).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("""{"notes":[{"id":"n","txet":"typo"}]}""", "txet")]
    [InlineData("""{"notes":[{"id":"n","position":[1,2]}]}""", "3 numbers")]
    [InlineData("""{"notes":[{"id":"n"},{"id":"n"}]}""", "more than once")]
    [InlineData("""{"notes":[""", "notes.json")]
    public void Mistakes_in_hand_edited_files_are_explained(string notes, string expected)
    {
        WorldStore.Save(new World(), _folder);
        File.WriteAllText(Path.Combine(_folder, "notes.json"), notes);
        Assert.Contains(expected, Assert.Throws<WorldFormatException>(() => WorldStore.Load(_folder)).Message);
    }

    [Fact]
    public void Terrain_is_saved_and_its_file_goes_away_with_it()
    {
        var t = new TestWorld();
        t.Do(e => e.Raise(new(-300, 40), 30, 12.5f));
        WorldStore.Save(t.World, _folder);
        var loaded = WorldStore.Load(_folder).World;
        Assert.Equal(12.5f, loaded.Ground.Height(new Vector2(-300, 40)), 0.001f);
        Assert.NotNull(loaded.Ground.TileAt(-2, 0));

        t.History.Undo();
        WorldStore.Save(t.World, _folder);
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "terrain")));
    }

    [Fact]
    public void Version_1_worlds_still_open()
    {
        File.WriteAllText(Path.Combine(_folder, "world.json"), """{"formatVersion":1,"world":{"name":"Old"}}""");
        Assert.Equal("Old", WorldStore.Load(_folder).World.Info.Name);
    }

    [Fact]
    public void Broken_references_are_warnings()
    {
        WorldStore.Save(new World(entities: [new Note { Id = "note_a", Target = "obj_gone" }]), _folder);
        Assert.Contains("obj_gone", Assert.Single(WorldStore.Load(_folder).Warnings));
    }

    [Fact]
    public void Fingerprint_notices_edits_made_outside_the_editor()
    {
        WorldStore.Save(SampleIsland.Create(), _folder);
        var before = WorldStore.Fingerprint(_folder);
        Assert.Equal(before, WorldStore.Fingerprint(_folder));
        File.AppendAllText(Path.Combine(_folder, "notes.json"), "\n");
        Assert.NotEqual(before, WorldStore.Fingerprint(_folder));
    }

    [Fact]
    public void Newer_formats_and_wrong_folders_are_refused()
    {
        Assert.Throws<WorldFormatException>(() => WorldStore.Load(_folder));
        File.WriteAllText(Path.Combine(_folder, "world.json"), """{"formatVersion":99,"world":{}}""");
        Assert.Contains("99", Assert.Throws<WorldFormatException>(() => WorldStore.Load(_folder)).Message);
    }
}
