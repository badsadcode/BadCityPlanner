using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Turns parts of a world into groups, and groups into parts of a world.</summary>
public static class GroupOperations
{
    /// <summary>Loose ends of roads join a road that is this close.</summary>
    private const float JoinDistance = 3;

    /// <summary>
    /// Makes a group of objects, roads and areas. Anything else is left out, and so is the shape of the ground.
    /// </summary>
    public static Group ToGroup(this World world, IEnumerable<string> ids, string key, string name)
    {
        var chosen = ids.Distinct().Select(id => world.TryGet<Entity>(id, out var entity) ? entity : null).ToList();
        var (objects, roads, areas) = (chosen.OfType<WorldObject>().ToList(), chosen.OfType<Road>().ToList(), chosen.OfType<Area>().ToList());
        var nodes = roads.SelectMany(r => new[] { r.StartNode, r.EndNode }).Distinct().Select(world.Get<RoadNode>).ToList();
        var group = new Group { Key = key, Name = name };
        if (objects.Count + roads.Count + areas.Count == 0) return group;

        var outline = objects.SelectMany(o => Footprint.Of(o).Corners())
            .Concat(roads.SelectMany(r => world.CurveOf(r).Sample().Select(p => p.Flat()))).Concat(areas.SelectMany(a => a.Points)).ToList();
        // Whole metres, so that things that were on the grid stay on it.
        var middle = (outline.Aggregate(Vector2.Min) + outline.Aggregate(Vector2.Max)) / 2;
        middle = new(MathF.Round(middle.X), MathF.Round(middle.Y));
        var (ground, library) = (world.Ground, world.Info.Library);
        var level = ground.Height(middle);

        var newIds = NewIds(objects.Concat<Entity>(nodes).Concat(roads).Concat(areas));
        var newNodes = nodes.ToDictionary(n => n.Id, n => n with
        {
            Position = Rounded((n.Position - middle.Lift()) with { Y = ground.Carries(n.Position) ? 0 : n.Position.Y - level })
        });
        var bottom = areas.Select(a => a.Layer).DefaultIfEmpty(0).Min();
        return group with
        {
            Objects = [.. objects.Select(o => Renamed(o, newIds) with { Position = Rounded((o.Position - middle.Lift()) with { Y = HeightOf(o) }), Size = Rounded(o.Size) })],
            RoadNodes = [.. newNodes.Values.Select(n => Renamed(n, newIds))],
            Roads = [.. roads.Select(r => Renamed(r, newIds) with
            {
                StartNode = newIds[r.StartNode], EndNode = newIds[r.EndNode],
                StartHandle = r.StartHandle is { } start ? Rounded(start) : null, EndHandle = r.EndHandle is { } end ? Rounded(end) : null
            })],
            Areas =
            [
                .. areas.Select(a => Renamed(a, newIds) with
                {
                    Points = [.. a.Points.Select(p => Rounded((p - middle).Lift()).Flat())], Layer = a.Layer - bottom,
                    WaterLevel = library.IsLiquid(a.Surface) ? a.WaterLevel - world.LevelForWater(a.Points) : 0
                })
            ]
        };

        float HeightOf(WorldObject o)
        {
            if (!ground.Carries(o.Position) && DeckUnder(o.Position, roads, world.CurveOf) is var (road, t, above))
                return RoadCurve.Of(road, newNodes[road.StartNode].Position, newNodes[road.EndNode].Position).Point(t).Y + above;
            // Without its bridge, a thing comes down to the ground.
            return new WorldEdit(world).DeckUnder(o.Position) is not null && !ground.Carries(o.Position) ? 0 : o.Position.Y - ground.Height(o.Position);
        }
    }

    /// <summary>The entities of a group where they would go in a world, still with the IDs of the group and not joined to anything.</summary>
    public static Group At(this Group group, Ground ground, Library library, Vector2 position, float rotation)
    {
        var turn = Matrix4x4.CreateRotationY(float.DegreesToRadians(rotation));
        var level = ground.Height(position);
        // What stands on the ground in the group follows the ground here.
        var flat = new Ground([]);
        var oldNodes = group.RoadNodes.ToDictionary(n => n.Id, n => n.Position);
        var nodes = group.RoadNodes.ToDictionary(n => n.Id, n => n with
        {
            Position = flat.Carries(n.Position) ? ground.Drop(Placed(n.Position)) : Placed(n.Position) with { Y = level + n.Position.Y }
        });
        var roads = group.Roads.Select(r => r with
        {
            StartHandle = r.StartHandle is { } start ? Vector3.TransformNormal(start, turn) : null,
            EndHandle = r.EndHandle is { } end ? Vector3.TransformNormal(end, turn) : null
        }).ToImmutableArray();
        return group with
        {
            Objects = [.. group.Objects.Select(o =>
            {
                var at = Placed(o.Position);
                at.Y = DeckUnder(o.Position, group.Roads, r => RoadCurve.Of(r, oldNodes[r.StartNode], oldNodes[r.EndNode])) is var (road, t, above)
                    ? CurveOf(roads.First(r => r.Id == road.Id)).Point(t).Y + above : ground.Height(at) + o.Position.Y;
                return o with { Position = at, Rotation = ((o.Rotation + rotation) % 360 + 360) % 360 };
            })],
            RoadNodes = [.. group.RoadNodes.Select(n => nodes[n.Id])],
            Roads = roads,
            Areas = [.. group.Areas.Select(a =>
            {
                ImmutableArray<Vector2> points = [.. a.Points.Select(p => Placed(p.Lift()).Flat())];
                return a with { Points = points, WaterLevel = library.IsLiquid(a.Surface) ? points.Min(ground.Height) + a.WaterLevel : 0 };
            })]
        };

        Vector3 Placed(Vector3 p) => Vector3.Transform(p, turn) + position.Lift();
        RoadCurve CurveOf(Road r) => RoadCurve.Of(r, nodes[r.StartNode].Position, nodes[r.EndNode].Position);
    }

