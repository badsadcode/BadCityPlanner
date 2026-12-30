using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>Edits that keep the road network connected: snapping, splitting and automatic junctions.</summary>
public static class RoadOperations
{
    /// <summary>Crossings closer to a node than this use that node instead of making a new one.</summary>
    private const float JunctionMergeDistance = 1f;

    /// <summary>Roads further apart in height than this pass over each other instead of meeting.</summary>
    public const float Clearance = 3f;

    public static RoadCurve CurveOf(this WorldEdit edit, Road road) => RoadCurve.Of(road,
        edit.Get<RoadNode>(road.StartNode).Position, edit.Get<RoadNode>(road.EndNode).Position);

    public static RoadCurve CurveOf(this World world, Road road) => RoadCurve.Of(road,
        world.Get<RoadNode>(road.StartNode).Position, world.Get<RoadNode>(road.EndNode).Position);

    /// <summary>
    /// Returns the node at a position: an existing one within the snap distance, a new one that
    /// splits the road under the position, or a new loose one.
    /// </summary>
    /// <param name="edit">The edit that receives the new node.</param>
    /// <param name="position">Where to look. Its height is ignored; see <paramref name="height"/>.</param>
    /// <param name="snapDistance">How far away an existing node or road may be.</param>
    /// <param name="height">Level to look at, or null for the ground. Roads far above or below it are ignored.</param>
    public static string NodeAt(this WorldEdit edit, Vector3 position, float snapDistance, float? height = null)
    {
        position.Y = height ?? edit.Ground.Height(position);
        var node = edit.All<RoadNode>().Where(n => Math.Abs(n.Position.Y - position.Y) < Clearance).MinBy(n => Vector2.DistanceSquared(n.Position.Flat(), position.Flat()));
        if (node is not null && Vector2.Distance(node.Position.Flat(), position.Flat()) <= snapDistance) return node.Id;

        var hit = edit.All<Road>()
            .Select(road => (Road: road, Hit: edit.CurveOf(road).Closest(position)))
            .Where(x => x.Hit.Distance <= Math.Max(snapDistance, x.Road.GetWidth() / 2)
                        && Math.Abs(HeightOf(edit, x.Road, x.Hit.Point) - position.Y) < Clearance)
            .OrderBy(x => x.Hit.Distance).FirstOrDefault();
        return hit.Road is null ? AddNode(edit, position) : edit.SplitRoad(hit.Road.Id, hit.Hit.T).NodeId;
    }

    /// <summary>Height of the road surface at a point of the road's curve.</summary>
    private static float HeightOf(WorldEdit edit, Road road, Vector3 onCurve) =>
        road.FollowsGround() ? edit.Ground.Height(onCurve) : onCurve.Y;

    /// <summary>The spot <see cref="NodeAt"/> would connect to, or null when nothing is close enough.</summary>
    public static Vector3? SnapPoint(World world, Vector3 position, float snapDistance)
    {
        var edit = new WorldEdit(world);
        var node = edit.Get<RoadNode>(edit.NodeAt(position, snapDistance, position.Y));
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

        var nodeId = AddNode(edit, middle with { Y = HeightOf(edit, road, middle) });
        var second = road with { Id = EntityId.New<Road>(), StartNode = nodeId };
        var first = road with { EndNode = nodeId };
        if (road.StartHandle is not null || road.EndHandle is not null || road.Arch != 0)
        {
            var (a, b) = curve.Split(t);
            first = Shaped(first, a);
            second = Shaped(second, b);
        }
        edit.Put(first);
        edit.Put(second);
        return (nodeId, second.Id);
    }

