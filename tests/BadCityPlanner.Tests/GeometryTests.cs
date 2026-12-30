using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Tests;

public class GeometryTests
{
    // A U shape, in both directions.
    public static TheoryData<bool> Directions => [true, false];

    [Theory, MemberData(nameof(Directions))]
    public void Triangulating_a_concave_polygon_covers_exactly_its_area(bool reversed)
    {
        Vector2[] u = [new(0, 0), new(30, 0), new(30, 30), new(20, 30), new(20, 10), new(10, 10), new(10, 30), new(0, 30)];
        if (reversed) Array.Reverse(u);
        var triangles = Polygon.Triangulate(u);

        Assert.Equal((u.Length - 2) * 3, triangles.Count);
        var area = 0f;
        for (var i = 0; i < triangles.Count; i += 3)
        {
            Vector2[] triangle = [u[triangles[i]], u[triangles[i + 1]], u[triangles[i + 2]]];
            area += Math.Abs(Polygon.SignedArea(triangle));
            Assert.True(Polygon.Contains(u, (triangle[0] + triangle[1] + triangle[2]) / 3));
        }
        Assert.Equal(700, area, 0.01f);
    }

    [Fact]
    public void Self_intersecting_polygons_do_not_hang_or_throw()
    {
        Vector2[] bowTie = [new(0, 0), new(10, 10), new(10, 0), new(0, 10), new(5, -5)];
        Assert.Equal(9, Polygon.Triangulate(bowTie).Count);
    }

    [Fact]
    public void Picking_respects_rotation()
    {
        var plank = new WorldObject { Id = "a", Type = "x", Size = new(20, 1, 2) };
        var down = new Ray(new(8, 50, 0), -Vector3.UnitY);
        Assert.Equal(49, down.HitObject(plank)!.Value, 0.01f);
        Assert.Null(down.HitObject(plank with { Rotation = 90 }));
    }
}
