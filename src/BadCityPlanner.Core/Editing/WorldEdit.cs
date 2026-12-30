using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

public readonly record struct EntityChange(string Id, Entity? Before, Entity? After);

/// <summary>A finished, undoable change to the world.</summary>
public sealed record Edit(string Label, ImmutableArray<EntityChange> Changes)
{
    /// <summary>World settings before and after, or nulls when they did not change.</summary>
    public (WorldInfo? Before, WorldInfo? After) Info { get; init; }
    public bool IsEmpty => Changes.IsEmpty && Info.After is null;
}

/// <summary>
/// Collects changes without touching the world. Reads see the staged state, so operations
/// can build on each other, e.g. split a road and then connect to the new node.
/// </summary>
public sealed class WorldEdit(World world)
{
    private readonly Dictionary<string, Entity?> _staged = [];

    private Ground? _ground = world.Ground;

    public WorldInfo Info { get; set; } = world.Info;
    /// <summary>The shape of the ground including staged changes.</summary>
    public Ground Ground => _ground ??= new Ground(All<TerrainTile>());

    public bool TryGet<T>(string? id, [NotNullWhen(true)] out T? entity) where T : Entity
    {
        if (id is null || !_staged.TryGetValue(id, out var staged)) return world.TryGet(id, out entity);
        entity = staged as T;
        return entity is not null;
    }

    public T Get<T>(string id) where T : Entity =>
        TryGet<T>(id, out var entity) ? entity : throw new KeyNotFoundException($"No {typeof(T).Name} with ID '{id}'");

    /// <summary>A snapshot, so it is safe to edit while looping over it.</summary>
    public List<T> All<T>() where T : Entity =>
        world.All<T>().Where(e => !_staged.ContainsKey(e.Id)).Concat(_staged.Values.OfType<T>()).ToList();

    public void Put(Entity entity)
    {
        if (entity is TerrainTile) _ground = null;
        _staged[entity.Id] = entity;
    }

    public void Remove(string id)
    {
        if (TryGet<TerrainTile>(id, out _)) _ground = null;
        _staged[id] = null;
    }

    public Edit Build(string label) => new(label,
    [
        .. from change in _staged
           let before = world.TryGet<Entity>(change.Key, out var existing) ? existing : null
           where !Equals(before, change.Value)
           select new EntityChange(change.Key, before, change.Value)
    ]) { Info = Info == world.Info ? default : (world.Info, Info) };
}
