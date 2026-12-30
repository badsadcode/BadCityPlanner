using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Editor;

namespace BadCityPlanner.Tests;

public class FillTests
{
    private static readonly ObjectType House = Library.Standard.FindObject("building.house")!, Tree = Library.Standard.FindObject("nature.tree")!,
        Rock = Library.Standard.FindObject("nature.rock")!;
    private static readonly Vector2[] Square = [new(-100, -100), new(100, -100), new(100, 100), new(-100, 100)];
    // An L, so that there is a corner to stay out of.
    private static readonly Vector2[] Corner = [new(-100, -100), new(100, -100), new(100, 0), new(0, 0), new(0, 100), new(-100, 100)];

    private readonly TestWorld _t = new();

    private List<WorldObject> Fill(Vector2[] outline, FillSettings settings, bool level = false)
    {
        var before = _t.World.All<WorldObject>().Select(o => o.Id).ToHashSet();
        FillResult result = default;
        _t.Do(e => result = e.Fill(outline, settings, level));
        var added = _t.World.All<WorldObject>().Where(o => !before.Contains(o.Id)).ToList();
        Assert.Equal(added.Count, result.Count);
        return added;
    }

    private static void AssertApart(IReadOnlyList<WorldObject> objects, float gap)
    {
        for (var i = 0; i < objects.Count; i++)
            for (var k = 0; k < i; k++)
                Assert.False(Footprint.Of(objects[i]).IsCloserThan(gap, Footprint.Of(objects[k])));
    }

    [Theory]
    [InlineData(FillPattern.Scattered, true)]
    [InlineData(FillPattern.Scattered, false)]
    [InlineData(FillPattern.Rows, false)]
    [InlineData(FillPattern.AlongRoads, false)]
    public void Everything_stays_inside_and_clear_of_everything_else(FillPattern pattern, bool turn)
    {
        _t.Build(new(-90, 0, -50), new(90, 0, -50));
        _t.Build(new(-50, 0, -90), new(-50, 0, 90));
        var tower = _t.Place("building.warehouse", new(40, 0, -25));
        _t.Do(e => e.Put(new Area { Id = "area_pond", Surface = "water", Layer = 1, Points = [new(-90, 20), new(-70, 20), new(-70, 60), new(-90, 60)] }));
        var objects = Fill(Corner, new([(House, 1), (Tree, 2)]) { Pattern = pattern, RandomTurn = turn, Spacing = 3, SizeVariation = 0.2f });

        Assert.True(objects.Count > 20, $"Only {objects.Count}");
        AssertApart(objects, 3);
        var roads = _t.World.All<Road>().Select(r => (Curve: _t.World.CurveOf(r), Half: r.GetWidth() / 2 + r.SidewalkWidth)).ToList();
        foreach (var obj in objects)
        {
            var shape = Footprint.Of(obj);
            Assert.False(shape.IsCloserThan(0, Footprint.Of(tower)));
            foreach (var p in shape.Corners().Append(shape.Center))
            {
                Assert.True(Polygon.Contains(Corner, p));
                Assert.False(p is { X: > -90 and < -70, Y: > 20 and < 60 });
                Assert.All(roads, r => Assert.True(r.Curve.Closest(p.Lift()).Distance > r.Half - 0.01f));
            }
        }
    }

    [Fact]
    public void Objects_along_a_road_face_it_at_the_right_distance()
    {
        _t.Build(new(-80, 0, 0), new(80, 0, 0));
        var objects = Fill(Square, new([(House, 1)]) { Pattern = FillPattern.AlongRoads, Setback = 5, Spacing = 4 });
        Assert.Contains(objects, o => o.Position.Z > 0);
        Assert.Contains(objects, o => o.Position.Z < 0);
        var road = _t.World.All<Road>().Single();
        var expected = road.GetWidth() / 2 + road.SidewalkWidth + 5 + House.Size.Z / 2;
        foreach (var obj in objects)
        {
            Assert.Equal(expected, Math.Abs(obj.Position.Z), 0.01f);
            var front = Vector3.Transform(-Vector3.UnitZ, Matrix4x4.CreateRotationY(float.DegreesToRadians(obj.Rotation)));
            Assert.True(front.Z * obj.Position.Z < 0, "It turns its back on the road");
        }
        // Nothing but gaps of the asked size: 160 m has room for this many on each side.
        Assert.Equal(2 * (int)((160 + 4) / (House.Size.X + 4)), objects.Count);
    }

    [Fact]
    public void Rows_are_straight_and_follow_the_longest_side()
    {
        var turn = Matrix3x2.CreateRotation(0.5f);
        var field = new Vector2[] { new(-60, -20), new(60, -20), new(60, 20), new(-60, 20) }.Select(p => Vector2.Transform(p, turn)).ToArray();
        var objects = Fill(field, new([(Rock, 1)]) { Pattern = FillPattern.Rows, Spacing = 5 });
        Matrix3x2.Invert(turn, out var back);
        var rows = objects.Select(o => Vector2.Transform(o.Position.Flat(), back)).GroupBy(p => MathF.Round(p.Y, 1)).ToList();
        Assert.Equal((int)(45 / (Rock.Size.Z + 5)), rows.Count);
        Assert.All(rows, r => Assert.Equal((int)(125 / (Rock.Size.X + 5)), r.Count()));
        AssertApart(objects, 4.9f);
    }

