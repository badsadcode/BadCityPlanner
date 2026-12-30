using System.Numerics;
using Avalonia;
using BadCityPlanner.Editor.Viewport;

namespace BadCityPlanner.Tests;

public class CameraTests
{
    private static Camera Create(bool topDown) => new()
    {
        ViewSize = new Size(1000, 600), Target = new Vector3(40, 0, -25), TopDown = topDown
    };

    [Theory, InlineData(true), InlineData(false)]
    public void Picking_and_drawing_agree(bool topDown)
    {
        var camera = Create(topDown);
        var pixel = new Point(730, 410);
        var ground = camera.RayAt(pixel).HitGround()!.Value;
        Assert.True(Point.Distance(pixel, camera.Project(ground)!.Value) < 0.5);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Zooming_keeps_the_spot_under_the_cursor(bool topDown)
    {
        var camera = Create(topDown);
        var pixel = new Point(200, 450);
        var before = camera.RayAt(pixel).HitGround()!.Value;
        camera.Zoom(before, pixel, 5);
        Assert.True(Vector3.Distance(before, camera.RayAt(pixel).HitGround()!.Value) < 0.1f);
    }

    [Fact]
    public void North_is_up_and_east_is_right_in_2D()
    {
        var camera = Create(true);
        var center = camera.Project(camera.Target)!.Value;
        Assert.True(camera.Project(camera.Target + new Vector3(0, 0, -10))!.Value.Y < center.Y);
        Assert.True(camera.Project(camera.Target + new Vector3(10, 0, 0))!.Value.X > center.X);
    }
}
