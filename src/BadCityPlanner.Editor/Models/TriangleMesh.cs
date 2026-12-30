using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Editor.Viewport;

namespace BadCityPlanner.Editor.Models;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct ModelVertex(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color);

/// <summary>Triangles of one material.</summary>
/// <param name="FirstIndex">Where they start in the index list of the mesh.</param>
/// <param name="IndexCount">Three per triangle.</param>
/// <param name="Color">Multiplied with the colour of vertices and texture, as on screen.</param>
/// <param name="Glow">Added to the lit colour.</param>
/// <param name="Image">Index of the texture's image, or null.</param>
/// <param name="Cutoff">Pixels with less alpha are left out.</param>
/// <param name="TwoSided">Whether the back is lit like the front.</param>
/// <param name="HasObjectColor">Whether it is also multiplied with the colour of the object.</param>
public sealed record ModelPart(int FirstIndex, int IndexCount, Vector4 Color, Vector3 Glow, int? Image, float Cutoff, bool TwoSided, bool HasObjectColor = false);

/// <summary>What many objects can share: triangles in a unit box that stands on the origin.</summary>
public abstract class TriangleMesh
{
    public List<ModelVertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];
    public List<ModelPart> Parts { get; } = [];
    /// <summary>Encoded PNG, JPEG or WebP files.</summary>
    public List<byte[]> Images { get; } = [];
}

/// <summary>A building design, ready to draw.</summary>
public sealed class BuildingModel : TriangleMesh
{
    private static readonly ConditionalWeakTable<BuildingDesign, BuildingModel> Known = [];

    /// <summary>Metres that the unit box stands for.</summary>
    public Vector3 Size { get; }
    /// <summary>The same triangles in metres, for exports.</summary>
    public BuildingMesh Mesh { get; }

    /// <summary>Builds each design only once, however many objects use it.</summary>
    public static BuildingModel Of(BuildingDesign design) => Known.GetValue(design, d => new BuildingModel(d));

    private BuildingModel(BuildingDesign design)
    {
        (Size, Mesh) = (design.Size, new BuildingMesh(design));
        foreach (var (paint, corners) in Mesh.Triangles)
        {
            var first = Indices.Count;
            for (var i = 0; i < corners.Count; i += 3)
            {
                // Times the size, because the shader expects normals that fit the stretched shape.
                var normal = Vector3.Normalize(Vector3.Cross(corners[i + 1] - corners[i], corners[i + 2] - corners[i]) * Size);
                for (var k = 0; k < 3; k++)
                {
                    Indices.Add((uint)Vertices.Count);
                    Vertices.Add(new(corners[i + k] / Size, normal, default, Vector4.One));
                }
            }
            Parts.Add(new(first, Indices.Count - first, new(paint.Color is null ? Vector3.One : WorldColor.Parse(paint.Color), 1), default, null, 0, false, paint.Color is null));
        }
    }
}
