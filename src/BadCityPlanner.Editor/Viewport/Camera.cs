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
    // Above any mountain, with room below for the deepest pit.
    private const float TopDownHeight = 2000, TopDownDepth = 4000;
    private static readonly float HalfFovTan = MathF.Tan(FieldOfView / 2);

    public Vector3 Target { get; set; }
    public float Distance { get; private set; } = 260;
    public float Yaw { get; private set; } = 0.6f;
    public float Pitch { get; private set; } = 0.75f;
    public bool TopDown { get; set; }
    public Size ViewSize { get; set; } = new(1, 1);
    /// <summary>Tells the camera how high the ground is, so that it follows hills and stays out of them.</summary>
    public Func<Vector3, float> GroundHeight { get; set; } = _ => 0;

    public bool FollowsGround { get; set; } = true;

    private float Aspect => (float)(ViewSize.Width / Math.Max(1, ViewSize.Height));
    private Vector3 Backward => TopDown
        ? Vector3.UnitY
        : new(MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch), MathF.Cos(Pitch) * MathF.Cos(Yaw));
    private Vector3 Right => TopDown ? Vector3.UnitX : new(MathF.Cos(Yaw), 0, -MathF.Sin(Yaw));
    private Vector3 Up => Vector3.Cross(Backward, Right);

    public Vector3 Eye => (TopDown ? Target with { Y = 0 } : Target) + Backward * (TopDown ? TopDownHeight : Distance);

    /// <summary>Size of one screen pixel at the target, in metres.</summary>
    public float MetresPerPixel => 2 * Distance * HalfFovTan / (float)Math.Max(1, ViewSize.Height);

    /// <summary>Height of the horizon in clip space (-1 bottom, 1 top).</summary>
    public float Horizon => TopDown ? 10 : MathF.Tan(Pitch) / HalfFovTan;

    public Matrix4x4 ViewProjection
    {
        get
        {
            var view = Matrix4x4.CreateLookAt(Eye, Eye - Backward, Up);
            var height = 2 * Distance * HalfFovTan;
            var projection = TopDown
                ? Matrix4x4.CreateOrthographic(height * Aspect, height, 1, TopDownDepth)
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
        FollowGround();
    }

    /// <summary>Puts the camera at a distance, whatever it was before.</summary>
    public void Frame(Vector3 target, float distance)
    {
        Distance = distance;
        LookAt(target);
    }

    public void LookAt(Vector3 position)
    {
        Target = position;
        FollowGround();
    }

    /// <summary>Drags the ground so that the grabbed spot stays under the cursor.</summary>
    public void Pan(Vector3 grabbed, Point to)
    {
        if (At(to, grabbed.Y) is not { } now) return;
        Target += grabbed - now;
        FollowGround();
        // Following the ground shifted the view a little; put the spot back under the cursor.
        if (At(to, grabbed.Y) is { } shifted) Target += grabbed - shifted;
    }

    /// <summary>Zooms towards a spot on the ground, given with its place on screen.</summary>
    public void Zoom(Vector3? spot, Point at, float steps)
    {
        Distance = Math.Clamp(Distance * MathF.Pow(0.85f, steps), 5, 6000);
        if (spot is { } s) Pan(s, at);
        else FollowGround();
    }

    private void FollowGround()
    {
        if (TopDown || !FollowsGround) return;
        Target = Target with { Y = GroundHeight(Target) };
        var clearance = Eye.Y - GroundHeight(Eye);
        if (clearance < 1.5f) Target += new Vector3(0, 1.5f - clearance, 0);
    }

    // Close to the horizon a pixel covers kilometres, which would fling the camera away.
    private Vector3? At(Point screen, float height) =>
        RayAt(screen).HitGround(height) is { } hit && Vector3.Distance(hit, Target) < Distance * 8 ? hit : null;
}