    [Fact]
    public void The_seed_decides_and_the_mix_is_respected()
    {
        var settings = new FillSettings([(Tree, 3), (Rock, 1)]) { Seed = 7, Spacing = 4 };
        var first = Fill(Square, settings);
        _t.History.Undo();
        Assert.Empty(_t.World.All<WorldObject>());
        var again = Fill(Square, settings);
        _t.History.Undo();
        var other = Fill(Square, settings with { Seed = 8 });

        Assert.Equal(Places(first), Places(again));
        Assert.NotEqual(Places(first), Places(other));
        var share = first.Count(o => o.Type == Tree.Key) / (float)first.Count;
        Assert.InRange(share, 0.65f, 0.85f);

        static List<(string, Vector3)> Places(IEnumerable<WorldObject> objects) => [.. objects.Select(o => (o.Type, o.Position)).OrderBy(o => o.Position.X).ThenBy(o => o.Position.Z)];
    }

    [Fact]
    public void Islands_get_filled_but_the_sea_does_not()
    {
        _t.Do(e => e.Info = e.Info with { BaseSurface = "water" });
        Assert.Empty(Fill(Square, new([(Tree, 1)])));
        Assert.NotEmpty(Fill(Square, new([(Tree, 1)]) { KeepClear = false }));
        _t.History.Undo();
        _t.Do(e => e.Put(new Area { Id = "area_island", Surface = "sand", Points = [new(-50, -50), new(50, -50), new(50, 50), new(-50, 50)] }));
        var objects = Fill(Square, new([(Tree, 1)]));
        Assert.NotEmpty(objects);
        Assert.All(objects, o => Assert.True(Math.Abs(o.Position.X) < 50 && Math.Abs(o.Position.Z) < 50));
    }

    [Fact]
    public void Objects_stand_on_hills_and_houses_get_level_ground()
    {
        _t.Do(e => e.Raise(Vector2.Zero, 90, 20));
        var trees = Fill(Square, new([(Tree, 1)]) { Spacing = 10 });
        Assert.All(trees, o => Assert.Equal(_t.World.Ground.Height(o.Position), o.Position.Y, 0.01f));
        _t.History.Undo();
        var houses = Fill(Square, new([(House, 1)]) { Spacing = 30 }, level: true);
        foreach (var house in houses)
            Assert.All(Footprint.Of(house).Corners(), c => Assert.Equal(house.Position.Y, _t.World.Ground.Height(c), 0.05f));
    }

    [Fact]
    public void Huge_or_degenerate_outlines_end_quickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var huge = Square.Select(p => p * 50).ToArray();
        foreach (var pattern in Enum.GetValues<FillPattern>())
        {
            FillResult result = default;
            _t.Do(e => result = e.Fill(huge, new([(Rock, 1)]) { Pattern = pattern, Spacing = 0 }, true));
            Assert.Equal(pattern != FillPattern.AlongRoads, result.ReachedLimit);
            Assert.InRange(result.Count, 0, FillOperations.Limit);
            _t.History.Undo();
            Fill([Vector2.Zero, Vector2.Zero, Vector2.Zero], new([(Rock, 1)]) { Pattern = pattern });
            Fill([new(0, 0), new(50, 0), new(100, 0)], new([(Rock, 1)]) { Pattern = pattern });
        }
        Assert.Empty(Fill(Square, new([])));
        Assert.True(clock.Elapsed.TotalSeconds < 10, $"It took {clock.Elapsed}");
    }

    [Fact]
    public void Objects_of_varied_size_follow_their_type()
    {
        var obj = _t.Place("nature.tree", Vector3.Zero);
        _t.Do(e => e.Put(obj with { Size = Tree.Size * 1.1f }));
        var now = Tree with { Size = new(4, 5, 3) };
        _t.Do(e => e.ChangeLibrary(Library.Standard with { Objects = Library.Standard.Objects.Replace(Tree, now) }));
        Assert.True(Vector3.Distance(now.Size * 1.1f, _t.World.Get<WorldObject>(obj.Id).Size) < 0.01f);
    }

    [Fact]
    public void A_fill_can_be_adjusted_until_something_else_changes_and_is_one_step_to_undo()
    {
        var session = new EditorSession();
        int Count() => session.World.All<WorldObject>().Count();
        session.SetTool(Tool.Fill);
        session.Fill.Start(Square);
        Assert.True(session.Fill.CanAdjust);
        Assert.False(session.History.CanUndo);

        // Nothing was chosen yet; choosing fills the outline that waits.
        session.Fill.Shares[Tree.Key] = 1;
        session.Fill.Update();
        var loose = Count();
        session.Fill.Change(session.Fill.Settings with { Spacing = 10 });
        Assert.InRange(Count(), 1, loose - 1);
        session.Fill.Shuffle();
        session.History.Undo();
        Assert.Equal((0, false, false), (Count(), session.History.CanUndo, session.Fill.CanAdjust));
        session.History.Redo();
        Assert.True(session.Fill.CanAdjust);

        var kept = Count();
        session.Edit("Place", e => e.Put(Tree.Create(new(500, 0, 0))));
        session.Fill.Change(session.Fill.Settings with { Spacing = 1 });
        Assert.Equal(kept + 1, Count());

        session.Open(new World(), null);
        Assert.False(session.Fill.CanAdjust);
    }
}
