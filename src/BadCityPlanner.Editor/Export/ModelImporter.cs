using System.Text.Json.Nodes;
using BadCityPlanner.Editor.Models;

namespace BadCityPlanner.Editor.Export;

/// <summary>
/// Copies a model into the file that is being written. Parts that are shared stay shared: each mesh, material
/// and texture is copied once, when something first needs it. Animations, bones, lights and cameras stay behind.
/// </summary>
internal sealed class ModelImporter(GltfFile file, GlbReader source)
{
    /// <summary>Where each part of the source ended up, by the name of its list and its place in it.</summary>
    private readonly Dictionary<(string List, int Index), int> _copied = [];
    /// <summary>Meshes with bones are not where their node is, so they go to the top.</summary>
    private readonly List<int> _loose = [];

    /// <summary>Adds one more copy of the nodes and returns the topmost ones.</summary>
    public List<int> AddNodes()
    {
        _loose.Clear();
        var nodes = source.Roots().Select(CopyNode).OfType<int>().ToList();
        return [.. nodes, .. _loose];
    }

    /// <summary>Returns null when there is nothing to see at or below a node.</summary>
    private int? CopyNode(int index)
    {
        var original = source.List("nodes")[index]!;
        var children = GlbReader.ChildrenOf(original).Select(CopyNode).OfType<int>().ToList();
        var mesh = original["mesh"] is { } m ? CopyMesh((int)m) : null;
        var name = (string?)original["name"] ?? "Part";
        if (mesh is not null && original["skin"] is not null)
        {
            _loose.Add(file.Node(name, mesh));
            mesh = null;
        }
        if (mesh is null && children.Count == 0) return null;
        var node = file.Node(name, mesh, children: children);
        foreach (var key in new[] { "matrix", "translation", "rotation", "scale" })
            if (original[key] is { } value) file.Nodes[node]![key] = value.DeepClone();
        return node;
    }

    private int? CopyMesh(int index)
    {
        if (_copied.TryGetValue(("meshes", index), out var known)) return known;
        var parts = new JsonArray();
        foreach (var original in source.List("meshes")[index]!["primitives"]!.AsArray())
        {
            if (original!["attributes"]!["POSITION"] is null) continue;
            var attributes = new JsonObject();
            foreach (var (name, accessor) in original["attributes"]!.AsObject())
                if (name is "POSITION" or "NORMAL" or "TANGENT" || name.StartsWith("TEXCOORD_", StringComparison.Ordinal) || name.StartsWith("COLOR_", StringComparison.Ordinal))
                    attributes[name] = CopyAccessor((int)accessor!);
            var part = new JsonObject { ["attributes"] = attributes };
            if (original["indices"] is { } indices) part["indices"] = CopyAccessor((int)indices);
            if (original["material"] is { } material) part["material"] = CopyMaterial((int)material);
            if (original["mode"] is { } mode) part["mode"] = mode.DeepClone();
            parts.Add(part);
        }
        return parts.Count == 0 ? null : Copy("meshes", index, file.Meshes, mesh =>
        {
            mesh["primitives"] = parts;
            // The strengths of shape keys, which are not copied.
            mesh.Remove("weights");
        });
    }

    private int CopyMaterial(int index) => Copy("materials", index, file.Materials, material =>
    {
        material["name"] = file.FreeMaterialName((string?)material["name"] ?? "Material");
        KeepExtensions(material, name => name.StartsWith("KHR_materials_", StringComparison.Ordinal));
        CopyTextures(material);
    });

    /// <summary>Every reference to a texture, at any depth, is an object called "…Texture" with an index.</summary>
    private void CopyTextures(JsonObject parent)
    {
        foreach (var (name, value) in parent.ToList())
        {
            if (value is not JsonObject child) continue;
            if (name.EndsWith("Texture", StringComparison.Ordinal) && child["index"] is { } texture)
            {
                child["index"] = CopyTexture((int)texture);
                KeepExtensions(child, extension => extension == "KHR_texture_transform");
            }
            else CopyTextures(child);
        }
    }

    private int CopyTexture(int index) => Copy("textures", index, file.Textures, texture =>
    {
        KeepExtensions(texture, name => name == "EXT_texture_webp");
        if (texture["sampler"] is { } sampler) texture["sampler"] = Copy("samplers", (int)sampler, file.Samplers, _ => { });
        if (texture["source"] is { } image) texture["source"] = CopyImage((int)image);
        if (texture["extensions"]?["EXT_texture_webp"] is JsonObject webp) webp["source"] = CopyImage((int)webp["source"]!);
    });

    private int CopyImage(int index) => Copy("images", index, file.Images, image =>
    {
        if (image["bufferView"] is { } view) image["bufferView"] = CopyView((int)view);
    });

    private int CopyAccessor(int index) => Copy("accessors", index, file.Accessors, accessor =>
    {
        if (accessor["bufferView"] is { } view) accessor["bufferView"] = CopyView((int)view);
        // Only then may positions be anything but floats.
        if ((int)accessor["componentType"]! != 5126 && source.List("extensionsUsed").Any(e => (string?)e == "KHR_mesh_quantization"))
            file.UseExtension("KHR_mesh_quantization", required: true);
    });

    private int CopyView(int index) => Copy("bufferViews", index, file.Views, view => view["byteOffset"] = file.AppendData(source.View(index)));

    private void KeepExtensions(JsonObject owner, Func<string, bool> isKnown)
    {
        if (owner["extensions"] is not JsonObject extensions) return;
        foreach (var name in extensions.Select(e => e.Key).ToList())
            if (isKnown(name)) file.UseExtension(name, required: source.List("extensionsRequired").Any(e => (string?)e == name));
            else extensions.Remove(name);
        if (extensions.Count == 0) owner.Remove("extensions");
    }

    private int Copy(string list, int index, JsonArray target, Action<JsonObject> adjust)
    {
        if (_copied.TryGetValue((list, index), out var known)) return known;
        var copy = source.List(list)[index]!.DeepClone().AsObject();
        adjust(copy);
        target.Add(copy);
        return _copied[(list, index)] = target.Count - 1;
    }
}
