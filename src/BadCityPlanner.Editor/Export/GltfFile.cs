using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace BadCityPlanner.Editor.Export;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct MeshVertex(Vector3 Position, Vector3 Normal, Vector2 Uv);

/// <summary>Triangles of one material.</summary>
internal sealed class MeshPart
{
    private readonly Dictionary<MeshVertex, uint> _known = [];
    public List<MeshVertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];

    /// <summary>Adds a triangle and turns it so that its front looks the way its normals point.</summary>
    public void AddFacingNormal(MeshVertex a, MeshVertex b, MeshVertex c)
    {
        var front = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
        if (Vector3.Dot(front, a.Normal + b.Normal + c.Normal) < 0) Add(a, c, b);
        else Add(a, b, c);
    }

    /// <summary>Adds a triangle whose corners go counter-clockwise when you look at its front.</summary>
    public void Add(MeshVertex a, MeshVertex b, MeshVertex c)
    {
        uint ia = Index(a), ib = Index(b), ic = Index(c);
        if (ia != ib && ib != ic && ic != ia) Indices.AddRange([ia, ib, ic]);
    }

    private uint Index(MeshVertex vertex)
    {
        if (_known.TryGetValue(vertex, out var index)) return index;
        _known[vertex] = index = (uint)Vertices.Count;
        Vertices.Add(vertex);
        return index;
    }
}

/// <summary>Collects a scene and writes it as one binary glTF 2.0 file (.glb).</summary>
internal sealed class GltfFile
{
    private const uint Magic = 0x46546C67, JsonChunk = 0x4E4F534A, BinaryChunk = 0x004E4942;
    private const int Float = 5126, UnsignedInt = 5125, VertexData = 34962, IndexData = 34963;

    private readonly MemoryStream _data = new();
    private readonly JsonArray _nodes = [], _meshes = [], _materials = [], _accessors = [], _views = [], _textures = [], _images = [];
    private readonly Dictionary<string, int> _materialIndex = [];

    /// <summary>Returns a material by name, adding it when it is new.</summary>
    /// <param name="name">Unique name.</param>
    /// <param name="color">Colour as on screen (sRGB).</param>
    /// <param name="glows">Whether it shines by itself.</param>
    /// <param name="twoSided">Whether its back is visible.</param>
    /// <param name="roughness">0 is a mirror, 1 is chalk.</param>
    /// <param name="texture">Texture that the colour is multiplied with.</param>
    public int Material(string name, Vector3 color, bool glows = false, bool twoSided = false, float roughness = 0.95f, int? texture = null)
    {
        if (_materialIndex.TryGetValue(name, out var index)) return index;
        var linear = Linear(color);
        var surface = new JsonObject
        {
            ["baseColorFactor"] = new JsonArray(linear.X, linear.Y, linear.Z, 1), ["metallicFactor"] = 0, ["roughnessFactor"] = roughness
        };
        if (texture is not null) surface["baseColorTexture"] = new JsonObject { ["index"] = texture };
        var material = new JsonObject { ["name"] = name, ["pbrMetallicRoughness"] = surface };
        if (glows) material["emissiveFactor"] = Numbers(linear);
        if (twoSided) material["doubleSided"] = true;
        return _materialIndex[name] = Append(_materials, material);
    }

    /// <summary>Adds a repeating square texture.</summary>
    public int Texture(string name, int size, Func<int, int, Vector3> pixel)
    {
        var view = AddView(Png(size, pixel), null);
        Append(_images, new JsonObject { ["name"] = name, ["mimeType"] = "image/png", ["bufferView"] = view });
        return Append(_textures, new JsonObject { ["name"] = name, ["source"] = _images.Count - 1 });
    }

