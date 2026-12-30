using System.Numerics;
using Avalonia;
using BadCityPlanner.Core.Geometry;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>
/// One camera for both modes. 3D orbits around the target; 2D looks straight down with north up.
/// Distance means the same in both, so switching keeps the place and the zoom.
/// </summary>
public sealed class Camera
{
    private const float FieldOfView = 50 * MathF.PI / 180;
    private const float TopDownHeight = 4000;
    private static readonly float HalfFovTan = MathF.Tan(FieldOfView / 2);

    public Vector3 Target { get; set; }
    public float Distance { get; private set; } = 260;
    public float Yaw { get; private set; } = 0.6f;
    public float Pitch { get; private set; } = 0.75f;
    public bool TopDown { get; set; }
    public Size ViewSize { get; set; } = new(1, 1);

    private float Aspect => (float)(ViewSize.Width / Math.Max(1, ViewSize.Height));
    private Vector3 Backward => TopDown
        ? Vector3.UnitY
        : new(MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch), MathF.Cos(Pitch) * MathF.Cos(Yaw));
    private Vector3 Right => TopDown ? Vector3.UnitX : new(MathF.Cos(Yaw), 0, -MathF.Sin(Yaw));
    private Vector3 Up => Vector3.Cross(Backward, Right);

    public Vector3 Eye => Target + Backward * (TopDown ? TopDownHeight : Distance);

    /// <summary>Size of one screen pixel at the target, in metres.</summary>
    public float MetresPerPixel => 2 * Distance * HalfFovTan / (float)Math.Max(1, ViewSize.Height);

    /// <summary>Height of the horizon in clip space (-1 bottom, 1 top).</summary>
    public float Horizon => TopDown ? 10 : MathF.Tan(Pitch) / HalfFovTan;

    public Matrix4x4 ViewProjection
    {
        get
        {
            var view = Matrix4x4.CreateLookAt(Eye, Target, Up);
            var height = 2 * Distance * HalfFovTan;
            var projection = TopDown
                ? Matrix4x4.CreateOrthographic(height * Aspect, height, 1, TopDownHeight + 100)
                : Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, Aspect, Math.Max(0.3f, Distance / 100), Distance * 10 + 6000);
            return view * projection;
        }
    }

    /// <summary>Screen position of a world position, or null when it is behind the camera.</summary>
    public Point? Project(Vector3 position)
    {
        var clip = Vector4.Transform(position, ViewProjection);
        if (clip.W < 0.01f) return null;
        return new((clip.X / clip.W + 1) / 2 * ViewSize.Width, (1 - clip.Y / clip.W) / 2 * ViewSize.Height);
    }

    public Ray RayAt(Point screen)
    {
        var x = (float)(screen.X / ViewSize.Width * 2 - 1) * HalfFovTan * Aspect;
        var y = (float)(1 - screen.Y / ViewSize.Height * 2) * HalfFovTan;
        return TopDown
            ? new(Eye + (Right * x + Up * y) * Distance, -Backward)
            : new(Eye, Vector3.Normalize(-Backward + Right * x + Up * y));
    }

    public void Orbit(float yaw, float pitch)
    {
        Yaw += yaw;
        Pitch = Math.Clamp(Pitch + pitch, 0.05f, 1.5f);
    }

    /// <summary>Drags the ground so that the spot under the cursor stays under the cursor.</summary>
    public void Pan(Point from, Point to)
    {
        if (GroundAt(from) is { } a && GroundAt(to) is { } b) Target += a - b;
    }

    /// <summary>Zooms towards the spot under the cursor.</summary>
    public void Zoom(Point at, float steps)
    {
        var before = GroundAt(at);
        Distance = Math.Clamp(Distance * MathF.Pow(0.85f, steps), 5, 6000);
        if (before is { } a && GroundAt(at) is { } b) Target += a - b;
    }

    // Close to the horizon a pixel covers kilometres, which would fling the camera away.
    private Vector3? GroundAt(Point screen) =>
        RayAt(screen).HitGround() is { } hit && Vector3.Distance(hit, Target) < Distance * 8 ? hit : null;
}
