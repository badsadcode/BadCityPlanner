using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor;

namespace BadCityPlanner.Tests;

public sealed class GroupTests : IDisposable
{
    private readonly TestWorld _t = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private Group Everything() => _t.World.ToGroup(_t.World.Entities.Select(e => e.Id).ToList(), "farm", "Farm");

    private List<Entity> Place(Group group, Vector2 at, float rotation = 0, bool level = false)
    {
        List<string> ids = [];
        _t.Do(e => ids = e.PlaceGroup(group, at, rotation, level));
        return [.. ids.Select(_t.World.Get<Entity>)];
    }

    [Fact]
    public void A_group_comes_back_the_same_somewhere_else()
    {
        var barn = _t.Place("building.warehouse", new(103, 0, 48));
        var house = _t.Place("building.house", new(130, 0, 52));
        _t.Do(e =>
        {
            e.Put(e.Get<WorldObject>(barn.Id) with { Name = "Barn", Rotation = 30, Color = "#ff0000", Properties = barn.Properties.SetItem("owner", new ReferenceValue(house.Id)) });
            e.Put(new Area { Id = "area_yard", Surface = "sand", Layer = 4, Points = [new(90, 40), new(140, 40), new(140, 60), new(90, 60)] });
            e.Put(new Area { Id = "area_pond", Surface = "water", Layer = 6, Points = [new(92, 55), new(96, 55), new(96, 59)] });
        });
        var group = Everything();
        Assert.Equal("2 objects, 2 areas", group.Describe());

        var placed = Place(group, new(-300, 500));
        Assert.Equal(4, placed.Count);
        var newBarn = placed.OfType<WorldObject>().Single(o => o.Name == "Barn");
        var newHouse = placed.OfType<WorldObject>().Single(o => o != newBarn);
        Assert.Equal(house.Position - barn.Position, newHouse.Position - newBarn.Position);
        Assert.Equal((30, "#ff0000"), (newBarn.Rotation, newBarn.Color));
        Assert.Equal(new ReferenceValue(newHouse.Id), newBarn.Properties["owner"]);
        // Above everything that is there, in the same order.
        Assert.Equal([7, 9], placed.OfType<Area>().Select(a => a.Layer).Order());
        Assert.Equal(8, _t.World.Entities.Count);
        _t.History.Undo();
        Assert.Equal(4, _t.World.Entities.Count);
    }

    [Fact]
    public void Turning_turns_everything_together()
    {
        _t.Place("building.house", new(10, 0, 0));
        _t.Place("nature.tree", new(-10, 0, 0));
        _t.Do(e => e.Put(new Road
        {
            Id = "road_x", StartNode = Node(e, new(-20, 0, 10)), EndNode = Node(e, new(20, 0, 10)), StartHandle = new(10, 0, 10), EndHandle = new(-10, 0, 10)
        }));
        var group = Everything();
        var road = group.Roads.Single();
        var middle = RoadCurve.Of(road, group.RoadNodes[0].Position, group.RoadNodes[1].Position).Point(0.5f);

        var placed = Place(group, new(200, 200), 90);
        var turn = Matrix4x4.CreateRotationY(MathF.PI / 2);
        var house = placed.OfType<WorldObject>().Single(o => o.Type == "building.house");
        Assert.Equal(90, house.Rotation);
        var original = group.Objects.Single(o => o.Type == "building.house");
        Assert.True(Vector3.Distance(new Vector3(200, 0, 200) + Vector3.Transform(original.Position, turn), house.Position) < 0.01f);
        var curve = _t.World.CurveOf(placed.OfType<Road>().Single());
        Assert.True(Vector3.Distance(new Vector3(200, 0, 200) + Vector3.Transform(middle, turn), curve.Point(0.5f)) < 0.01f);
    }

    private static string Node(WorldEdit edit, Vector3 at) => edit.NodeAt(at, 0.1f);

