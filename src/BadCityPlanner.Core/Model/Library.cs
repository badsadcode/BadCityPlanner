using System.Collections.Immutable;
using System.Numerics;

namespace BadCityPlanner.Core.Model;

/// <summary>How the editor draws an object that has neither a model nor a building design.</summary>
public enum ObjectShape { Box, Building, House, Tree, Palm, Bush, Rock, Streetlight, Marker }

/// <summary>A kind of object that can be placed.</summary>
public sealed record ObjectType
{
    /// <summary>What objects refer to it by. It never changes, unlike the name.</summary>
    public required string Key { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Any word. Types with the same one are kept together in lists and exports.</summary>
    public string Category { get; init; } = "Other";
    public ObjectShape Shape { get; init; }
    public Vector3 Size { get; init; } = Vector3.One;
    public string Color { get; init; } = "#c0c0c0";
    /// <summary>Whether the ground is made level for it, as for a building.</summary>
    public bool LevelGround { get; init; }
    /// <summary>File name of its 3D model, or null to draw the shape. The model is stretched to the size.</summary>
    public string? Model { get; init; }
    /// <summary>Degrees that the model is turned before anything else, in steps of 90.</summary>
    public int ModelTurn { get; init; }
    /// <summary>How it is built, for a building that was designed in the editor. A model goes before it.</summary>
    public BuildingDesign? Building { get; init; }
    /// <summary>Custom properties that new objects start with.</summary>
    public ImmutableSortedDictionary<string, PropertyValue> Properties { get; init; } =
        ImmutableSortedDictionary<string, PropertyValue>.Empty;

    public WorldObject Create(Vector3 position, float rotation = 0) => new()
    {
        Id = EntityId.New<WorldObject>(), Type = Key, Position = position, Rotation = rotation,
        Size = Size, Color = Color, Properties = Properties
    };

    /// <summary>Like ==, which however takes equal properties for different ones when they were read separately.</summary>
    public bool SameAs(ObjectType other) => this == other with { Properties = Properties } && Properties.SequenceEqual(other.Properties);
}

/// <summary>What areas and roads are made of.</summary>
public sealed record SurfaceType
{
    public required string Key { get; init; }
    public string Name { get; init; } = "";
    public string Color { get; init; } = "#c0c0c0";
    /// <summary>Liquids stay level, and higher ground sticks out of them.</summary>
    public bool Liquid { get; init; }
    /// <summary>Key of the surface below a liquid that is the base ground of a world: the sand under a sea.</summary>
    public string? Bed { get; init; }
}

/// <summary>Settings that a new road starts with.</summary>
public sealed record RoadType
{
    public required string Key { get; init; }
    public string Name { get; init; } = "";
    public string Surface { get; init; } = "asphalt";
    public int Lanes { get; init; } = 2;
    public float LaneWidth { get; init; } = 3.5f;
    public float SidewalkWidth { get; init; }
    public bool OneWay { get; init; }
    public bool Lines { get; init; } = true;

    /// <summary>A road like this that is not connected to anything yet.</summary>
    public Road Create() => new()
    {
        Id = "", StartNode = "", EndNode = "", Surface = Surface, Lanes = Lanes, LaneWidth = LaneWidth,
        SidewalkWidth = SidewalkWidth, OneWay = OneWay, Lines = Lines
    };
}

/// <summary>The content of a .glb file.</summary>
public sealed class ModelFile(byte[] bytes)
{
    public byte[] Bytes { get; } = bytes;
    public bool SameAs(ModelFile other) => Bytes.AsSpan().SequenceEqual(other.Bytes);
}

/// <summary>
/// Everything a world can be built from. Each world has its own, so that it is complete in itself.
/// The editor knows no kinds of things apart from the ones in here.
/// </summary>
public sealed partial record Library
{
    // These are filled together with the lists, for quick lookups.
    private readonly Dictionary<string, ObjectType> _objects = [];
    private readonly Dictionary<string, SurfaceType> _surfaces = [];

