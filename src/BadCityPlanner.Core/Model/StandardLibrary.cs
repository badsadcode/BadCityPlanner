using System.Collections.Immutable;
using System.Numerics;

namespace BadCityPlanner.Core.Model;

public sealed partial record Library
{
    /// <summary>What new worlds start with. Nothing in it is special: all of it can be changed or deleted.</summary>
    public static Library Standard { get; } = new()
    {
        Objects =
        [
            Building("building.house", "House", ObjectShape.House, new(10, 7, 12), "#d9a77f"),
            Building("building.shop", "Shop", ObjectShape.Building, new(14, 6, 12), "#5fb7b0"),
            Building("building.apartments", "Apartments", ObjectShape.Building, new(20, 24, 16), "#e08fa0"),
            Building("building.tower", "Tower", ObjectShape.Building, new(26, 70, 26), "#7f9cc9"),
            Building("building.warehouse", "Warehouse", ObjectShape.Box, new(34, 10, 22), "#9a9488"),

            Object("nature.tree", "Tree", "Nature", ObjectShape.Tree, new(6, 9, 6), "#4f8f46"),
            Object("nature.palm", "Palm", "Nature", ObjectShape.Palm, new(6, 11, 6), "#5fa653"),
            Object("nature.bush", "Bush", "Nature", ObjectShape.Bush, new(2.4f, 1.6f, 2.4f), "#5b8c3e"),
            Object("nature.rock", "Rock", "Nature", ObjectShape.Rock, new(3, 2, 3), "#8b8d90"),

            Object("prop.streetlight", "Streetlight", "Props", ObjectShape.Streetlight, new(1.8f, 7, 0.6f), "#ffd27a"),
            Object("prop.bench", "Bench", "Props", ObjectShape.Box, new(1.8f, 0.8f, 0.6f), "#8a5a35"),
            Object("prop.generic", "Generic box", "Props", ObjectShape.Box, new(2, 2, 2), "#c0c0c0"),

            Object("marker.spawn", "Spawn point", "Markers", ObjectShape.Marker, new(1, 2, 1), "#6fe08a"),
            Object("marker.sound", "Sound area", "Markers", ObjectShape.Marker, new(1, 2, 1), "#6fb7ff") with
            {
                Properties = ImmutableSortedDictionary<string, PropertyValue>.Empty
                    .Add("radius", new NumberValue(20)).Add("sound", new TextValue(""))
            }
        ],
        Surfaces =
        [
            new() { Key = "grass", Name = "Grass", Color = "#669957" },
            new() { Key = "sand", Name = "Sand", Color = "#ebd19e" },
            new() { Key = "concrete", Name = "Concrete", Color = "#9e9ea3" },
            new() { Key = "dirt", Name = "Dirt", Color = "#8f7052" },
            new() { Key = "water", Name = "Water", Color = "#2185a8", Liquid = true, Bed = "sand" },
            new() { Key = "asphalt", Name = "Asphalt", Color = "#363640" }
        ],
        Roads =
        [
            new() { Key = "street", Name = "Street", SidewalkWidth = 2 },
            new() { Key = "avenue", Name = "Avenue", Lanes = 4, SidewalkWidth = 2 },
            new() { Key = "highway", Name = "Highway", Lanes = 6 },
            new() { Key = "one-way-street", Name = "One-way street", SidewalkWidth = 2, OneWay = true },
            new() { Key = "country-road", Name = "Country road" },
            new() { Key = "dirt-track", Name = "Dirt track", Lanes = 1, Surface = "dirt", Lines = false }
        ]
    };

    private static ObjectType Object(string key, string name, string category, ObjectShape shape, Vector3 size, string color) =>
        new() { Key = key, Name = name, Category = category, Shape = shape, Size = size, Color = color };

    private static ObjectType Building(string key, string name, ObjectShape shape, Vector3 size, string color) =>
        Object(key, name, "Buildings", shape, size, color) with { LevelGround = true };
}
