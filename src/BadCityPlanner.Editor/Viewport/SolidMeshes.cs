using System.Numerics;
using System.Runtime.InteropServices;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>Unit shapes: one metre in each direction, standing on the origin.</summary>
public enum SolidMesh { Box, Roof, Cylinder, Sphere }

[StructLayout(LayoutKind.Sequential)]
public readonly record struct SolidVertex(Vector3 Position, Vector3 Normal);

public static class SolidMeshes
{
    public static List<SolidVertex> Build(SolidMesh mesh) => mesh switch
    {
        SolidMesh.Box => Extrude([new(-0.5f, 0), new(0.5f, 0), new(0.5f, 1), new(-0.5f, 1)]),
        SolidMesh.Roof => Extrude([new(-0.5f, 0), new(0.5f, 0), new(0, 1)]),
        SolidMesh.Cylinder => Revolve([new(0.5f, 0), new(0.5f, 1)], cap: true),
        SolidMesh.Sphere => Revolve([.. Enumerable.Range(0, 11).Select(i =>
            new Vector2(MathF.Sin(i * MathF.PI / 10) / 2, 0.5f - MathF.Cos(i * MathF.PI / 10) / 2))], cap: false),
        _ => throw new ArgumentOutOfRangeException(nameof(mesh))
    };

    /// <summary>Stretches a counter-clockwise X/Y outline along Z.</summary>
    private static List<SolidVertex> Extrude(Vector2[] outline)
    {
        var result = new List<SolidVertex>();
        for (var i = 1; i < outline.Length - 1; i++)
        {
            Triangle(At(0, 0.5f), At(i, 0.5f), At(i + 1, 0.5f));
            Triangle(At(0, -0.5f), At(i + 1, -0.5f), At(i, -0.5f));
        }
        for (var i = 0; i < outline.Length; i++)
        {
            var next = (i + 1) % outline.Length;
            Triangle(At(i, 0.5f), At(i, -0.5f), At(next, -0.5f));
            Triangle(At(i, 0.5f), At(next, -0.5f), At(next, 0.5f));
        }
        return result;

        Vector3 At(int i, float z) => new(outline[i], z);

        void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            result.AddRange([new(a, normal), new(b, normal), new(c, normal)]);
        }
    }

    /// <summary>Spins a radius/height profile around Y with smooth normals.</summary>
    private static List<SolidVertex> Revolve(Vector2[] profile, bool cap)
    {
        const int steps = 16;
        var result = new List<SolidVertex>();
        for (var i = 0; i < steps; i++)
        {
            float a = i * MathF.Tau / steps, b = (i + 1) * MathF.Tau / steps;
            for (var ring = 0; ring < profile.Length - 1; ring++)
            {
                SolidVertex v0 = At(ring, a), v1 = At(ring + 1, a), v2 = At(ring + 1, b), v3 = At(ring, b);
                result.AddRange([v0, v1, v2, v0, v2, v3]);
            }
            if (!cap) continue;
            var top = profile[^1];
            result.AddRange([new(new(0, top.Y, 0), Vector3.UnitY), Rim(b), Rim(a)]);

            SolidVertex Rim(float angle) => new(new(MathF.Cos(angle) * top.X, top.Y, MathF.Sin(angle) * top.X), Vector3.UnitY);
        }
        return result;

        SolidVertex At(int ring, float angle)
        {
            var tangent = profile[Math.Min(ring + 1, profile.Length - 1)] - profile[Math.Max(ring - 1, 0)];
            var normal = Vector2.Normalize(new(tangent.Y, -tangent.X));
            float x = MathF.Cos(angle), z = MathF.Sin(angle);
            return new(new(x * profile[ring].X, profile[ring].Y, z * profile[ring].X), new(x * normal.X, normal.Y, z * normal.X));
        }
    }
}
