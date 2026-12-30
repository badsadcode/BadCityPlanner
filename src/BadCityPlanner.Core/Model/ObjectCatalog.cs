using System.Collections.Immutable;
using System.Numerics;

namespace BadCityPlanner.Core.Model;

/// <summary>How the editor draws an object until a real model replaces it.</summary>
public enum ObjectShape { Box, Building, House, Tree, Palm, Bush, Rock, Streetlight, Marker }

public sealed record ObjectType(
    string Key, string DisplayName, string Category, ObjectShape Shape, Vector3 Size, string Color)
{
    public ImmutableSortedDictionary<string, PropertyValue> DefaultProperties { get; init; } =
        ImmutableSortedDictionary<string, PropertyValue>.Empty;

    public WorldObject Create(Vector3 position, float rotation = 0) => new()
    {
        Id = EntityId.New<WorldObject>(), Type = Key, Position = position, Rotation = rotation,
        Size = Size, Color = Color, Properties = DefaultProperties
    };
}

/// <summary>The object types that can be placed. Add a line here to get a new one in the palette.</summary>
public static class ObjectCatalog
{
    public const string Buildings = "Buildings";

    public static ImmutableArray<ObjectType> Types { get; } =
    [
        new("building.house", "House", Buildings, ObjectShape.House, new(10, 7, 12), "#d9a77f"),
        new("building.shop", "Shop", Buildings, ObjectShape.Building, new(14, 6, 12), "#5fb7b0"),
        new("building.apartments", "Apartments", Buildings, ObjectShape.Building, new(20, 24, 16), "#e08fa0"),
        new("building.tower", "Tower", Buildings, ObjectShape.Building, new(26, 70, 26), "#7f9cc9"),
        new("building.warehouse", "Warehouse", Buildings, ObjectShape.Box, new(34, 10, 22), "#9a9488"),

        new("nature.tree", "Tree", "Nature", ObjectShape.Tree, new(6, 9, 6), "#4f8f46"),
        new("nature.palm", "Palm", "Nature", ObjectShape.Palm, new(6, 11, 6), "#5fa653"),
        new("nature.bush", "Bush", "Nature", ObjectShape.Bush, new(2.4f, 1.6f, 2.4f), "#5b8c3e"),
        new("nature.rock", "Rock", "Nature", ObjectShape.Rock, new(3, 2, 3), "#8b8d90"),

        new("prop.streetlight", "Streetlight", "Props", ObjectShape.Streetlight, new(1.8f, 7, 0.6f), "#ffd27a"),
        new("prop.bench", "Bench", "Props", ObjectShape.Box, new(1.8f, 0.8f, 0.6f), "#8a5a35"),
        new("prop.generic", "Generic box", "Props", ObjectShape.Box, new(2, 2, 2), "#c0c0c0"),

        new("marker.spawn", "Spawn point", "Markers", ObjectShape.Marker, new(1, 2, 1), "#6fe08a"),
        new("marker.sound", "Sound area", "Markers", ObjectShape.Marker, new(1, 2, 1), "#6fb7ff")
        {
            DefaultProperties = ImmutableSortedDictionary<string, PropertyValue>.Empty
                .Add("radius", new NumberValue(20)).Add("sound", new TextValue(""))
        },
    ];

    private static readonly Dictionary<string, ObjectType> ByKey = Types.ToDictionary(t => t.Key);

    public static ObjectType? Find(string key) => ByKey.GetValueOrDefault(key);
}
