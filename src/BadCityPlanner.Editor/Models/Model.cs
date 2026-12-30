using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Models;

/// <summary>The message says what is wrong with a model, in words for the person who chose it.</summary>
public sealed class ModelException(string message, Exception? inner = null) : Exception(message, inner);

[StructLayout(LayoutKind.Sequential)]
public readonly record struct ModelVertex(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector4 Color);

/// <summary>Triangles of one material.</summary>
/// <param name="FirstIndex">Where they start in the index list of the model.</param>
/// <param name="IndexCount">Three per triangle.</param>
/// <param name="Color">Multiplied with the colour of vertices and texture, as on screen.</param>
/// <param name="Glow">Added to the lit colour.</param>
/// <param name="Image">Index of the texture's image, or null.</param>
/// <param name="Cutoff">Pixels with less alpha are left out.</param>
/// <param name="TwoSided">Whether the back is lit like the front.</param>
public sealed record ModelPart(int FirstIndex, int IndexCount, Vector4 Color, Vector3 Glow, int? Image, float Cutoff, bool TwoSided);

/// <summary>
/// A 3D model from a .glb file. The editor draws the vertices, which are stretched into a unit box that stands on the
/// origin; the exporter copies the original, which is why that is kept too.
/// </summary>
public sealed class Model
{
    /// <summary>Lowest corner and size in the file, in metres.</summary>
    public Vector3 Min { get; }
    public Vector3 Size { get; }
    public List<ModelVertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];
    public List<ModelPart> Parts { get; } = [];
    /// <summary>Encoded PNG, JPEG or WebP files.</summary>
    public List<byte[]> Images { get; } = [];
    internal GlbReader Source { get; }

    /// <exception cref="ModelException">The file is damaged, or uses something the editor cannot read.</exception>
    public Model(byte[] glb)
    {
        try
        {
            Source = new GlbReader(glb);
            foreach (var placed in Source.PlacedMeshes()) Add(placed.Mesh, placed.Transform);
            for (var i = 0; i < Source.List("images").Count; i++) Images.Add(Source.Image(i));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or IndexOutOfRangeException
                                      or FormatException or KeyNotFoundException or OverflowException or NullReferenceException)
        {
            throw new ModelException("The file is damaged.", e);
        }
        if (Indices.Count == 0) throw new ModelException("There is nothing to see in this file.");
        Min = Vertices.Aggregate(new Vector3(float.MaxValue), (m, v) => Vector3.Min(m, v.Position));
        Size = Vertices.Aggregate(new Vector3(float.MinValue), (m, v) => Vector3.Max(m, v.Position)) - Min;
        if (!(Size.Length() is > 0 and < 1e9f)) throw new ModelException("The model has no usable size.");
        for (var i = 0; i < Vertices.Count; i++)
        {
            var p = Vertices[i].Position - Min;
            // The shader expects normals that fit the stretched shape.
            Vertices[i] = Vertices[i] with
            {
                Position = new(Fraction(p.X, Size.X) - 0.5f, Fraction(p.Y, Size.Y), Fraction(p.Z, Size.Z) - 0.5f),
                Normal = Direction(Vertices[i].Normal * Vector3.Max(Size, new(1e-6f)))
            };
        }

        static float Fraction(float value, float size) => size > 0 ? value / size : 0;
    }

    /// <summary>The size a type needs for the model to keep its proportions. Flat models get a little thickness.</summary>
    public Vector3 SizeFor(int turn)
    {
        var size = Vector3.Max(Size, new(0.05f));
        return turn / 90 % 2 == 0 ? size : new(size.Z, size.Y, size.X);
    }

    private void Add(JsonNode mesh, Matrix4x4 transform)
    {
        Matrix4x4.Invert(transform, out var inverse);
        var forNormals = Matrix4x4.Transpose(inverse);
        var mirrored = transform.GetDeterminant() < 0;
        foreach (var primitive in mesh["primitives"]!.AsArray())
        {
            var attributes = primitive!["attributes"]!;
            if (attributes["POSITION"] is null || Triangles(primitive) is not { Count: > 0 } corners) continue;
            var positions = Source.Numbers((int)attributes["POSITION"]!, 3);
            var normals = Optional("NORMAL", 3);
            var colors = Optional("COLOR_0", 4);
            var material = primitive["material"] is { } m ? Source.List("materials")[(int)m] : null;
            var (color, texture) = ((Vector4?)null, (JsonNode?)null);
            if (material?["pbrMetallicRoughness"] is { } surface) (color, texture) = (Factor(surface["baseColorFactor"]), surface["baseColorTexture"]);
            else if (material?["extensions"]?["KHR_materials_pbrSpecularGlossiness"] is { } old) (color, texture) = (Factor(old["diffuseFactor"]), old["diffuseTexture"]);
            var uvs = Optional($"TEXCOORD_{(int?)texture?["extensions"]?["KHR_texture_transform"]?["texCoord"] ?? (int?)texture?["texCoord"] ?? 0}", 2);
            var shift = TextureTransform(texture?["extensions"]?["KHR_texture_transform"]);

            var (firstVertex, firstIndex) = (Vertices.Count, Indices.Count);
            if (normals is null)
            {
                // Without normals every triangle is flat, so its corners cannot be shared.
                for (var i = 0; i < corners.Count; i += 3)
                {
                    Vector3 a = PositionOf(corners[i]), b = PositionOf(corners[i + 1]), c = PositionOf(corners[i + 2]);
                    var normal = Direction(Vector3.Cross(b - a, c - a)) * (mirrored ? -1 : 1);
                    for (var k = 0; k < 3; k++)
                    {
                        Indices.Add((uint)Vertices.Count);
                        Vertices.Add(VertexOf(corners[i + k], normal));
                    }
                }
            }
            else
            {
                for (var i = 0; i < positions.Length / 3; i++)
                    Vertices.Add(VertexOf(i, Direction(Vector3.TransformNormal(new(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]), forNormals))));
                foreach (var corner in corners)
                    if (corner < positions.Length / 3) Indices.Add((uint)(firstVertex + corner));
                    else throw new FormatException("Index outside of the mesh");
            }
            if (mirrored)
                for (var i = firstIndex; i + 2 < Indices.Count; i += 3) (Indices[i], Indices[i + 1]) = (Indices[i + 1], Indices[i]);

            var glow = material?["emissiveFactor"] is JsonArray e && material["emissiveTexture"] is null ? OnScreen(new((float)e[0]!, (float)e[1]!, (float)e[2]!)) : default;
            Parts.Add(new(firstIndex, Indices.Count - firstIndex, color ?? Vector4.One, glow, Source.ImageOf(texture),
                (string?)material?["alphaMode"] switch { "MASK" => (float?)material["alphaCutoff"] ?? 0.5f, "BLEND" => 0.05f, _ => 0 },
                (bool?)material?["doubleSided"] ?? false));

            Vector3 PositionOf(int i) => Vector3.Transform(new Vector3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]), transform);

            ModelVertex VertexOf(int i, Vector3 normal) => new(PositionOf(i), normal,
                uvs is null ? default : Vector2.Transform(new(uvs[i * 2], uvs[i * 2 + 1]), shift),
                colors is null ? Vector4.One : new(OnScreen(new(colors[i * 4], colors[i * 4 + 1], colors[i * 4 + 2])), colors[i * 4 + 3]));

            float[]? Optional(string name, int count)
            {
                if (attributes[name] is not { } accessor) return null;
                var values = Source.Numbers((int)accessor, count);
                return values.Length / count == positions.Length / 3 ? values : throw new FormatException($"{name} has the wrong length");
            }
        }
    }

    /// <summary>Corners of all triangles, whichever way the file lists them.</summary>
    private List<int> Triangles(JsonNode primitive)
    {
        var mode = (int?)primitive["mode"] ?? 4;
        if (mode is < 4 or > 6) return [];
        var list = primitive["indices"] is { } accessor ? [.. Source.Numbers((int)accessor, 1, whole: true).Select(BitConverter.SingleToInt32Bits)]
            : Enumerable.Range(0, Source.CountOf((int)primitive["attributes"]!["POSITION"]!)).ToList();
        if (mode == 4) return list[..(list.Count / 3 * 3)];
        var result = new List<int>();
        for (var i = 2; i < list.Count; i++)
            result.AddRange(mode == 6 ? [list[0], list[i - 1], list[i]] : i % 2 == 0 ? [list[i - 2], list[i - 1], list[i]] : [list[i - 1], list[i - 2], list[i]]);
        return result;
    }

    private static Vector4? Factor(JsonNode? json) =>
        json is JsonArray { Count: 4 } f ? new(OnScreen(new((float)f[0]!, (float)f[1]!, (float)f[2]!)), (float)f[3]!) : null;

    private static Matrix3x2 TextureTransform(JsonNode? json)
    {
        if (json is null) return Matrix3x2.Identity;
        return Matrix3x2.CreateScale(Pair("scale", 1)) * Matrix3x2.CreateRotation(-((float?)json["rotation"] ?? 0)) * Matrix3x2.CreateTranslation(Pair("offset", 0));

        Vector2 Pair(string name, float otherwise) => json[name] is JsonArray v ? new((float)v[0]!, (float)v[1]!) : new(otherwise);
    }

    // glTF stores light, screens want sRGB.
    private static Vector3 OnScreen(Vector3 linear) =>
        new(MathF.Pow(Math.Clamp(linear.X, 0, 1), 1 / 2.2f), MathF.Pow(Math.Clamp(linear.Y, 0, 1), 1 / 2.2f), MathF.Pow(Math.Clamp(linear.Z, 0, 1), 1 / 2.2f));

    private static Vector3 Direction(Vector3 v) => v.LengthSquared() is > 0 and < float.PositiveInfinity ? Vector3.Normalize(v) : Vector3.UnitY;
}

/// <summary>Reads each model file only once, however many objects use it.</summary>
public static class ModelCache
{
    private static readonly ConditionalWeakTable<ModelFile, object> Known = [];

    /// <summary>The model of a type, or null when it has none that can be shown.</summary>
    public static Model? Find(Library library, ObjectType type) =>
        type.Model is not null && library.Models.TryGetValue(type.Model, out var file) ? Read(file) as Model : null;

    /// <summary>What is wrong with a file, or null when nothing is.</summary>
    public static string? ProblemWith(ModelFile file) => Read(file) as string;

    private static object Read(ModelFile file) => Known.GetValue(file, f =>
    {
        try
        {
            return new Model(f.Bytes);
        }
        catch (ModelException e)
        {
            return e.Message;
        }
    });
}
