using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;

namespace BadCityPlanner.Editor.Models;

/// <summary>Access to the parts of a binary glTF 2.0 file.</summary>
internal sealed class GlbReader
{
    private readonly byte[] _bytes;
    private readonly int _data, _dataLength;

    public JsonNode Json { get; }

    public GlbReader(byte[] bytes)
    {
        _bytes = bytes;
        if (bytes.Length < 20 || !bytes.AsSpan(0, 4).SequenceEqual("glTF"u8)) throw new ModelException("This is not a .glb file.");
        if (Int(4) != 2) throw new ModelException("This is an old kind of .glb file. Export it again as glTF 2.0.");
        var json = Int(12);
        Json = JsonNode.Parse(bytes.AsSpan(20, json))!;
        // The binary part may be missing, when there is nothing to put in it.
        if (28 + json <= bytes.Length) (_data, _dataLength) = (28 + json, Int(20 + json));
        if (_data + _dataLength > bytes.Length) throw new FormatException("The file ends too early");

        foreach (var required in Json["extensionsRequired"]?.AsArray().Select(e => (string)e!) ?? [])
            if (required.Contains("draco", StringComparison.OrdinalIgnoreCase) || required.Contains("meshopt", StringComparison.OrdinalIgnoreCase))
                throw new ModelException("The model is compressed. Export it again with compression switched off.");
            else if (required is not ("KHR_mesh_quantization" or "KHR_texture_transform" or "EXT_texture_webp" or "KHR_lights_punctual") && !required.StartsWith("KHR_materials_", StringComparison.Ordinal))
                throw new ModelException($"The model needs {required}, which the editor does not know.");
        if (List("buffers").Count > 1 || List("buffers").Any(b => b!["uri"] is not null) ||
            List("images").Any(i => i!["uri"] is { } uri && !((string)uri!).StartsWith("data:", StringComparison.Ordinal)))
            throw new ModelException("Parts of the model are in other files. Export it as one .glb file with everything included.");
    }

    public JsonArray List(string name) => Json[name] as JsonArray ?? [];

    /// <summary>Nodes at the top of the scene that the file wants to show.</summary>
    public IEnumerable<int> Roots()
    {
        if (List("scenes").Count > 0) return List("scenes")[(int?)Json["scene"] ?? 0]!["nodes"]?.AsArray().Select(n => (int)n!) ?? [];
        var children = List("nodes").SelectMany(n => ChildrenOf(n!)).ToHashSet();
        return Enumerable.Range(0, List("nodes").Count).Where(i => !children.Contains(i));
    }

    public static IEnumerable<int> ChildrenOf(JsonNode node) => node["children"]?.AsArray().Select(c => (int)c!) ?? [];

    /// <summary>Every mesh in the scene and where it is.</summary>
    public List<(JsonNode Mesh, Matrix4x4 Transform)> PlacedMeshes()
    {
        var result = new List<(JsonNode, Matrix4x4)>();
        var visited = new HashSet<int>();
        var todo = new Stack<(int Node, Matrix4x4 Parent)>(Roots().Select(r => (r, Matrix4x4.Identity)));
        while (todo.TryPop(out var next))
        {
            // Every node has one parent, so coming back to one means that they go round in circles.
            if (!visited.Add(next.Node)) throw new FormatException("A node is used twice");
            var node = List("nodes")[next.Node]!;
            var transform = TransformOf(node) * next.Parent;
            // A mesh with bones is where its bones are. At rest, that is where it was modelled.
            if (node["mesh"] is { } mesh) result.Add((List("meshes")[(int)mesh]!, node["skin"] is null ? transform : Matrix4x4.Identity));
            foreach (var child in ChildrenOf(node)) todo.Push((child, transform));
        }
        return result;
    }

