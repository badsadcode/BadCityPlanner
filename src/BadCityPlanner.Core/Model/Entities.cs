using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Serialization;

namespace BadCityPlanner.Core.Model;

/// <summary>
/// Anything that lives in the world and has a stable ID.
/// Entities are immutable: an edit replaces the whole record, which is what makes undo simple.
/// Units are metres. X points east, Y points up, and north is -Z.
/// </summary>
public abstract record Entity
{
    // Who it is comes first in the files, custom properties last.
    [JsonPropertyOrder(-2)]
    public required string Id { get; init; }
    [JsonPropertyOrder(-1)]
    public string Name { get; init; } = "";
    [JsonPropertyOrder(1)]
    public ImmutableSortedDictionary<string, PropertyValue> Properties { get; init; } =
        ImmutableSortedDictionary<string, PropertyValue>.Empty;
}

/// <summary>A building, tree, prop or marker. Position is the centre of its base.</summary>
public sealed record WorldObject : Entity
{
    /// <summary>Key of an <see cref="ObjectType"/> in the library. Unknown types are kept and drawn as plain boxes.</summary>
    public required string Type { get; init; }
    public Vector3 Position { get; init; }
    /// <summary>Degrees around Y, counter-clockwise seen from above.</summary>
    public float Rotation { get; init; }
    public Vector3 Size { get; init; } = Vector3.One;
    public string Color { get; init; } = "#c0c0c0";
}

public sealed record RoadNode : Entity
{
    public Vector3 Position { get; init; }
}

/// <summary>
/// Ground roads follow the terrain between their nodes. Bridges and tunnels ignore it and follow
/// their own curve, height included.
/// </summary>
public enum RoadStructure { Ground, Bridge, Tunnel }

/// <summary>A connection between two road nodes: straight, or a cubic curve when it has handles.</summary>
public sealed record Road : Entity
{
    public required string StartNode { get; init; }
    public required string EndNode { get; init; }
    /// <summary>Curve handle relative to the start node. Null on both ends means a straight road.</summary>
    public Vector3? StartHandle { get; init; }
    /// <summary>Curve handle relative to the end node.</summary>
    public Vector3? EndHandle { get; init; }
    public int Lanes { get; init; } = 2;
    public float LaneWidth { get; init; } = 3.5f;
    public float SidewalkWidth { get; init; } = 2f;
    public bool OneWay { get; init; }
    /// <summary>Key of a <see cref="SurfaceType"/> in the library.</summary>
    public string Surface { get; init; } = "asphalt";
    /// <summary>Whether lines are painted between the lanes.</summary>
    public bool Lines { get; init; } = true;
    public RoadStructure Structure { get; init; }
    /// <summary>How far the middle of a bridge or tunnel is above the line between its ends. Negative dips.</summary>
    public float Arch { get; init; }

    public float GetWidth() => Lanes * LaneWidth;
    /// <summary>From the centre line to the outer edge of a bridge deck, or to the wall of a tunnel.</summary>
    public float GetHalfDeck() => GetWidth() / 2 + Math.Max(SidewalkWidth, 0.6f);
    public bool FollowsGround() => Structure == RoadStructure.Ground;
}

/// <summary>
/// A polygon painted on the ground, following its shape. Higher layers cover lower ones.
/// Liquids are the exception: they stay level, and ground above the water level sticks out.
/// </summary>
public sealed record Area : Entity
{
    /// <summary>Key of a <see cref="SurfaceType"/> in the library.</summary>
    public string Surface { get; init; } = "grass";
    public int Layer { get; init; }
    /// <summary>Height of the surface. Only used by liquids.</summary>
    public float WaterLevel { get; init; }
    /// <summary>Outline as X/Z pairs, without repeating the first point.</summary>
    public ImmutableArray<Vector2> Points { get; init; } = [];
}

public enum NoteStatus { Open, Done }

/// <summary>A to-do pinned to a spot or to another entity.</summary>
public sealed record Note : Entity
{
    public string Text { get; init; } = "";
    public string Author { get; init; } = "";
    public NoteStatus Status { get; init; }
    /// <summary>What was done about it, written by whoever closed it.</summary>
    public string Reply { get; init; } = "";
    public Vector3 Position { get; init; }
    /// <summary>ID of the entity this note is about, or null when it is about the spot itself.</summary>
    public string? Target { get; init; }
}

public static class EntityId
{
    // No vowels or look-alike characters: IDs get read aloud, typed and grepped.
    // No x either, because the editor's font draws "9x2" as "9×2".
    private const string Alphabet = "23456789bcdfghjkmnpqrstvwz";

    public static string New<T>() where T : Entity => $"{Prefix(typeof(T))}_{RandomPart()}";

    private static string Prefix(Type type) =>
        type == typeof(WorldObject) ? "obj" :
        type == typeof(RoadNode) ? "node" :
        type == typeof(Road) ? "road" :
        type == typeof(Area) ? "area" :
        type == typeof(Note) ? "note" :
        throw new ArgumentException($"No ID prefix for {type.Name}");

    private static string RandomPart() => string.Concat(
        System.Security.Cryptography.RandomNumberGenerator.GetItems<char>(Alphabet, 8));
}
