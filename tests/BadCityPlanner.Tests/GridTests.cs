using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Editor;

namespace BadCityPlanner.Tests;

public class GridTests
{
    /// <summary>Three blocks of 89 by 59 m plus 11 m of road each way: 300 by 140.</summary>
    private static readonly Vector2[] Rectangle = [new(0, 0), new(300, 0), new(300, 140), new(0, 140)];
    private static readonly GridSettings Settings = new() { BlockWidth = 89, BlockDepth = 59 };

    private readonly TestWorld _t = new();

    private GridResult Grid(Vector2[] outline, GridSettings settings, bool level = false)
    {
        GridResult result = default;
        _t.Do(e => result = e.BuildGrid(outline, TestWorld.Street, settings, level));
        AssertSound();
        return result;
    }

    private List<(Vector2 A, Vector2 B)> Lines() =>
        [.. _t.World.All<Road>().Select(r => (_t.World.Get<RoadNode>(r.StartNode).Position.Flat(), _t.World.Get<RoadNode>(r.EndNode).Position.Flat()))];

    private int Uses(RoadNode node) => _t.World.All<Road>().Count(r => r.StartNode == node.Id || r.EndNode == node.Id);

    /// <summary>No loose nodes, no doubled roads, and no crossings without a junction.</summary>
    private void AssertSound()
    {
        Assert.All(_t.World.All<RoadNode>(), n => Assert.True(Uses(n) > 0));
        var roads = _t.World.All<Road>().ToList();
        Assert.Equal(roads.Count, roads.Select(r => string.CompareOrdinal(r.StartNode, r.EndNode) < 0 ? (r.StartNode, r.EndNode) : (r.EndNode, r.StartNode)).Distinct().Count());
        for (var i = 0; i < roads.Count; i++)
        {
            Vector3 a = _t.World.Get<RoadNode>(roads[i].StartNode).Position, b = _t.World.Get<RoadNode>(roads[i].EndNode).Position;
            for (var k = 0; k < i; k++)
            {
                var other = _t.World.CurveOf(roads[k]);
                // Only straight ones, so that places on the curve are places on the line.
                if (other.Sample().Length == 2 && other.Crossings(a, b).Any(c => c is { CurveT: > 0.02f and < 0.98f, LineT: > 0.02f and < 0.98f }))
                    Assert.Fail($"{a.Flat()} - {b.Flat()} runs over {other.P0.Flat()} - {other.P3.Flat()}");
            }
        }
    }

    [Fact]
    public void A_rectangle_gets_even_blocks_with_junctions()
    {
        var result = Grid(Rectangle, Settings);
        // 4 lines of 2 pieces and 3 lines of 3 pieces.
        Assert.Equal((17, false), (result.Count, result.TooMany));
        Assert.Equal(17, _t.World.All<Road>().Count());
        var nodes = _t.World.All<RoadNode>().Select(n => n.Position.Flat()).OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        Assert.Equal([.. from x in new[] { 0, 100, 200, 300 } from z in new[] { 0, 70, 140 } select new Vector2(x, z)], nodes);
        _t.History.Undo();
        Assert.Empty(_t.World.Entities);
    }

