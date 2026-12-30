using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <param name="Mesh">Unit shape to use.</param>
/// <param name="Transform">From the unit shape to the object, whose origin is the centre of its base.</param>
/// <param name="Color">Colour of the part.</param>
/// <param name="Style">A <see cref="SolidStyle"/>.</param>
internal readonly record struct ObjectPart(SolidMesh Mesh, Matrix4x4 Transform, Vector3 Color, float Style);

/// <summary>What objects look like until a real model replaces them. The editor and the exporter share it.</summary>
internal static class ObjectParts
{
    /// <summary>The parts depend on type, size and colour only, not on where the object is.</summary>
    public static IEnumerable<ObjectPart> Of(WorldObject obj)
    {
        var shape = ObjectCatalog.Find(obj.Type)?.Shape ?? ObjectShape.Box;
        var color = WorldColor.Parse(obj.Color);
        var (trunk, metal) = (new Vector3(0.42f, 0.30f, 0.21f), new Vector3(0.30f, 0.31f, 0.35f));

        // Positions and sizes are fractions of the object's size, so every shape stretches with it.
        switch (shape)
        {
            case ObjectShape.Building:
                yield return Part(SolidMesh.Box, new(0, 0, 0), new(1, 1, 1), color, SolidStyle.Windows);
                yield return Part(SolidMesh.Box, new(0.15f, 1, 0.1f), new(0.35f, 2.5f / obj.Size.Y, 0.35f), color * 0.75f);
                break;
            case ObjectShape.House:
                yield return Part(SolidMesh.Box, new(0, 0, 0), new(0.92f, 0.6f, 0.94f), color, SolidStyle.Windows);
                yield return Part(SolidMesh.Roof, new(0, 0.6f, 0), new(1, 0.4f, 1), Vector3.Lerp(new(0.62f, 0.31f, 0.27f), color, 0.5f));
                break;
            case ObjectShape.Tree:
                yield return Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.09f, 0.4f, 0.09f), trunk);
                yield return Part(SolidMesh.Sphere, new(0, 0.28f, 0), new(1, 0.72f, 1), color);
                break;
            case ObjectShape.Palm:
                yield return Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.07f, 0.88f, 0.07f), trunk * 1.35f);
                for (var i = 0; i < 7; i++)
                {
                    var turn = Matrix4x4.CreateRotationY(i * MathF.Tau / 7);
                    var leaf = Matrix4x4.CreateScale(0.5f, 0.035f, 0.13f) * Matrix4x4.CreateTranslation(0.25f, 0, 0) *
                               Matrix4x4.CreateRotationZ(-0.3f) * turn * Matrix4x4.CreateTranslation(0, 0.9f, 0);
                    yield return new(SolidMesh.Sphere, leaf * Matrix4x4.CreateScale(obj.Size), color, SolidStyle.Plain);
                }
                break;
            case ObjectShape.Bush or ObjectShape.Rock:
                yield return Part(SolidMesh.Sphere, new(0, -0.25f, 0), new(1, 1.25f, 1), color);
                break;
            case ObjectShape.Streetlight:
                yield return Part(SolidMesh.Cylinder, new(-0.45f, 0, 0), new(0.1f, 0.97f, 0.3f), metal);
                yield return Part(SolidMesh.Box, new(0, 0.96f, 0), new(1, 0.02f, 0.25f), metal);
                yield return Part(SolidMesh.Box, new(0.3f, 0.93f, 0), new(0.4f, 0.03f, 0.7f), color, SolidStyle.Glow);
                break;
            case ObjectShape.Marker:
                yield return Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.12f, 0.6f, 0.12f), metal);
                yield return Part(SolidMesh.Sphere, new(0, 0.5f, 0), new(1, 0.5f, 1), color, SolidStyle.Glow);
                break;
            default:
                yield return Part(SolidMesh.Box, new(0, 0, 0), new(1, 1, 1), color);
                break;
        }

        ObjectPart Part(SolidMesh mesh, Vector3 at, Vector3 size, Vector3 rgb, float style = SolidStyle.Plain) =>
            new(mesh, Matrix4x4.CreateScale(size * obj.Size) * Matrix4x4.CreateTranslation(at * obj.Size), rgb, style);
    }
}
