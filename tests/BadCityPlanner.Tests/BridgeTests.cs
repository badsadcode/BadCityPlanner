using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Tests;

public class BridgeTests
{
    private static readonly Road Bridge = TestWorld.Street with { Structure = RoadStructure.Bridge };
    private readonly TestWorld _t = new();

    private Road Build(Road style, Vector3 from, Vector3 to)
    {
        _t.Do(e => e.Connect(e.NodeAt(from, 1, from.Y), e.NodeAt(to, 1, to.Y), style));
        return _t.World.All<Road>().Last(r => r.Structure == style.Structure);
    }

    private int Junctions => _t.World.All<RoadNode>()
        .Count(n => _t.World.All<Road>().Count(r => r.StartNode == n.Id || r.EndNode == n.Id) > 2);

    [Fact]
    public void An_arch_is_as_high_as_it_says_and_starts_at_its_ends()
    {
        var curve = _t.World.CurveOf(Build(Bridge with { Arch = 8 }, new(0, 0, 0), new(100, 2, 0)));
        Assert.Equal(new Vector3(50, 9, 0), curve.Point(0.5f));
        Assert.Equal(0, curve.Point(0).Y);
        Assert.Equal(2, curve.Point(1).Y);
    }

    [Theory, InlineData(8, 0), InlineData(-8, 0), InlineData(1, 1)]
    public void Roads_meet_only_at_the_same_height(float arch, int junctions)
    {
        _t.Build(new(0, 0, -50), new(0, 0, 50));
        Build(Bridge with { Arch = arch }, new(-50, 0, 0), new(50, 0, 0));
        Assert.Equal(junctions, Junctions);
    }

    [Fact]
    public void A_ground_road_passes_under_an_existing_bridge()
    {
        var bridge = Build(Bridge with { Arch = 8 }, new(-50, 0, 0), new(50, 0, 0));
        _t.Build(new(0, 0, -50), new(0, 0, 50));
        Assert.Equal(2, _t.World.All<Road>().Count());
        // Ending below the bridge must not connect to it either.
        _t.Build(new(10, 0, -50), new(10, 0, 0));
        Assert.Equal(0, Junctions);
        Assert.Equal(bridge, _t.World.Get<Road>(bridge.Id));
    }

    [Fact]
    public void Bridges_at_the_same_height_do_meet_and_keep_their_arch()
    {
        // 6.72 m is how high the arch is where they cross.
        Build(Bridge, new(20, 6.72f, -50), new(20, 6.72f, 50));
        _t.Do(e => e.Connect(e.NodeAt(new(-50, 0, 0), 1), e.NodeAt(new(50, 0, 0), 1), Bridge with { Arch = 8 }));
        var junction = _t.World.All<RoadNode>().Single(n => Vector2.Distance(n.Position.Flat(), new(20, 0)) < 0.1f);
        Assert.Equal(6.72f, junction.Position.Y, 0.01f);
        Assert.Equal(1, Junctions);
        var highest = _t.World.All<Road>().Max(r => _t.World.CurveOf(r).Sample().Max(p => p.Y));
        Assert.Equal(8, highest, 0.05f);
    }

    [Fact]
    public void Splitting_an_arched_bridge_keeps_its_shape()
    {
        var bridge = Build(Bridge with { Arch = 10 }, new(0, 0, 0), new(100, 0, 0));
        var before = _t.World.CurveOf(bridge);
        string? second = null;
        _t.Do(e => second = e.SplitRoad(bridge.Id, 0.3f).SecondRoadId);
        Assert.True(Vector3.Distance(before.Point(0.15f), _t.World.CurveOf(_t.World.Get<Road>(bridge.Id)).Point(0.5f)) < 0.01f);
        Assert.True(Vector3.Distance(before.Point(0.65f), _t.World.CurveOf(_t.World.Get<Road>(second!)).Point(0.5f)) < 0.01f);
    }

    [Fact]
    public void Shaping_the_ground_moves_what_stands_on_it_but_not_what_is_on_a_bridge()
    {
        var bridge = Build(Bridge, new(-50, 10, 0), new(50, 10, 0));
        var onDeck = _t.Place("prop.streetlight", new(0, 10, 3));
        var below = _t.Place("nature.tree", new(0, 0, 3));
        _t.Do(e => e.Raise(Vector2.Zero, 80, 4));

        Assert.Equal(10, _t.World.Get<WorldObject>(onDeck.Id).Position.Y);
        Assert.True(_t.World.Get<WorldObject>(below.Id).Position.Y > 3.5f);
        Assert.Equal(10, _t.World.Get<RoadNode>(bridge.StartNode).Position.Y);
    }

    [Fact]
    public void Bridge_ends_on_the_ground_ride_along_and_levelling_leaves_bridges_alone()
    {
        var bridge = Build(Bridge with { Arch = 5 }, new(0, 0, 0), new(200, 0, 0));
        _t.Do(e => e.Raise(Vector2.Zero, 40, 4));
        Assert.Equal(4, _t.World.Get<RoadNode>(bridge.StartNode).Position.Y, 0.01f);
        var ground = _t.World.Ground;
        var onDeck = _t.Place("building.house", new(100, _t.World.CurveOf(bridge).Point(0.5f).Y, 0));
        _t.Do(e => e.LevelUnder([bridge.Id, onDeck.Id]));
        Assert.Same(ground, _t.World.Ground);
    }

    [Fact]
    public void Lifting_moves_bridges_and_what_is_attached_but_not_ground_roads()
    {
        var bridge = Build(Bridge, new(0, 5, 0), new(50, 5, 0));
        _t.Build(new(0, 0, 40), new(50, 0, 40));
        _t.Do(e => e.Lift(_t.World.All<Road>().Select(r => r.Id).ToList(), 2));
        Assert.Equal(7, _t.World.Get<RoadNode>(bridge.EndNode).Position.Y);
        Assert.Equal(2, _t.World.All<RoadNode>().Count(n => n.Position.Y == 0));
    }

    [Fact]
    public void Turning_a_bridge_into_a_ground_road_brings_it_down()
    {
        var bridge = Build(Bridge with { Arch = 5 }, new(0, 5, 0), new(50, 5, 0));
        _t.Do(e => e.SetStructure(bridge.Id, RoadStructure.Ground));
        Assert.All(_t.World.All<RoadNode>(), n => Assert.Equal(0, n.Position.Y));
        Assert.Equal(0, _t.World.Get<Road>(bridge.Id).Arch);
    }

    [Fact]
    public void Clicking_a_deck_hits_it_at_its_own_height()
    {
        var curve = _t.World.CurveOf(Build(Bridge with { Arch = 12 }, new(-100, 0, 0), new(100, 0, 0)));
        var target = curve.Point(0.3f);
        var eye = new Vector3(40, 120, 90);
        var hit = curve.Hit(new Ray(eye, Vector3.Normalize(target - eye)), 5)!.Value;
        Assert.True(Vector3.Distance(target, hit) < 0.3f);
        Assert.Null(curve.Hit(new Ray(new(0, 50, 30), -Vector3.UnitY), 5));
    }
}