    [Fact]
    public void Without_a_border_there_are_whole_blocks_inside_and_no_dead_ends()
    {
        var result = Grid(Rectangle, Settings with { Border = false });
        Assert.True(result.Count > 0);
        Assert.All(_t.World.All<RoadNode>(), n =>
        {
            Assert.InRange(n.Position.X, 5, 295);
            Assert.InRange(n.Position.Z, 5, 135);
            Assert.True(Uses(n) >= 2);
        });
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(30, 0, true)]
    [InlineData(-17, 1, true)]
    [InlineData(45, 0.5f, false)]
    public void Odd_shapes_and_angles_stay_inside_and_connected(float turn, float variation, bool border)
    {
        Vector2[] outline = [new(-250, -180), new(120, -260), new(300, 40), new(60, 20), new(90, 240), new(-200, 200)];
        for (var seed = 0; seed < 8; seed++)
        {
            var result = Grid(outline, new() { BlockWidth = 60, BlockDepth = 40, Turn = turn, Variation = variation, Border = border, Seed = seed });
            Assert.True(result.Count > 40, $"Only {result.Count}");
            Assert.All(_t.World.All<RoadNode>(), n => Assert.True(Uses(n) >= 2));
            foreach (var (a, b) in Lines())
                Assert.True(Polygon.Contains(outline, (a + b) / 2) || OnOutline((a + b) / 2), $"{a} - {b} is outside");
            _t.History.Undo();
        }

        // Junctions move by up to half a road to merge.
        bool OnOutline(Vector2 p) => Enumerable.Range(0, outline.Length).Any(i =>
        {
            Vector2 a = outline[i], ab = outline[(i + 1) % outline.Length] - a;
            return Vector2.Distance(p, a + ab * Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1)) < 6;
        });
    }

    [Fact]
    public void Existing_roads_are_joined_and_not_doubled()
    {
        // One side of the outline is a road already, with a junction in an odd place, and another road crosses the area.
        _t.Build(new(-50, 0, 0), new(350, 0, 0));
        _t.Build(new(130, 0, 0), new(130, 0, -80));
        var before = _t.World.All<Road>().Count();
        var result = Grid(Rectangle, Settings);
        Assert.Equal(17 - 3, result.Count);
        // The old road was split where the four streets join it, and nowhere else.
        Assert.Equal(before + 4, _t.World.All<Road>().Count() - result.Count);
        foreach (var x in new[] { 0, 100, 200, 300 })
            Assert.Equal(3, Uses(_t.World.All<RoadNode>().Single(n => Vector3.Distance(n.Position, new(x, 0, 0)) < 0.1f)));
    }

    [Fact]
    public void Streets_reach_out_to_roads_just_outside_the_outline()
    {
        _t.Build(new(-50, 0, -15), new(350, 0, -15));
        Grid(Rectangle, Settings with { Border = false });
        Assert.Contains(_t.World.All<RoadNode>(), n => Math.Abs(n.Position.Z + 15) < 0.1f && Uses(n) == 3);
    }

    [Fact]
    public void Water_and_objects_are_avoided()
    {
        _t.Do(e => e.Put(new Area { Id = "area_lake", Surface = "water", Points = [new(210, 80), new(400, 80), new(400, 200), new(210, 200)] }));
        var house = _t.Place("building.house", new(100, 0, 35));
        var result = Grid(Rectangle, Settings);
        Assert.InRange(result.Count, 8, 14);
        foreach (var (a, b) in Lines())
        {
            Assert.False(Footprint.Along(a, b, 5.5f).IsCloserThan(0, Footprint.Of(house)));
            for (var t = 0f; t <= 1; t += 0.05f) Assert.False(Vector2.Lerp(a, b, t) is { X: > 210, Y: > 80 });
        }
        _t.History.Undo();
        Assert.Equal(17, Grid(Rectangle, Settings with { KeepClear = false }).Count);
    }

    [Fact]
    public void Roads_on_hills_are_level_across()
    {
        _t.Do(e => e.Raise(new(150, 70), 120, 12));
        Grid(Rectangle, Settings, level: true);
        foreach (var node in _t.World.All<RoadNode>()) Assert.True(_t.World.Ground.Carries(node.Position));
        foreach (var (a, b) in Lines())
        {
            var side = Vector2.Normalize(new Vector2(a.Y - b.Y, b.X - a.X)) * 3;
            var middle = (a + b) / 2;
            Assert.Equal(_t.World.Ground.Height(middle + side), _t.World.Ground.Height(middle - side), 0.3f);
        }
    }

    [Fact]
    public void Odd_outlines_do_no_harm()
    {
        Assert.True(Grid([.. Rectangle.Select(p => p * 100)], Settings).TooMany);
        Assert.Empty(_t.World.Entities);
        Grid([new(0, 0), new(0, 0), new(0, 0)], Settings);
        Grid([new(0, 0), new(100, 0), new(200, 0)], Settings);
        Grid([new(0, 0), new(4, 0), new(4, 4), new(0, 4)], Settings);
        // A bow tie.
        Grid([new(0, 0), new(300, 200), new(300, 0), new(0, 200)], Settings);
    }

    [Fact]
    public void A_grid_can_be_adjusted_and_then_filled()
    {
        var session = new EditorSession();
        session.SetTool(Tool.Road);
        session.SetDrawsGrid(true);
        session.Grid.Start(Rectangle);
        int Roads() => session.World.All<Road>().Count();
        var first = Roads();
        session.Grid.Change(session.Grid.Settings with { BlockWidth = 40, BlockDepth = 30 });
        Assert.True(Roads() > first);
        session.History.Undo();
        Assert.Equal((0, false), (Roads(), session.History.CanUndo));
        session.History.Redo();

        session.Fill.Shares["building.house"] = 1;
        session.FillGrid();
        Assert.Equal(Tool.Fill, session.Tool);
        Assert.True(session.World.All<WorldObject>().Count() > 10);
        Assert.Same(session.Fill, session.Adjusting);
        session.History.Undo();
        Assert.True(Roads() > first);
    }

    [Fact]
    public void Continuing_a_road_straight_ahead_makes_no_extra_junction()
    {
        Vector2 a = new(166.9814f, -181.69763f), b = new(129.25798f, -188.01317f), c = new(71.93493f, -197.61002f);
        _t.Build(a.Lift(), b.Lift());
        _t.Build(b.Lift(), c.Lift());
        Assert.Equal((2, 3), (_t.World.All<Road>().Count(), _t.World.All<RoadNode>().Count()));
    }
}
