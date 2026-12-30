using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace BadCityPlanner.Core.Model;

/// <summary>
/// A piece of map to place again and again. Its entities look like those in a world, with these differences: they are
/// placed around 0, 0; heights are above the ground, or above the ground at 0, 0 for bridges and tunnels; and water
/// levels are above the lowest point of the outline. Their IDs only count inside the group.
/// </summary>
public sealed record Group
{
    /// <summary>What it is known by in files. It never changes, unlike the name.</summary>
    public required string Key { get; init; }
    public string Name { get; init; } = "";
    public ImmutableArray<WorldObject> Objects { get; init; } = [];
    public ImmutableArray<RoadNode> RoadNodes { get; init; } = [];
    public ImmutableArray<Road> Roads { get; init; } = [];
    public ImmutableArray<Area> Areas { get; init; } = [];

    [JsonIgnore]
    public IEnumerable<Entity> Entities => [.. Objects, .. RoadNodes, .. Roads, .. Areas];
    [JsonIgnore]
    public bool IsEmpty => Objects.IsEmpty && Roads.IsEmpty && Areas.IsEmpty;

    /// <summary>For people, such as "12 objects, 3 roads".</summary>
    public string Describe()
    {
        return string.Join(", ", new[] { Count(Objects.Length, "object"), Count(Roads.Length, "road"), Count(Areas.Length, "area") }.OfType<string>());

        static string? Count(int count, string what) => count switch { 0 => null, 1 => $"1 {what}", _ => $"{count} {what}s" };
    }

    /// <summary>Like ==, which however takes equal lists for different ones when they were read separately.</summary>
    public bool SameAs(Group other) => Key == other.Key && Name == other.Name && Entities.Count() == other.Entities.Count() &&
        Entities.Zip(other.Entities).All(p => AreSame(p.First, p.Second));

    private static bool AreSame(Entity a, Entity b)
    {
        if (!a.Properties.SequenceEqual(b.Properties)) return false;
        if (a is Area x && b is Area y)
        {
            if (!x.Points.SequenceEqual(y.Points)) return false;
            b = y with { Points = x.Points };
        }
        return a == b with { Properties = a.Properties };
    }
}
