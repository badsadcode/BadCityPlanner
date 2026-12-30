using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Tests;

public class TerrainTests
{
    private readonly TestWorld _t = new();
    private Ground Ground => _t.World.Ground;

    /// <summary>A hill whose top is on the corner of four tiles, the hardest place for lookups.</summary>
    private void MakeHill(float height = 20) => _t.Do(e => e.Raise(Vector2.Zero, 60, height));

    [Fact]
    public void Raising_makes_a_smooth_hill_across_tile_borders()
    {
        MakeHill();
        Assert.Equal(4, _t.World.All<TerrainTile>().Count());
        Assert.Equal(20, Ground.Height(Vector2.Zero), 0.001f);
        Assert.Equal(0, Ground.Height(new Vector2(61, 0)));
        for (var x = -58f; x < 58; x += 0.5f)
            Assert.True(Math.Abs(Ground.Height(new Vector2(x, 0.3f)) - Ground.Height(new Vector2(x + 0.5f, 0.3f))) < 0.4f);
    }

    [Fact]
    public void Sculpting_can_be_undone_and_flat_ground_needs_no_tiles()
    {
        MakeHill();
        _t.Do(e => e.Raise(Vector2.Zero, 60, -20));
        Assert.Empty(_t.World.All<TerrainTile>());
        _t.History.Undo();
        Assert.Equal(20, Ground.Height(Vector2.Zero), 0.001f);
        _t.History.Undo();
        Assert.Equal(0, Ground.Height(Vector2.Zero));
    }

    [Fact]
    public void Things_on_the_ground_ride_along_when_it_moves()
    {
        var tree = _t.Place("nature.tree", new(10, 0, 5));
        var far = _t.Place("nature.tree", new(500, 0, 5));
        var note = _t.Pin("hello", tree);
        _t.Build(new(0, 0, 0), new(30, 0, 0));
        MakeHill();

        var height = Ground.Height(new Vector2(10, 5));
        Assert.True(height > 10);
        Assert.Equal(height, _t.World.Get<WorldObject>(tree.Id).Position.Y, 0.001f);
        Assert.Equal(height, _t.World.Get<Note>(note.Id).Position.Y, 0.001f);
        Assert.Equal(0, _t.World.Get<WorldObject>(far.Id).Position.Y);
        Assert.All(_t.World.All<RoadNode>(), n => Assert.Equal(Ground.Height(n.Position), n.Position.Y, 0.001f));
    }

    [Fact]
    public void Moving_uphill_keeps_the_height_above_the_ground()
    {
        MakeHill();
        var tree = _t.Place("nature.tree", new(100, 3, 0));
        var note = _t.Pin("floating tree", tree);
        _t.Do(e => e.Move([tree.Id], new(-90, 0, 0)));

        var moved = _t.World.Get<WorldObject>(tree.Id).Position;
        Assert.Equal(Ground.Height(moved) + 3, moved.Y, 0.001f);
        Assert.Equal(moved, _t.World.Get<Note>(note.Id).Position);
    }

    [Fact]
    public void New_junctions_are_on_the_ground()
    {
        MakeHill();
        _t.Build(new(-80, 0, 0), new(80, 0, 0));
        _t.Build(new(8, 0, -80), new(8, 0, 80));
        var junction = _t.World.All<RoadNode>().Single(n => n.Position.Flat().Length() < 20);
        Assert.Equal(Ground.Height(junction.Position), junction.Position.Y, 0.001f);
    }

    [Fact]
    public void Levelling_makes_the_whole_footprint_flat_without_moving_the_building()
    {
        MakeHill();
        var house = Library.Standard.FindObject("building.warehouse")!.Create(Ground.Drop(new Vector2(25, 10)), 30);
        _t.Do(e => { e.Put(house); e.LevelUnder([house.Id]); });

        Assert.Equal(house, _t.World.Get<WorldObject>(house.Id));
        var turn = Matrix4x4.CreateRotationY(float.DegreesToRadians(30));
        for (var x = -1f; x <= 1; x += 0.25f)
            for (var z = -1f; z <= 1; z += 0.25f)
            {
                var spot = house.Position + Vector3.Transform(new(x * house.Size.X / 2, 0, z * house.Size.Z / 2), turn);
                Assert.Equal(house.Position.Y, Ground.Height(spot), 0.01f);
            }
        Assert.Equal(20, Ground.Height(new Vector2(-8, -4)), 3f);
    }

    [Fact]
    public void A_levelled_road_climbs_evenly_and_is_not_tilted()
    {
        MakeHill();
        _t.Do(e => e.LevelUnder(e.Connect(e.NodeAt(new(-90, 0, 9), 1), e.NodeAt(new(2, 0, 9), 1), TestWorld.Street)));
        var road = _t.World.All<Road>().Single();
        var curve = _t.World.CurveOf(road);
        Assert.True(curve.P3.Y > 15);
        for (var t = 0.05f; t < 1; t += 0.05f)
        {
            var p = curve.Point(t);
            Assert.Equal(p.Y, Ground.Height(p), 0.3f);
            Assert.Equal(Ground.Height(p + new Vector3(0, 0, 5)), Ground.Height(p - new Vector3(0, 0, 5)), 0.3f);
        }
    }

    [Fact]
    public void Rays_stop_at_the_first_slope()
    {
        MakeHill();
        // Level flight at half the height, from the east.
        var hit = Ground.Hit(new Ray(new(200, 10, 0.5f), -Vector3.UnitX))!.Value;
        Assert.InRange(hit.X, 20, 40);
        Assert.Equal(10, hit.Y, 0.05f);
        Assert.Null(Ground.Hit(new Ray(new(200, 30, 0), -Vector3.UnitX)));
        Assert.Equal(20, Ground.Hit(new Ray(new(0, 500, 0), -Vector3.UnitY))!.Value.Y, 0.01f);
    }

    [Fact]
    public void Draped_shapes_keep_their_area_and_hug_the_ground()
    {
        MakeHill();
        var pieces = new List<Vector2>();
        Vector2 a = new(-33.3f, -20.1f), b = new(41.7f, -11), c = new(3, 37.9f);
        Drape.Triangle(Ground, a, b, c, pieces);

        var area = 0f;
        for (var i = 0; i < pieces.Count; i += 3)
        {
            Vector2 p = pieces[i], q = pieces[i + 1], r = pieces[i + 2], middle = (p + q + r) / 3;
            area += Math.Abs(Polygon.SignedArea([p, q, r]));
            // Flat pieces are exact only when they stay within one terrain triangle.
            var expected = (Ground.Height(p) + Ground.Height(q) + Ground.Height(r)) / 3;
            Assert.Equal(expected, Ground.Height(middle), 0.002f);
        }
        Assert.Equal(Math.Abs(Polygon.SignedArea([a, b, c])), area, 0.1f);
    }

    [Fact]
    public void Smoothing_lowers_peaks_and_flattening_reaches_its_target()
    {
        MakeHill();
        _t.Do(e => e.Smooth(Vector2.Zero, 40, 1));
        Assert.True(Ground.Height(Vector2.Zero) < 20);
        _t.Do(e => e.Flatten(Vector2.Zero, 40, 7, 1));
        Assert.Equal(7, Ground.Height(Vector2.Zero), 0.001f);
    }
}
