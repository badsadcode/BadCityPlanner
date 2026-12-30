using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>Shows a tiny world from all sides: drag to turn, wheel to zoom.</summary>
public sealed class ScenePreview : Panel
{
    private readonly GlScene _scene = new() { IsHitTestVisible = false, ShowGrid = true };
    private readonly SceneBuilder _builder = new();
    private readonly Camera _camera = new() { FollowsGround = false };
    private Point? _grabbed;
    private Vector3 _target;
    private float _distance = 10, _zoom = 1;

    public ScenePreview()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _scene.Camera = _camera;
        // A little lower than in the editor, to see more of the walls.
        _camera.Orbit(0, -0.25f);
        Children.Add(_scene);
    }

    public void Show(World world, Vector3 target, float distance)
    {
        (_target, _distance) = (target, distance);
        _scene.SetGeometry(_builder.Build(world));
        Redraw();
    }

    private void Redraw()
    {
        _camera.Frame(_target, _distance * _zoom);
        _scene.RequestNextFrameRendering();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _camera.ViewSize = finalSize;
        return base.ArrangeOverride(finalSize);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _grabbed = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_grabbed is not { } from) return;
        var to = e.GetPosition(this);
        _camera.Orbit((float)(from.X - to.X) * 0.008f, (float)(to.Y - from.Y) * 0.008f);
        _grabbed = to;
        Redraw();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _grabbed = null;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _grabbed = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _zoom = Math.Clamp(_zoom * MathF.Pow(0.85f, (float)e.Delta.Y), 0.2f, 8);
        Redraw();
        e.Handled = true;
    }
}
