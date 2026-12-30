using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using BadCityPlanner.Core.Geometry;

namespace BadCityPlanner.Core.Model;

public sealed record WorldInfo
{
    public string Name { get; init; } = "Untitled world";
    /// <summary>What the ground is where no area covers it. A liquid means a sea at height zero, for islands.</summary>
    public string BaseSurface { get; init; } = "grass";
    /// <summary>Side of a save tile in metres.</summary>
    public int TileSize { get; init; } = 256;
    /// <summary>What the world is built from. Saved in files of its own.</summary>
    [JsonIgnore]
    public Library Library { get; init; } = Library.Standard;
}

/// <summary>
/// All entities by ID. Read it freely; change it only through
/// <see cref="Editing.EditHistory"/> so that every change can be undone.
/// </summary>
public sealed class World
{
    private readonly Dictionary<string, Entity> _entities = [];
    private Ground? _ground;

    public World(WorldInfo? info = null, IEnumerable<Entity>? entities = null)
    {
        Info = info ?? new WorldInfo();
        foreach (var entity in entities ?? []) _entities.Add(entity.Id, entity);
    }

    public WorldInfo Info { get; private set; }
    public IReadOnlyCollection<Entity> Entities => _entities.Values;
    /// <summary>The current shape of the ground.</summary>
    public Ground Ground => _ground ??= new Ground(All<TerrainTile>());

    /// <summary>Raised after entities or the world settings changed.</summary>
    public event Action? Changed;

    public bool TryGet<T>(string? id, [NotNullWhen(true)] out T? entity) where T : Entity
    {
        entity = id is not null && _entities.TryGetValue(id, out var found) ? found as T : null;
        return entity is not null;
    }

    public T Get<T>(string id) where T : Entity =>
        TryGet<T>(id, out var entity) ? entity : throw new KeyNotFoundException($"No {typeof(T).Name} with ID '{id}'");

    public IEnumerable<T> All<T>() where T : Entity => _entities.Values.OfType<T>();

    internal void Replace(IEnumerable<(string Id, Entity? Entity)> changes, WorldInfo? info)
    {
        Info = info ?? Info;
        foreach (var (id, entity) in changes)
        {
            if (entity is TerrainTile || TryGet<TerrainTile>(id, out _)) _ground = null;
            if (entity is null) _entities.Remove(id);
            else _entities[id] = entity;
        }
        Changed?.Invoke();
    }
}
