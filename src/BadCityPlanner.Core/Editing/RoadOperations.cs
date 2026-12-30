using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Edits that keep the road network connected: snapping, splitting and automatic junctions.</summary>
public static class RoadOperations
{
    /// <summary>Crossings closer to a node than this use that node instead of making a new one.</summary>
    private const float JunctionMergeDistance = 1f;

    public static RoadCurve CurveOf(this WorldEdit edit, Road road) => RoadCurve.Of(road,
        edit.Get<RoadNode>(road.StartNode).Position, edit.Get<RoadNode>(road.EndNode).Position);

    public static RoadCurve CurveOf(this World world, Road road) => RoadCurve.Of(road,
        world.Get<RoadNode>(road.StartNode).Position, world.Get<RoadNode>(road.EndNode).Position);

    /// <summary>
    /// Returns the node at a position: an existing one within the snap distance, a new one that
    /// splits the road under the position, or a new loose one.
    /// </summary>
    public static string NodeAt(this WorldEdit edit, Vector3 position, float snapDistance)
    {
        var node = edit.All<RoadNode>().MinBy(n => Vector2.DistanceSquared(n.Position.Flat(), position.Flat()));
        if (node is not null && Vector2.Distance(node.Position.Flat(), position.Flat()) <= snapDistance) return node.Id;

        var hit = edit.All<Road>()
            .Select(road => (Road: road, Hit: edit.CurveOf(road).Closest(position)))
            .Where(x => x.Hit.Distance <= Math.Max(snapDistance, x.Road.GetWidth() / 2))
            .OrderBy(x => x.Hit.Distance).FirstOrDefault();
        return hit.Road is null ? AddNode(edit, position) : edit.SplitRoad(hit.Road.Id, hit.Hit.T).NodeId;
    }

    /// <summary>The spot <see cref="NodeAt"/> would connect to, or null when nothing is close enough.</summary>
    public static Vector3? SnapPoint(World world, Vector3 position, float snapDistance)
    {
        var edit = new WorldEdit(world);
        var node = edit.Get<RoadNode>(edit.NodeAt(position, snapDistance));
        return node.Position.Flat() == position.Flat() ? null : node.Position;
    }

    /// <summary>
    /// Splits a road without changing its shape. The first half keeps the ID, so notes and
    /// references to the road stay valid. Splitting next to an end returns that end's node.
    /// </summary>
    public static (string NodeId, string? SecondRoadId) SplitRoad(this WorldEdit edit, string roadId, float t)
    {
        var road = edit.Get<Road>(roadId);
        var curve = edit.CurveOf(road);
        var middle = curve.Point(t);
        if (Vector3.Distance(middle, curve.P0) < JunctionMergeDistance) return (road.StartNode, null);
        if (Vector3.Distance(middle, curve.P3) < JunctionMergeDistance) return (road.EndNode, null);

        var nodeId = AddNode(edit, middle);
        var second = road with { Id = EntityId.New<Road>(), StartNode = nodeId };
        var first = road with { EndNode = nodeId };
        if (road.StartHandle is not null || road.EndHandle is not null)
        {
            var (a, b) = curve.Split(t);
            first = first with { StartHandle = a.P1 - a.P0, EndHandle = a.P2 - a.P3 };
            second = second with { StartHandle = b.P1 - b.P0, EndHandle = b.P2 - b.P3 };
        }
        edit.Put(first);
        edit.Put(second);
        return (nodeId, second.Id);
    }

    /// <summary>
    /// Builds a straight road between two nodes, with a junction wherever it crosses another road.
    /// <paramref name="style"/> supplies lanes, widths and so on; its ID and ends are ignored.
    /// Returns the IDs of the new roads.
    /// </summary>
    public static List<string> Connect(this WorldEdit edit, string fromId, string toId, Road style)
    {
        var built = new List<string>();
        if (fromId == toId) return built;
        Vector3 from = edit.Get<RoadNode>(fromId).Position, to = edit.Get<RoadNode>(toId).Position;

        var stops = new List<(float T, string NodeId)> { (0, fromId), (1, toId) };
        foreach (var road in edit.All<Road>())
        {
            var rest = road.Id;
            var consumed = 0f;
            foreach (var (curveT, lineT) in edit.CurveOf(road).Crossings(from, to))
            {
                // Earlier splits shortened the road, so convert t to what is left of it.
                var (nodeId, second) = edit.SplitRoad(rest, (curveT - consumed) / (1 - consumed));
                if (stops.All(s => s.NodeId != nodeId)) stops.Add((lineT, nodeId));
                if (second is null) continue;
                rest = second;
                consumed = curveT;
            }
        }

        stops.Sort((a, b) => a.T.CompareTo(b.T));
        foreach (var (a, b) in stops.Zip(stops.Skip(1)))
        {
            if (AreConnectedStraight(edit, a.NodeId, b.NodeId)) continue;
            var id = EntityId.New<Road>();
            built.Add(id);
            edit.Put(style with
            {
                Id = id, StartNode = a.NodeId, EndNode = b.NodeId, StartHandle = null, EndHandle = null
            });
        }
        return built;
    }

    private static bool AreConnectedStraight(WorldEdit edit, string a, string b) => edit.All<Road>().Any(r =>
        r.StartHandle is null && r.EndHandle is null &&
        (r.StartNode == a && r.EndNode == b || r.StartNode == b && r.EndNode == a));

    private static string AddNode(WorldEdit edit, Vector3 position)
    {
        var node = new RoadNode { Id = EntityId.New<RoadNode>(), Position = edit.Ground.Drop(position) };
        edit.Put(node);
        return node.Id;
    }
}
