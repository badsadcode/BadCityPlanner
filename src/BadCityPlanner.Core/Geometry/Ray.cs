using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Geometry;

public readonly record struct Ray(Vector3 Origin, Vector3 Direction)
{
    /// <summary>Where the ray meets the ground plane, or null when it points at the sky.</summary>
    public Vector3? HitGround(float height = 0)
    {
        if (Math.Abs(Direction.Y) < 1e-6f) return null;
        var t = (height - Origin.Y) / Direction.Y;
        return t < 0 ? null : (Origin + Direction * t) with { Y = height };
    }

    /// <summary>Distance to the object's rotated bounding box, or null when it misses.</summary>
    public float? HitObject(WorldObject obj)
    {
        // Move the ray into the object's space, where the box is axis-aligned.
        var toLocal = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -float.DegreesToRadians(obj.Rotation));
        var origin = Vector3.Transform(Origin - obj.Position, toLocal);
        var direction = Vector3.Transform(Direction, toLocal);
        Vector3 min = new(-obj.Size.X / 2, 0, -obj.Size.Z / 2), max = new(obj.Size.X / 2, obj.Size.Y, obj.Size.Z / 2);

        float near = 0, far = float.MaxValue;
        for (var axis = 0; axis < 3; axis++)
        {
            if (Math.Abs(direction[axis]) < 1e-8f)
            {
                if (origin[axis] < min[axis] || origin[axis] > max[axis]) return null;
                continue;
            }
            var a = (min[axis] - origin[axis]) / direction[axis];
            var b = (max[axis] - origin[axis]) / direction[axis];
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
        }
        return near <= far ? near : null;
    }
}