    [Fact]
    public void Roads_join_what_is_there()
    {
        // A cul-de-sac with a cross street.
        _t.Build(new(0, 0, 0), new(0, 0, 60));
        _t.Build(new(-30, 0, 40), new(30, 0, 40));
        var group = Everything();
        Assert.Equal(4, group.Roads.Length);
        _t.Do(e => e.Delete(_t.World.All<Road>().Select(r => r.Id)));
        Assert.Empty(_t.World.Entities);

        _t.Build(new(-200, 0, 0), new(200, 0, 0));
        // The loose end is 2 m short of the road.
        Place(group, new(100, 32));
        var joint = _t.World.All<RoadNode>().Single(n => Vector3.Distance(n.Position, new(100, 0, 0)) < 0.1f);
        Assert.Equal(3, _t.World.All<Road>().Count(r => r.StartNode == joint.Id || r.EndNode == joint.Id));
        Assert.Equal(2 + 4, _t.World.All<Road>().Count());

        // Now right across it: a junction in the middle of the group's road.
        Place(group, new(-100, 10));
        Assert.Contains(_t.World.All<RoadNode>(), n => Vector3.Distance(n.Position, new(-100, 0, 0)) < 0.1f
            && _t.World.All<Road>().Count(r => r.StartNode == n.Id || r.EndNode == n.Id) == 4);
        // Twice in the same place doubles no straight roads.
        var count = _t.World.All<Road>().Count();
        Place(group, new(-100, 10));
        Assert.Equal(count, _t.World.All<Road>().Count());
    }

    [Fact]
    public void Blocks_side_by_side_share_the_road_between_them()
    {
        Vector3[] corners = [new(0, 0, 0), new(80, 0, 0), new(80, 0, 60), new(0, 0, 60)];
        for (var i = 0; i < 4; i++) _t.Build(corners[i], corners[(i + 1) % 4]);
        // One side has a junction halfway, which the block next to it does not have there.
        _t.Build(new(80, 0, 30), new(40, 0, 30));
        var group = Everything();
        Assert.Equal(6, group.Roads.Length);
        Place(group, new(120, 30));
        // The new block brings its own six, but the left one is there already in two parts.
        Assert.Equal(6 + 5, _t.World.All<Road>().Count());
        Assert.Equal(6 + 4, _t.World.All<RoadNode>().Count());
        Place(group, new(40, 90), 180);
        Assert.Equal(11 + 5, _t.World.All<Road>().Count());
    }

    [Fact]
    public void Heights_follow_the_ground_and_bridges_keep_their_shape()
    {
        // On a slope, so that heights are not zero by chance.
        _t.Do(e => e.Raise(new(60, 0), 200, 20));
        string bridge = "";
        _t.Do(e =>
        {
            var ground = e.Ground;
            var style = TestWorld.Street with { Structure = RoadStructure.Bridge, Arch = 5 };
            var top = e.NodeAt(new(60, 0, 0), 1, ground.Height(new Vector2(60, 0)) + 12);
            bridge = e.Connect(e.NodeAt(new(0, 0, 0), 1), top, style).Single();
        });
        var middle = _t.World.CurveOf(_t.World.Get<Road>(bridge)).Point(0.5f);
        var lamp = _t.Place("prop.streetlight", middle);
        var tree = _t.Place("nature.tree", _t.World.Ground.Drop(new Vector2(20, 30)));
        var group = _t.World.ToGroup([bridge, lamp.Id, tree.Id], "b", "B");

        _t.Do(e => e.Raise(new(1000, 0), 150, 30));
        foreach (var at in new Vector2[] { new(-600, 0), new(1000, 60) })
        {
            var placed = Place(group, at);
            var road = placed.OfType<Road>().Single();
            var curve = _t.World.CurveOf(road);
            Assert.Equal(_t.World.Ground.Height(curve.P0), curve.P0.Y, 0.01f);
            Assert.True(curve.P3.Y > _t.World.Ground.Height(at) + 5);
            var newLamp = placed.OfType<WorldObject>().Single(o => o.Type == lamp.Type);
            Assert.Equal(curve.Closest(newLamp.Position).Point.Y, newLamp.Position.Y, 0.05f);
            var newTree = placed.OfType<WorldObject>().Single(o => o.Type == tree.Type);
            Assert.Equal(_t.World.Ground.Height(newTree.Position), newTree.Position.Y, 0.01f);
        }

        // Without the bridge, the lamp stands on the ground.
        Assert.Equal(0, _t.World.ToGroup([lamp.Id, tree.Id], "c", "C").Objects.Single(o => o.Type == lamp.Type).Position.Y);
    }

