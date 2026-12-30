using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Tests;

public class RoadTests
{
    private readonly TestWorld _t = new();

    private int Degree(RoadNode node) => _t.World.All<Road>().Count(r => r.StartNode == node.Id || r.EndNode == node.Id);

    [Fact]
    public void Crossing_roads_get_a_junction()
    {
        _t.Build(new(-50, 0, 0), new(50, 0, 0));
        _t.Build(new(0, 0, -50), new(0, 0, 50));

        Assert.Equal(4, _t.World.All<Road>().Count());
        var junction = Assert.Single(_t.World.All<RoadNode>(), n => Degree(n) == 4);
        Assert.True(junction.Position.Length() < 0.01f);
    }

    [Fact]
    public void One_road_can_cross_several_others()
    {
        foreach (var x in new[] { -30f, 0, 30 }) _t.Build(new(x, 0, -50), new(x, 0, 50));
        _t.Build(new(-60, 0, 0), new(60, 0, 0));

        Assert.Equal(3, _t.World.All<RoadNode>().Count(n => Degree(n) == 4));
        Assert.Equal(10, _t.World.All<Road>().Count());
    }

    [Fact]
    public void Crossing_a_curve_twice_makes_two_junctions_on_the_curve()
    {
        _t.Build(new(-50, 0, 0), new(50, 0, 0));
        var road = _t.World.All<Road>().Single();
        _t.Do(e => e.Put(road with { StartHandle = new Vector3(0, 0, 80), EndHandle = new Vector3(0, 0, 80) }));
        _t.Build(new(-100, 0, 30), new(100, 0, 30));

        var junctions = _t.World.All<RoadNode>().Where(n => Degree(n) == 4).ToList();
        Assert.Equal(2, junctions.Count);
        Assert.All(junctions, j => Assert.Equal(30, j.Position.Z, 0.3f));
        Assert.Equal(-junctions.Min(j => j.Position.X), junctions.Max(j => j.Position.X), 0.3f);
    }

    [Fact]
    public void Ending_on_a_road_makes_a_T_junction()
    {
        _t.Build(new(-50, 0, 0), new(50, 0, 0));
        _t.Build(new(10, 0, 40), new(10, 0, 2));

        Assert.Equal(3, _t.World.All<Road>().Count());
        Assert.Single(_t.World.All<RoadNode>(), n => Degree(n) == 3 && Vector3.Distance(n.Position, new(10, 0, 0)) < 0.01f);
    }

    [Fact]
    public void Ends_snap_to_existing_nodes()
    {
        _t.Build(new(0, 0, 0), new(50, 0, 0));
        _t.Build(new(50.5f, 0, 0.5f), new(50, 0, 60));
        Assert.Equal(3, _t.World.All<RoadNode>().Count());
    }

    [Fact]
    public void Building_the_same_road_twice_changes_nothing()
    {
        _t.Build(new(0, 0, 0), new(50, 0, 0));
        _t.Build(new(0, 0, 0), new(50, 0, 0));
        Assert.Single(_t.World.All<Road>());
    }

    [Fact]
    public void Splitting_a_curve_keeps_its_shape_and_the_original_id()
    {
        _t.Build(new(0, 0, 0), new(100, 0, 0));
        var road = _t.World.All<Road>().Single() with { StartHandle = new Vector3(10, 0, 40), EndHandle = new Vector3(-30, 0, -50) };
        _t.Do(e => e.Put(road));
        var before = _t.World.CurveOf(road);
        string? second = null;
        _t.Do(e => second = e.SplitRoad(road.Id, 0.4f).SecondRoadId);

        var a = _t.World.CurveOf(_t.World.Get<Road>(road.Id));
        var b = _t.World.CurveOf(_t.World.Get<Road>(second!));
        for (var t = 0f; t <= 1; t += 0.1f)
        {
            Assert.True(Vector3.Distance(before.Point(0.4f * t), a.Point(t)) < 0.01f);
            Assert.True(Vector3.Distance(before.Point(0.4f + 0.6f * t), b.Point(t)) < 0.01f);
        }
    }

    [Fact]
    public void Closest_point_on_a_curve_is_accurate()
    {
        var curve = new RoadCurve(Vector3.Zero, new(0, 0, 50), new(100, 0, 50), new(100, 0, 0));
        var (t, point, distance) = curve.Closest(new(50, 0, 60));
        Assert.Equal(0.5f, t, 0.02f);
        Assert.True(Vector3.Distance(point, new(50, 0, 37.5f)) < 1);
        Assert.Equal(22.5f, distance, 0.2f);
    }
}
