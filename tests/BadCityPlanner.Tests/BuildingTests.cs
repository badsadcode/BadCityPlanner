using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Tests;

public sealed class BuildingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private static readonly BuildingBlock Plain = new() { Size = new(12, 8), Floors = 2, FloorHeight = 3, RoofHeight = 0, Windows = WindowStyle.None };

    private static BuildingDesign Design(params BuildingBlock[] blocks) => new() { Blocks = [.. blocks] };

    private static List<(string Paint, Vector3 A, Vector3 B, Vector3 C)> Build(BuildingDesign design) =>
        [.. new BuildingMesh(design).Triangles.SelectMany(p => p.Value.Chunk(3).Select(t => (p.Key.Name, t[0], t[1], t[2])))];

    private static Vector3 Normal((string Paint, Vector3 A, Vector3 B, Vector3 C) t) => Vector3.Normalize(Vector3.Cross(t.B - t.A, t.C - t.A));

    [Fact]
    public void Everything_faces_outwards()
    {
        foreach (var turn in new[] { 0f, 30 })
        {
            var box = Build(Design(Plain with { Turn = turn }));
            Assert.All(box, t => Assert.True(Vector3.Dot(Normal(t), (t.A + t.B + t.C) / 3 - new Vector3(0, 3, 0)) > 0));
            var round = Build(Design(Plain with { Turn = turn, Shape = BlockShape.Round, Roof = RoofShape.Dome, RoofHeight = 4 }));
            Assert.All(round, t => Assert.True(Vector3.Dot(Normal(t), (t.A + t.B + t.C) / 3 - new Vector3(0, 3, 0)) > 0));
        }
    }

    [Fact]
    public void The_front_is_north_and_right_is_west()
    {
        var doors = Build(Design(Plain with { Doors = BlockSides.Front })).Where(t => t.Paint == "Door").ToList();
        Assert.NotEmpty(doors);
        Assert.All(doors, t => Assert.True(t.A.Z < -3.5f && Normal(t).Z < -0.9f));
        // Someone in front of the building sees the wing on their right.
        var wing = Build(Design(Plain with { WallColor = "#111111" }, Plain with { Position = new(10, 0), Size = new(6, 6), Doors = BlockSides.Right }));
        Assert.All(wing.Where(t => t.Paint == "Door"), t => Assert.True(t.A.X < -8 && Normal(t).X < -0.9f));
    }

    [Fact]
    public void The_size_is_that_of_walls_and_roofs()
    {
        Assert.Equal(new Vector3(12, 6, 8), Design(Plain).Size);
        var tower = Plain with { Position = new(20, 0), Size = new(8, 4), Turn = 90, Bottom = 6, Floors = 3, RoofHeight = 2, Overhang = 1, Mast = 9 };
        var design = Design(Plain, tower);
        Assert.Equal(new Vector3(28, 17, 8), design.Size);
        // The middle of everything is on the position of the object.
        var walls = Build(design).Where(t => t.Paint == "Wall").SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
        Assert.Equal((-14, 14), (walls.Min(p => p.X), walls.Max(p => p.X)), (a, b) => Math.Abs(a.Item1 - b.Item1) < 0.01f && Math.Abs(a.Item2 - b.Item2) < 0.01f);
    }

    [Fact]
    public void Windows_do_not_end_up_inside_other_blocks()
    {
        var main = Plain with { Windows = WindowStyle.Normal };
        // The wing covers the middle of the back wall.
        var wing = main with { Size = new(6, 8), Position = new(0, 7) };
        var design = Design(main, wing);
        foreach (var t in Build(design).Where(t => t.Paint == "Glass"))
        {
            var middle = (t.A + t.B + t.C) / 3 + Normal(t) * 0.5f;
            var spot = new Vector2(-middle.X, middle.Z) + design.Middle;
            Assert.DoesNotContain(design.Blocks, b => b.Contains(spot));
        }
    }

    [Fact]
    public void Walls_in_the_same_place_are_built_once()
    {
        // Two halves that overlap, with their fronts in line.
        var design = Design(Plain with { Size = new(12, 8) }, Plain with { Size = new(12, 8), Position = new(6, 0) });
        var front = Build(design).Where(t => t.Paint == "Wall" && Normal(t).Z < -0.9f).ToList();
        for (var x = -8.9f; x < 9; x += 0.37f)
            Assert.Single(front, t => Covers(t, new(x, 1.234f)));

        static bool Covers((string, Vector3 A, Vector3 B, Vector3 C) t, Vector2 p)
        {
            float a = Side(t.A, t.B), b = Side(t.B, t.C), c = Side(t.C, t.A);
            return a > 0 && b > 0 && c > 0 || a < 0 && b < 0 && c < 0;
            float Side(Vector3 u, Vector3 v) => (v.X - u.X) * (p.Y - u.Y) - (v.Y - u.Y) * (p.X - u.X);
        }
    }

    [Fact]
    public void All_kinds_of_buildings_can_be_built()
    {
        foreach (var shape in Enum.GetValues<BlockShape>())
            foreach (var roof in Enum.GetValues<RoofShape>())
                foreach (var ground in Enum.GetValues<GroundFloor>())
                    foreach (var windows in Enum.GetValues<WindowStyle>())
                    {
                        var block = new BuildingBlock
                        {
                            Shape = shape, Roof = roof, RoofHeight = 3, GroundFloor = ground, Windows = windows, Doors = BlockSides.All, Balconies = BlockSides.All,
                            Awnings = BlockSides.All, Ledges = true, Chimney = 1, Mast = 3, Equipment = true, Overhang = 0.4f
                        };
                        Check(Design(block, block with { Bottom = 7, Turn = 20, Floors = 0, Overhang = 0 }));
                    }
        for (var i = 0; i < 100; i++)
        {
            var (design, _) = StandardBuildings.Surprise(new Random(i));
            Assert.Null(design.FindProblem());
            Check(design);
        }

        static void Check(BuildingDesign design)
        {
            var size = design.Size;
            Assert.All(Build(design), t => Assert.All(new[] { t.A, t.B, t.C }, p =>
                Assert.True(float.IsFinite(p.X + p.Y + p.Z) && p.Y >= -0.01f && Math.Abs(p.X) < size.X / 2 + 2 && Math.Abs(p.Z) < size.Z / 2 + 2, $"{p} in {size}")));
        }
    }

    [Fact]
    public void Designs_are_saved_with_the_library()
    {
        LibraryStore.Save(Library.Standard, _folder);
        var loaded = LibraryStore.Load(_folder);
        Assert.True(Library.Standard.SameAs(loaded));
        Assert.Equal(Library.Standard.FindObject("building.tower")!.Building, loaded.FindObject("building.tower")!.Building);

        var path = Path.Combine(_folder, "library.json");
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text[..text.IndexOf("\"windowSpacing\"", StringComparison.Ordinal)] + "\"windowSpacing\": 0" + text[text.IndexOf(',', text.IndexOf("\"windowSpacing\"", StringComparison.Ordinal))..]);
        Assert.Contains("windowSpacing", Assert.Throws<WorldFormatException>(() => LibraryStore.Load(_folder)).Message);
    }

    [Fact]
    public void Saving_changes_all_buildings_or_makes_a_new_type()
    {
        var session = new EditorSession();
        var house = Library.Standard.FindObject("building.house")!;
        var (a, b) = (house.Create(Vector3.Zero), house.Create(new(30, 0, 0)) with { Color = "#123456" });
        session.Edit("Place", e => { e.Put(a); e.Put(b); });
        session.Select(b.Id);
        Assert.Equal(b, session.DesignableObject);

        var model = new BuildingViewModel(new(house, 2, true, []), null!);
        model.ChangeBlock(x => x with { Floors = 3 });
        model.SaveAsNewCommand.Execute(null);
        session.SaveBuilding(model.Result!.Type, model.Result.AsNew, b.Id);
        var changed = session.World.Get<WorldObject>(b.Id);
        Assert.Equal(("buildings.house-2", "#123456", 13.8f), (changed.Type, changed.Color, changed.Size.Y));
        Assert.Equal(a, session.World.Get<WorldObject>(a.Id));

        model = new BuildingViewModel(new(house, 1, true, []), null!);
        model.ChangeBlock(x => x with { Size = new(20, 12) });
        model.SaveCommand.Execute(null);
        session.SaveBuilding(model.Result!.Type, model.Result.AsNew, a.Id);
        Assert.Equal(20, session.World.Get<WorldObject>(a.Id).Size.X);
        session.History.Undo();
        session.History.Undo();
        Assert.Equal([a, b], new[] { a.Id, b.Id }.Select(session.World.Get<WorldObject>));
    }

    [Fact]
    public void The_designer_undoes_a_drag_at_once()
    {
        var model = new BuildingViewModel(new(Library.Standard.FindObject("building.house")!, 0, true, []), null!);
        var before = model.Design;
        var drag = new object();
        for (var i = 1; i < 5; i++) model.ChangeBlock(b => b with { Position = new(i, 0) }, drag);
        model.AddOnTopCommand.Execute(null);
        Assert.Equal((2, 1), (model.Design.Blocks.Length, model.SelectedIndex));
        Assert.Equal(before.Blocks[0].WallTop, model.Block.Bottom);
        model.UndoCommand.Execute(null);
        Assert.Equal(4, model.Block.Position.X);
        model.UndoCommand.Execute(null);
        Assert.Equal(before, model.Design);
        Assert.False(model.HasChanges);
        model.RedoCommand.Execute(null);
        Assert.Equal(4, model.Block.Position.X);
    }
}