    [Fact]
    public void Buildings_in_a_group_get_level_ground()
    {
        _t.Place("building.house", new(0, 0, 0));
        _t.Place("building.house", new(40, 0, 0));
        var group = Everything();
        _t.Do(e => e.Raise(new(500, 500), 80, 20));
        foreach (var house in Place(group, new(520, 520), 20, level: true).OfType<WorldObject>())
            Assert.All(Footprint.Of(house).Corners(), c => Assert.Equal(house.Position.Y, _t.World.Ground.Height(c), 0.1f));
    }

    [Fact]
    public void Groups_are_saved_with_the_library_and_can_be_merged()
    {
        _t.Do(e => e.Raise(new(7, 3), 50, 3.7f));
        _t.Place("building.house", new(1.23456f, 0.1f, 2.34567f));
        _t.Build(new(-20, 0, 20), new(20, 0, 20));
        _t.Do(e => e.Put(new Area { Id = "area_a", Surface = "sand", Points = [new(0, 0), new(9, 0), new(9, 9)] }));
        var library = Library.Standard with { Groups = [Everything()] };
        LibraryStore.Save(library, _folder);
        var loaded = LibraryStore.Load(_folder);
        Assert.True(library.SameAs(loaded));
        Assert.False(library.SameAs(library with { Groups = [library.Groups[0] with { Name = "Other" }] }));
        Assert.Single(Library.Standard.Merge(loaded, replace: false).Groups);

        var path = Path.Combine(_folder, "library.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace($"\"startNode\": \"{library.Groups[0].Roads[0].StartNode}\"", "\"startNode\": \"node_gone\""));
        Assert.Contains("group 'farm'", Assert.Throws<WorldFormatException>(() => LibraryStore.Load(_folder)).Message);
    }

    [Fact]
    public void Older_libraries_have_no_groups()
    {
        LibraryStore.Save(Library.Standard, _folder);
        var path = Path.Combine(_folder, "library.json");
        var text = File.ReadAllText(path).Replace("\"formatVersion\": 6", "\"formatVersion\": 4");
        File.WriteAllText(path, text[..text.LastIndexOf(",\n  \"groups\"", StringComparison.Ordinal)] + "\n}\n");
        Assert.True(Library.Standard.SameAs(LibraryStore.Load(_folder)));
    }

    [Fact]
    public void Groups_follow_their_types()
    {
        _t.Place("nature.tree", new(0, 0, 0));
        _t.Place("nature.rock", new(5, 0, 0));
        var tree = Library.Standard.FindObject("nature.tree")!;
        var library = Library.Standard with { Groups = [Everything(), _t.World.ToGroup([_t.World.All<WorldObject>().First(o => o.Type == tree.Key).Id], "trees", "Trees")] };
        _t.Do(e => e.ChangeLibrary(library));
        _t.Do(e => e.ChangeLibrary(library with { Objects = library.Objects.Replace(tree, tree with { Color = "#123456" }) }));
        Assert.Equal("#123456", _t.World.Info.Library.Groups[1].Objects.Single().Color);
        // A group that has nothing left is gone too.
        _t.Do(e => e.ChangeLibrary(e.Info.Library with { Objects = e.Info.Library.Objects.RemoveAll(t => t.Key == tree.Key) }));
        Assert.Equal("nature.rock", Assert.Single(_t.World.Info.Library.Groups).Objects.Single().Type);
    }

    [Fact]
    public void Saving_a_selection_gets_it_ready_to_place()
    {
        var session = new EditorSession();
        var (a, b) = (Library.Standard.Objects[0].Create(new(0, 0, 0)), Library.Standard.Objects[0].Create(new(30, 0, 0)));
        session.Edit("Place", e => { e.Put(a); e.Put(b); });
        session.Select(a.Id);
        Assert.False(session.CanMakeGroup);
        session.Select(a.Id, b.Id);
        Assert.True(session.CanMakeGroup);
        session.SaveGroup("Mały blok");
        Assert.Equal((Tool.Place, "maly-blok"), (session.Tool, session.PlaceGroup?.Key));

        session.Select(a.Id, b.Id);
        session.SaveGroup("Mały blok");
        Assert.Equal(["maly-blok", "maly-blok-2"], session.Library.Groups.Select(g => g.Key));
        session.Select(a.Id, b.Id);
        session.SaveGroup("Mały blok", "maly-blok");
        Assert.Equal(2, session.Library.Groups.Length);
        session.History.Undo();
        session.History.Undo();
        session.History.Undo();
        Assert.Null(session.PlaceGroup);
    }
}