    /// <summary>
    /// Adds the content of a group to the world, as entities like any others. Loose ends of its roads join roads that
    /// are there, and its straight roads get junctions where they cross others.
    /// </summary>
    /// <param name="edit">The edit to add it to.</param>
    /// <param name="group">What to add.</param>
    /// <param name="position">Where its middle goes.</param>
    /// <param name="rotation">Degrees, counter-clockwise from above.</param>
    /// <param name="levelGround">Whether its ground roads, and types that need it, get level ground.</param>
    /// <returns>The IDs of the new entities, without junctions.</returns>
    public static List<string> PlaceGroup(this WorldEdit edit, Group group, Vector2 position, float rotation, bool levelGround)
    {
        var (ground, library) = (edit.Ground, edit.Info.Library);
        var placed = group.At(ground, library, position, rotation);
        var ids = NewIds(placed.Objects.Concat<Entity>(placed.Areas));
        var added = new List<string>();

        // Junctions become part of the roads that are there, so that blocks placed side by side share the road between them.
        // Loose ends reach further, and go first so that they cannot join their own group.
        var uses = placed.Roads.SelectMany(r => new[] { r.StartNode, r.EndNode }).CountBy(n => n).ToDictionary();
        foreach (var node in placed.RoadNodes.OrderBy(n => uses.GetValueOrDefault(n.Id) == 1 ? 0 : 1))
            ids[node.Id] = edit.NodeAt(node.Position, uses.GetValueOrDefault(node.Id) == 1 ? JoinDistance : 1, node.Position.Y);
        foreach (var road in placed.Roads)
        {
            var (start, end) = (ids[road.StartNode], ids[road.EndNode]);
            if (start == end) continue;
            List<string> built;
            if (road.StartHandle is null && road.EndHandle is null) built = edit.Connect(start, end, road);
            else
            {
                built = [EntityId.New<Road>()];
                edit.Put(road with { Id = built[0], StartNode = start, EndNode = end });
            }
            if (built.Count > 0) ids[road.Id] = built[0];
            added.AddRange(built);
        }

        var layer = edit.All<Area>().Select(a => a.Layer + 1).DefaultIfEmpty(0).Max();
        foreach (var area in placed.Areas) Add(area with { Layer = area.Layer + layer });
        foreach (var obj in placed.Objects) Add(obj);
        // Everything has its new ID now, so references can follow.
        foreach (var id in added)
        {
            var entity = edit.Get<Entity>(id);
            var properties = Referring(entity.Properties, r => ids.TryGetValue(r, out var renamed) ? renamed : edit.TryGet<Entity>(r, out _) ? r : "");
            if (properties != entity.Properties) edit.Put(entity with { Properties = properties });
        }

        if (levelGround) edit.LevelUnder(added.Where(id => edit.TryGet<Road>(id, out _) || edit.TryGet<WorldObject>(id, out var o) && library.FindObject(o.Type)?.LevelGround == true));
        return added;

        void Add(Entity entity)
        {
            var id = ids[entity.Id];
            edit.Put(entity with { Id = id });
            added.Add(id);
        }
    }

    /// <summary>The bridge or tunnel that something stands on, where along it, and how far above its surface.</summary>
    private static (Road Road, float T, float Above)? DeckUnder(Vector3 position, IEnumerable<Road> roads, Func<Road, RoadCurve> curveOf)
    {
        foreach (var road in roads.Where(r => !r.FollowsGround()))
        {
            var closest = curveOf(road).Closest(position);
            if (closest.Distance <= road.GetHalfDeck() && Math.Abs(closest.Point.Y - position.Y) < 1) return (road, closest.T, position.Y - closest.Point.Y);
        }
        return null;
    }

    /// <summary>To millimetres, like the files, so that a group is the same after it was saved and read.</summary>
    private static Vector3 Rounded(Vector3 v) => new(MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3));

    private static Dictionary<string, string> NewIds(IEnumerable<Entity> entities) => entities.ToDictionary(e => e.Id, e => e switch
    {
        WorldObject => EntityId.New<WorldObject>(), RoadNode => EntityId.New<RoadNode>(), Road => EntityId.New<Road>(), _ => EntityId.New<Area>()
    });

    /// <summary>With its new ID, and with references that point to others with a new ID.</summary>
    private static T Renamed<T>(T entity, Dictionary<string, string> ids) where T : Entity =>
        (T)(entity with { Id = ids[entity.Id], Properties = Referring(entity.Properties, r => ids.GetValueOrDefault(r, r)) });

    private static ImmutableSortedDictionary<string, PropertyValue> Referring(ImmutableSortedDictionary<string, PropertyValue> properties, Func<string, string> rename)
    {
        foreach (var (name, value) in properties)
            if (value is ReferenceValue { Id: not "" } reference) properties = properties.SetItem(name, new ReferenceValue(rename(reference.Id)));
        return properties;
    }
}
