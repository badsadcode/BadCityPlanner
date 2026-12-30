using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Edits that work on any mix of selected entities.</summary>
public static class EntityOperations
{
    /// <summary>
    /// Moves entities. They keep their height above the ground, roads take their nodes along,
    /// and attached notes follow their target.
    /// </summary>
    public static void Move(this WorldEdit edit, IEnumerable<string> ids, Vector3 delta)
    {
        var moving = ids.ToHashSet();
        foreach (var id in moving.ToList())
        {
            if (!edit.TryGet<Road>(id, out var road)) continue;
            moving.Add(road.StartNode);
            moving.Add(road.EndNode);
        }
        foreach (var note in edit.All<Note>())
            if (note.Target is not null && moving.Contains(note.Target)) moving.Add(note.Id);

        // Look everything up before moving anything: notes need to know where their target was.
        var ground = edit.Ground;
        var entities = moving.Select(id => edit.TryGet<Entity>(id, out var entity) ? entity : null).ToList();
        var objects = entities.OfType<WorldObject>().ToDictionary(o => o.Id);
        foreach (var entity in entities)
        {
            if (entity is null) continue;
            edit.Put(entity switch
            {
                WorldObject o => o with { Position = Follow(ground, o.Position, delta) },
                RoadNode n => n with { Position = Follow(ground, n.Position, delta) },
                Area a => a with { Points = [.. a.Points.Select(p => p + delta.Flat())] },
                Note { Target: { } target } n when objects.TryGetValue(target, out var o) =>
                    n with { Position = n.Position + Follow(ground, o.Position, delta) - o.Position },
                Note n => n with { Position = Follow(ground, n.Position, delta) },
                _ => entity
            });
        }
    }

    /// <summary>Turns each selected object around its own centre.</summary>
    public static void Rotate(this WorldEdit edit, IEnumerable<string> ids, float degrees)
    {
        foreach (var id in ids)
            if (edit.TryGet<WorldObject>(id, out var obj))
                edit.Put(obj with { Rotation = NormalizeDegrees(obj.Rotation + degrees) });
    }

    /// <summary>
    /// Deletes entities. Roads go with their nodes, nodes left without roads are cleaned up,
    /// and notes about deleted things stay behind as notes about the spot.
    /// </summary>
    public static void Delete(this WorldEdit edit, IEnumerable<string> ids)
    {
        var doomed = ids.ToHashSet();
        var roads = edit.All<Road>();
        var touchedNodes = new HashSet<string>();
        foreach (var road in roads)
        {
            if (!doomed.Contains(road.Id) && !doomed.Contains(road.StartNode) && !doomed.Contains(road.EndNode)) continue;
            doomed.Add(road.Id);
            touchedNodes.Add(road.StartNode);
            touchedNodes.Add(road.EndNode);
        }
        var usedNodes = roads.Where(r => !doomed.Contains(r.Id)).SelectMany(r => new[] { r.StartNode, r.EndNode }).ToHashSet();
        doomed.UnionWith(touchedNodes.Except(usedNodes));

        foreach (var note in edit.All<Note>())
            if (note.Target is not null && doomed.Contains(note.Target)) edit.Put(note with { Target = null });
        foreach (var id in doomed) edit.Remove(id);
    }

    /// <summary>Copies objects, areas and roads (with their nodes). Returns the IDs of the copies to select.</summary>
    public static List<string> Duplicate(this WorldEdit edit, IEnumerable<string> ids, Vector3 offset)
    {
        var copies = new List<string>();
        var nodeCopies = new Dictionary<string, string>();
        foreach (var id in ids)
        {
            if (!edit.TryGet<Entity>(id, out var entity)) continue;
            Entity? copy = entity switch
            {
                WorldObject o => o with { Id = EntityId.New<WorldObject>(), Position = Follow(edit.Ground, o.Position, offset) },
                Area a => a with { Id = EntityId.New<Area>(), Points = [.. a.Points.Select(p => p + offset.Flat())] },
                Road r => r with { Id = EntityId.New<Road>(), StartNode = CopyNode(r.StartNode), EndNode = CopyNode(r.EndNode) },
                _ => null
            };
            if (copy is null) continue;
            edit.Put(copy);
            copies.Add(copy.Id);
        }
        return copies;

        string CopyNode(string id)
        {
            if (nodeCopies.TryGetValue(id, out var copyId)) return copyId;
            var node = edit.Get<RoadNode>(id);
            var copy = node with { Id = EntityId.New<RoadNode>(), Position = Follow(edit.Ground, node.Position, offset) };
            edit.Put(copy);
            return nodeCopies[id] = copy.Id;
        }
    }

    private static Vector3 Follow(Ground ground, Vector3 position, Vector3 delta)
    {
        var moved = position + delta;
        return moved with { Y = moved.Y + ground.Height(moved) - ground.Height(position) };
    }

    private static float NormalizeDegrees(float degrees) => (degrees % 360 + 360) % 360;
}
