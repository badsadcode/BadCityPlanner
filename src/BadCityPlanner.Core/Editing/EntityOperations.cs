using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Edits that work on any mix of selected entities.</summary>
public static class EntityOperations
{
    /// <summary>
    /// Moves entities. They keep their height above the ground, unless they are part of a bridge or
    /// tunnel or stand in one. Roads take their nodes along, and attached notes follow their target.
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
        var entities = moving.Select(id => edit.TryGet<Entity>(id, out var entity) ? entity : null).ToList();
        var destinations = entities.OfType<WorldObject>().ToDictionary(o => o.Id, o => (From: o.Position, To: Follow(edit, o, delta)));
        foreach (var entity in entities)
        {
            if (entity is null) continue;
            edit.Put(entity switch
            {
                WorldObject o => o with { Position = destinations[o.Id].To },
                RoadNode n => n with { Position = Follow(edit, n, delta) },
                Area a => a with { Points = [.. a.Points.Select(p => p + delta.Flat())] },
                Note { Target: { } target } n when destinations.TryGetValue(target, out var move) =>
                    n with { Position = n.Position + move.To - move.From },
                Note n => n with { Position = FollowGround(edit.Ground, n.Position, delta) },
                _ => entity
            });
        }
    }

    /// <summary>
    /// Raises entities, or lowers them with a negative amount. For roads this moves the ends of bridges
    /// and tunnels; ground roads are where the ground is.
    /// </summary>
    public static void Lift(this WorldEdit edit, IEnumerable<string> ids, float metres)
    {
        var up = new Vector3(0, metres, 0);
        var lifted = ids.ToHashSet();
        foreach (var id in lifted.ToList())
            if (edit.TryGet<Road>(id, out var road) && !road.FollowsGround()) lifted.UnionWith([road.StartNode, road.EndNode]);
        foreach (var note in edit.All<Note>())
            if (note.Target is not null && lifted.Contains(note.Target)) lifted.Add(note.Id);

        var grounded = edit.All<Road>().Where(r => r.FollowsGround()).SelectMany(r => new[] { r.StartNode, r.EndNode }).ToHashSet();
        foreach (var id in lifted.Except(grounded))
        {
            if (!edit.TryGet<Entity>(id, out var entity)) continue;
            edit.Put(entity switch
            {
                WorldObject o => o with { Position = o.Position + up },
                RoadNode n => n with { Position = n.Position + up },
                Note n => n with { Position = n.Position + up },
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
                WorldObject o => o with { Id = EntityId.New<WorldObject>(), Position = Follow(edit, o, offset) },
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
            var copy = node with { Id = EntityId.New<RoadNode>(), Position = Follow(edit, node, offset) };
            edit.Put(copy);
            return nodeCopies[id] = copy.Id;
        }
    }

    private static Vector3 Follow(WorldEdit edit, WorldObject obj, Vector3 delta) =>
        edit.DeckUnder(obj.Position) is null ? FollowGround(edit.Ground, obj.Position, delta) : obj.Position + delta;

    private static Vector3 Follow(WorldEdit edit, RoadNode node, Vector3 delta) =>
        edit.Ground.Carries(node.Position) ? FollowGround(edit.Ground, node.Position, delta) : node.Position + delta;

    private static Vector3 FollowGround(Ground ground, Vector3 position, Vector3 delta)
    {
        var moved = position + delta;
        return moved with { Y = moved.Y + ground.Height(moved) - ground.Height(position) };
    }

    private static float NormalizeDegrees(float degrees) => (degrees % 360 + 360) % 360;
}