    /// <summary>Returns null when there is nothing to show.</summary>
    public int? Mesh(string name, IEnumerable<(int Material, MeshPart Part)> parts)
    {
        var primitives = new JsonArray();
        foreach (var (material, part) in parts)
        {
            if (part.Indices.Count == 0) continue;
            var positions = part.Vertices.Select(v => v.Position).ToArray();
            var attributes = new JsonObject
            {
                ["POSITION"] = AddAccessor(positions, "VEC3", (positions.Aggregate(Vector3.Min), positions.Aggregate(Vector3.Max))),
                ["NORMAL"] = AddAccessor(part.Vertices.Select(v => v.Normal).ToArray(), "VEC3")
            };
            if (part.Vertices.Any(v => v.Uv != default)) attributes["TEXCOORD_0"] = AddAccessor(part.Vertices.Select(v => v.Uv).ToArray(), "VEC2");
            var indices = Append(_accessors, new JsonObject
            {
                ["bufferView"] = AddView(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(part.Indices)), IndexData),
                ["componentType"] = UnsignedInt, ["count"] = part.Indices.Count, ["type"] = "SCALAR"
            });
            primitives.Add(new JsonObject { ["attributes"] = attributes, ["indices"] = indices, ["material"] = material });
        }
        return primitives.Count == 0 ? null : Append(_meshes, new JsonObject { ["name"] = name, ["primitives"] = primitives });
    }

    /// <param name="name">Name shown in the engine.</param>
    /// <param name="mesh">What it looks like, if anything.</param>
    /// <param name="position">Relative to its parent.</param>
    /// <param name="rotation">Degrees around Y.</param>
    /// <param name="extras">Custom data for scripts in the engine.</param>
    /// <param name="children">Nodes below it.</param>
    public int Node(string name, int? mesh = null, Vector3 position = default, float rotation = 0, JsonNode? extras = null, List<int>? children = null)
    {
        var node = new JsonObject { ["name"] = name };
        if (mesh is not null) node["mesh"] = mesh;
        if (position != default) node["translation"] = Numbers(position);
        if (rotation != 0)
        {
            var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(rotation));
            node["rotation"] = new JsonArray(q.X, q.Y, q.Z, q.W);
        }
        if (children is { Count: > 0 }) node["children"] = Numbers(children);
        if (extras is not null) node["extras"] = extras;
        return Append(_nodes, node);
    }

    public void Write(Stream output, string sceneName, List<int> roots)
    {
        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Bad City Planner" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["name"] = sceneName, ["nodes"] = Numbers(roots) }),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = _data.Length })
        };
        // glTF does not allow empty lists.
        foreach (var (key, list) in new[]
                 {
                     ("nodes", _nodes), ("meshes", _meshes), ("materials", _materials), ("textures", _textures),
                     ("images", _images), ("accessors", _accessors), ("bufferViews", _views)
                 })
            if (list.Count > 0) root[key] = list;

        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        var padding = -json.Length & 3;
        WriteNumbers(Magic, 2, checked((uint)(12 + 8 + json.Length + padding + 8 + _data.Length)));
        WriteNumbers((uint)(json.Length + padding), JsonChunk);
        output.Write(json);
        output.Write("   "u8[..padding]);
        WriteNumbers((uint)_data.Length, BinaryChunk);
        _data.WriteTo(output);

        void WriteNumbers(params ReadOnlySpan<uint> numbers)
        {
            Span<byte> bytes = stackalloc byte[4];
            foreach (var number in numbers)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, number);
                output.Write(bytes);
            }
        }
    }

    private int AddAccessor<T>(T[] values, string type, (Vector3 Min, Vector3 Max)? range = null) where T : unmanaged
    {
        var accessor = new JsonObject
        {
            ["bufferView"] = AddView(MemoryMarshal.AsBytes(values.AsSpan()), VertexData),
            ["componentType"] = Float, ["count"] = values.Length, ["type"] = type
        };
        if (range is var (min, max)) (accessor["min"], accessor["max"]) = (Numbers(min), Numbers(max));
        return Append(_accessors, accessor);
    }

    private int AddView(ReadOnlySpan<byte> bytes, int? target)
    {
        var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = _data.Length, ["byteLength"] = bytes.Length };
        if (target is not null) view["target"] = target;
        _data.Write(bytes);
        while (_data.Length % 4 != 0) _data.WriteByte(0);
        return Append(_views, view);
    }

    private static int Append(JsonArray list, JsonNode item)
    {
        list.Add(item);
        return list.Count - 1;
    }

    private static JsonArray Numbers(Vector3 v) => new(v.X, v.Y, v.Z);
    private static JsonArray Numbers(List<int> list) => new([.. list.Select(i => (JsonNode)i)]);

    private static Vector3 Linear(Vector3 color)
    {
        return new(One(color.X), One(color.Y), One(color.Z));
        static float One(float c) => Math.Clamp(c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f), 0, 1);
    }

    private static byte[] Png(int size, Func<int, int, Vector3> pixel)
    {
        using var rows = new MemoryStream();
        using (var zip = new ZLibStream(rows, CompressionLevel.SmallestSize, leaveOpen: true))
            for (var y = 0; y < size; y++)
            {
                zip.WriteByte(0);
                for (var x = 0; x < size; x++)
                {
                    var color = pixel(x, y) * 255;
                    zip.Write([(byte)color.X, (byte)color.Y, (byte)color.Z]);
                }
            }
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, size);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), size);
        (header[8], header[9]) = (8, 2); // 8 bits per channel, RGB
        Chunk("IHDR"u8, header);
        Chunk("IDAT"u8, rows.ToArray());
        Chunk("IEND"u8, []);
        return png.ToArray();

        void Chunk(ReadOnlySpan<byte> type, byte[] content)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
            png.Write(number);
            png.Write(type);
            png.Write(content);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc([.. type, .. content]));
            png.Write(number);
        }

        static uint Crc(byte[] bytes)
        {
            var crc = uint.MaxValue;
            foreach (var b in bytes)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++) crc = crc >> 1 ^ ((crc & 1) * 0xEDB88320);
            }
            return ~crc;
        }
    }
}
