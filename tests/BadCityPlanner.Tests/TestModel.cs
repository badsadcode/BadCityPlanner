using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace BadCityPlanner.Tests;

/// <summary>Small .glb files.</summary>
internal static class TestModel
{
    /// <summary>A box of 2 × 4 × 6 m whose lowest corner is at (10, 0, 0), below a node that is scaled by two.</summary>
    public static byte[] Box(string material = "Brick", string extra = "", string node = "\"scale\":[2,2,2]")
    {
        var corners = Enumerable.Range(0, 8).Select(i => new Vector3(5 + (i & 1), (i >> 1 & 1) * 2, (i >> 2) * 3)).ToArray();
        ushort[] indices = [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5];
        byte[] data = [.. MemoryMarshal.AsBytes<Vector3>(corners), .. MemoryMarshal.AsBytes<ushort>(indices)];
        return Pack($$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],
             "nodes":[{"name":"Root","children":[1],{{node}}},{"name":"Walls","mesh":0}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}],
             "materials":[{"name":"{{material}}","pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]} }],
             "accessors":[{"bufferView":0,"componentType":5126,"count":8,"type":"VEC3","min":[5,0,0],"max":[6,2,3]},{"bufferView":1,"componentType":5123,"count":36,"type":"SCALAR"}],
             "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":96},{"buffer":0,"byteOffset":96,"byteLength":72}],
             "buffers":[{"byteLength":{{data.Length}}}]{{extra}}}
            """, data);
    }

    public static byte[] Pack(string json, byte[] data)
    {
        var text = Encoding.UTF8.GetBytes(json.PadRight(json.Length + 3));
        text = text[..(text.Length / 4 * 4)];
        var result = new byte[28 + text.Length + data.Length];
        "glTF"u8.CopyTo(result);
        foreach (var (at, value) in new[] { (4, 2), (8, result.Length), (12, text.Length), (16, 0x4E4F534A), (20 + text.Length, data.Length), (24 + text.Length, 0x004E4942) })
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at), value);
        text.CopyTo(result, 20);
        data.CopyTo(result, 28 + text.Length);
        return result;
    }
}