    private static Matrix4x4 TransformOf(JsonNode node)
    {
        // Matrices are listed column by column for column vectors, which is what this type wants row by row.
        if (Values("matrix") is { } m) return new(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        var result = Matrix4x4.Identity;
        if (Values("scale") is { } s) result *= Matrix4x4.CreateScale(s[0], s[1], s[2]);
        if (Values("rotation") is { } r) result *= Matrix4x4.CreateFromQuaternion(new(r[0], r[1], r[2], r[3]));
        if (Values("translation") is { } t) result *= Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
        return result;

        float[]? Values(string name) => node[name]?.AsArray().Select(v => (float)v!).ToArray();
    }

    public int CountOf(int accessor) => (int)List("accessors")[accessor]!["count"]!;

    /// <summary>Reads numbers of any type. Missing fourth values, such as the alpha of a colour, become 1.</summary>
    /// <param name="accessor">Index of the accessor.</param>
    /// <param name="wanted">How many numbers to return per item.</param>
    /// <param name="whole">Return whole numbers, as the bits of an int.</param>
    public float[] Numbers(int accessor, int wanted, bool whole = false)
    {
        var info = List("accessors")[accessor]!;
        if (info["sparse"] is not null) throw new ModelException("The model uses sparse data, which the editor does not know.");
        var stored = (string)info["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, var other => throw new FormatException(other) };
        var kind = (int)info["componentType"]!;
        var width = kind switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        var normalized = (bool?)info["normalized"] ?? false;
        var count = (int)info["count"]!;
        // Every item takes up room in the file, so this also stops absurd counts.
        if (count < 0 || count > _bytes.Length) throw new FormatException("Impossible count");
        var result = new float[count * wanted];
        if (info["bufferView"] is null) return result;
        var view = List("bufferViews")[(int)info["bufferView"]!]!;
        var stride = (int?)view["byteStride"] ?? stored * width;
        var bytes = View((int)info["bufferView"]!)[((int?)info["byteOffset"] ?? 0)..];
        for (var i = 0; i < count; i++)
            for (var k = 0; k < wanted; k++)
                result[i * wanted + k] = k >= stored ? 1 : Read(bytes[(i * stride + k * width)..]);
        return result;

        float Read(ReadOnlySpan<byte> at)
        {
            if (whole)
                return BitConverter.Int32BitsToSingle(kind switch
                {
                    5121 => at[0], 5123 => BinaryPrimitives.ReadUInt16LittleEndian(at),
                    5125 => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(at)), _ => throw new FormatException("Bad index type")
                });
            return kind switch
            {
                5126 => BinaryPrimitives.ReadSingleLittleEndian(at),
                5120 => normalized ? Math.Max((sbyte)at[0] / 127f, -1) : (sbyte)at[0],
                5121 => normalized ? at[0] / 255f : at[0],
                5122 => BinaryPrimitives.ReadInt16LittleEndian(at) is var s && normalized ? Math.Max(s / 32767f, -1) : s,
                5123 => BinaryPrimitives.ReadUInt16LittleEndian(at) is var u && normalized ? u / 65535f : u,
                _ => throw new FormatException("Bad number type")
            };
        }
    }

    public ReadOnlySpan<byte> View(int index)
    {
        var view = List("bufferViews")[index]!;
        return _bytes.AsSpan(_data, _dataLength).Slice((int?)view["byteOffset"] ?? 0, (int)view["byteLength"]!);
    }

    public byte[] Image(int index)
    {
        var image = List("images")[index]!;
        if (image["bufferView"] is { } view) return View((int)view).ToArray();
        var uri = (string)image["uri"]!;
        return Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
    }

    /// <summary>The image behind a reference to a texture.</summary>
    public int? ImageOf(JsonNode? textureInfo)
    {
        if (textureInfo?["index"] is not { } index) return null;
        var texture = List("textures")[(int)index]!;
        return (int?)texture["extensions"]?["EXT_texture_webp"]?["source"] ?? (int?)texture["source"];
    }

    private int Int(int at) => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(_bytes.AsSpan(at)));
}