    public ImmutableArray<ObjectType> Objects { get; init { field = value; _objects = ByKey(value, t => t.Key); } } = [];
    /// <summary>Where roads meet, later surfaces cover earlier ones.</summary>
    public ImmutableArray<SurfaceType> Surfaces { get; init { field = value; _surfaces = ByKey(value, t => t.Key); } } = [];
    public ImmutableArray<RoadType> Roads { get; init; } = [];
    public ImmutableArray<Group> Groups { get; init; } = [];
    /// <summary>The models that object types use, by file name.</summary>
    public ImmutableDictionary<string, ModelFile> Models { get; init; } =
        ImmutableDictionary.Create<string, ModelFile>(StringComparer.OrdinalIgnoreCase);

    public ObjectType? FindObject(string key) => _objects.GetValueOrDefault(key);
    public SurfaceType? FindSurface(string key) => _surfaces.GetValueOrDefault(key);
    public Group? FindGroup(string key) => Groups.FirstOrDefault(g => g.Key == key);
    /// <summary>Unknown surfaces are hot pink, so that mistakes are easy to spot.</summary>
    public SurfaceType SurfaceOf(string key) => FindSurface(key) ?? new SurfaceType { Key = key, Name = key, Color = "#ff00ff" };
    public bool IsLiquid(string surface) => FindSurface(surface)?.Liquid == true;

    /// <summary>Adds a model file. The name it got may differ, when another file has it already.</summary>
    public (Library Library, string Name) AddModel(string fileName, ModelFile file)
    {
        var name = fileName;
        for (var i = 2; Models.TryGetValue(name, out var existing); i++)
        {
            if (existing.SameAs(file)) return (this, name);
            name = $"{Path.GetFileNameWithoutExtension(fileName)}-{i}{Path.GetExtension(fileName)}";
        }
        return (this with { Models = Models.Add(name, file) }, name);
    }

    /// <summary>Adds everything from another library.</summary>
    /// <param name="other">Where to take it from.</param>
    /// <param name="replace">Which one wins when both have a type with the same key: the other one, or this one.</param>
    public Library Merge(Library other, bool replace)
    {
        var result = this;
        var objects = new List<ObjectType>();
        foreach (var type in other.Objects)
        {
            if (!replace && FindObject(type.Key) is not null) continue;
            var added = type;
            if (type.Model is not null && other.Models.TryGetValue(type.Model, out var file))
            {
                (result, var name) = result.AddModel(type.Model, file);
                added = type with { Model = name };
            }
            objects.Add(added);
        }
        return (result with
        {
            Objects = Combine(Objects, objects, t => t.Key, replace),
            Surfaces = Combine(Surfaces, other.Surfaces, t => t.Key, replace),
            Roads = Combine(Roads, other.Roads, t => t.Key, replace),
            Groups = Combine(Groups, other.Groups, t => t.Key, replace)
        }).WithoutUnusedModels();
    }

    public bool SameAs(Library other) =>
        Objects.Length == other.Objects.Length && Objects.Zip(other.Objects).All(p => p.First.SameAs(p.Second)) &&
        Surfaces.SequenceEqual(other.Surfaces) && Roads.SequenceEqual(other.Roads) &&
        Groups.Length == other.Groups.Length && Groups.Zip(other.Groups).All(p => p.First.SameAs(p.Second)) && Models.Count == other.Models.Count &&
        Models.All(m => other.Models.TryGetValue(m.Key, out var file) && file.SameAs(m.Value));

    public Library WithoutUnusedModels()
    {
        var used = Objects.Select(o => o.Model).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return this with { Models = Models.RemoveRange(Models.Keys.Where(m => !used.Contains(m))) };
    }

    private static ImmutableArray<T> Combine<T>(ImmutableArray<T> mine, IEnumerable<T> theirs, Func<T, string> key, bool replace)
    {
        var result = mine.ToList();
        foreach (var item in theirs)
        {
            var index = result.FindIndex(r => key(r) == key(item));
            if (index < 0) result.Add(item);
            else if (replace) result[index] = item;
        }
        return [.. result];
    }

    // The storage reports double keys. Here the first one simply wins.
    private static Dictionary<string, T> ByKey<T>(ImmutableArray<T> items, Func<T, string> key) =>
        items.DistinctBy(key).ToDictionary(key);
}