    /// <summary>
    /// Builds a straight road between two nodes, with a junction wherever it crosses another road
    /// at about the same height. Where there is a straight road already, it is used instead of doubled.
    /// <paramref name="style"/> supplies lanes, widths and so on; its ID and ends are ignored.
    /// Returns the IDs of the new roads.
    /// </summary>
    public static List<string> Connect(this WorldEdit edit, string fromId, string toId, Road style)
    {
        var built = new List<string>();
        if (fromId == toId) return built;
        Vector3 from = edit.Get<RoadNode>(fromId).Position, to = edit.Get<RoadNode>(toId).Position;
        style = style with { StartHandle = null, EndHandle = null, Arch = style.FollowsGround() ? 0 : style.Arch };
        var line = RoadCurve.Of(style, from, to);

        var stops = new List<(float T, string NodeId)> { (0, fromId), (1, toId) };
        foreach (var road in edit.All<Road>())
        {
            var rest = road.Id;
            var consumed = 0f;
            var other = edit.CurveOf(road);
            foreach (var (curveT, lineT) in other.Crossings(from, to))
            {
                var gap = HeightOf(edit, road, other.Point(curveT)) - HeightOf(edit, style, line.Point(lineT));
                if (Math.Abs(gap) >= Clearance) continue;
                // Earlier splits shortened the road, so convert t to what is left of it.
                var (nodeId, second) = edit.SplitRoad(rest, (curveT - consumed) / (1 - consumed));
                if (stops.All(s => s.NodeId != nodeId)) stops.Add((lineT, nodeId));
                if (second is null) continue;
                rest = second;
                consumed = curveT;
            }
        }

        // Junctions of roads that run the same way are not crossings, but this road goes through them too.
        foreach (var node in edit.All<RoadNode>())
        {
            var closest = RoadCurve.Of(style with { Arch = 0 }, from, to).Closest(node.Position);
            if (closest.Distance > JunctionMergeDistance / 2 || stops.Any(s => s.NodeId == node.Id)) continue;
            if (Math.Abs(node.Position.Y - HeightOf(edit, style, line.Point(closest.T))) < Clearance) stops.Add((closest.T, node.Id));
        }

        stops.Sort((a, b) => a.T.CompareTo(b.T));
        foreach (var (a, b) in stops.Zip(stops.Skip(1)))
        {
            if (AreConnectedStraight(edit, a.NodeId, b.NodeId, style.Structure)) continue;
            var id = EntityId.New<Road>();
            built.Add(id);
            var piece = style with { Id = id, StartNode = a.NodeId, EndNode = b.NodeId };
            // An arch over several junctions stays one arch.
            edit.Put(style.Arch != 0 && stops.Count > 2 ? Shaped(piece, line.Part(a.T, b.T)) : piece);
        }
        return built;
    }

    /// <summary>Builds a road as something else. Ends that now carry a ground road come down (or up) to the ground.</summary>
    public static void SetStructure(this WorldEdit edit, string roadId, RoadStructure structure)
    {
        var road = edit.Get<Road>(roadId) with { Structure = structure };
        edit.Put(structure == RoadStructure.Ground ? road with { Arch = 0 } : road);
        if (structure != RoadStructure.Ground) return;
        foreach (var id in new[] { road.StartNode, road.EndNode })
        {
            var node = edit.Get<RoadNode>(id);
            edit.Put(node with { Position = edit.Ground.Drop(node.Position) });
        }
    }

    /// <summary>
    /// Height of the bridge deck or tunnel floor that something stands on, or null when it stands on
    /// something else.
    /// </summary>
    public static float? DeckUnder(this WorldEdit edit, Vector3 position)
    {
        foreach (var road in edit.All<Road>())
        {
            if (road.FollowsGround()) continue;
            var curve = edit.CurveOf(road);
            if (!curve.MayReach(position, road.GetHalfDeck())) continue;
            var closest = curve.Closest(position);
            if (closest.Distance <= road.GetHalfDeck() && Math.Abs(closest.Point.Y - position.Y) < 1) return closest.Point.Y;
        }
        return null;
    }

    private static Road Shaped(Road road, RoadCurve curve) =>
        road with { StartHandle = curve.P1 - curve.P0, EndHandle = curve.P2 - curve.P3, Arch = 0 };

    private static bool AreConnectedStraight(WorldEdit edit, string a, string b, RoadStructure structure) => edit.All<Road>().Any(r =>
        r.Structure == structure && r.StartHandle is null && r.EndHandle is null &&
        (r.StartNode == a && r.EndNode == b || r.StartNode == b && r.EndNode == a));

    private static string AddNode(WorldEdit edit, Vector3 position)
    {
        var node = new RoadNode { Id = EntityId.New<RoadNode>(), Position = position };
        edit.Put(node);
        return node.Id;
    }
}
