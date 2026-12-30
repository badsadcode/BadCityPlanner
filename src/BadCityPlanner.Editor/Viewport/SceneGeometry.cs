using System.Numerics;
using System.Runtime.InteropServices;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <param name="Position">World position.</param>
/// <param name="Color">RGB plus a <see cref="FlatStyle"/> in W.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct FlatVertex(Vector3 Position, Vector4 Color);

/// <param name="Transform">From the unit shape to the world.</param>
/// <param name="Color">RGB plus a <see cref="SolidStyle"/> in W.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct SolidInstance(Matrix4x4 Transform, Vector4 Color);

/// <summary>Numbers are shared with the shaders.</summary>
public static class FlatStyle { public const float Paint = 0, Ground = 1, Water = 2; }
public static class SolidStyle { public const float Plain = 0, Windows = 1, Glow = 2; }

/// <summary>
/// Turns the world into triangles. The flat list is in painting order: everything on the ground is
/// drawn back to front without a depth test, so roads and areas never flicker against each other.
/// </summary>
public sealed class SceneGeometry
{
    private const float BaseExtent = 40000;
    private static readonly Vector3 SidewalkColor = new(0.66f, 0.65f, 0.66f), AsphaltColor = new(0.21f, 0.21f, 0.25f),
        DirtColor = new(0.55f, 0.43f, 0.31f), WhiteLine = new(0.85f, 0.85f, 0.85f), YellowLine = new(0.93f, 0.72f, 0.25f);

    public List<FlatVertex> Flat { get; } = [];
    public Dictionary<SolidMesh, List<SolidInstance>> Solids { get; } =
        Enum.GetValues<SolidMesh>().ToDictionary(m => m, _ => new List<SolidInstance>());

    public static SceneGeometry Build(World world)
    {
        var scene = new SceneGeometry();
        scene.AddBase(world.Info.BaseSurface);
        foreach (var area in world.All<Area>().OrderBy(a => a.Layer).ThenBy(a => a.Id, StringComparer.Ordinal)) scene.AddArea(area);
        scene.AddRoads(world);
        foreach (var obj in world.All<WorldObject>()) scene.AddObject(obj);
        return scene;
    }

    public static Vector3 ColorOf(GroundSurface surface) => surface switch
    {
        GroundSurface.Grass => new(0.40f, 0.60f, 0.34f),
        GroundSurface.Sand => new(0.92f, 0.82f, 0.62f),
        GroundSurface.Concrete => new(0.62f, 0.62f, 0.64f),
        GroundSurface.Dirt => new(0.56f, 0.44f, 0.32f),
        _ => new(0.13f, 0.52f, 0.66f)
    };

    private static float StyleOf(GroundSurface surface) => surface == GroundSurface.Water ? FlatStyle.Water : FlatStyle.Ground;

    private void AddBase(GroundSurface surface)
    {
        const float e = BaseExtent;
        AddQuad(new(-e, 0, -e), new(e, 0, -e), new(e, 0, e), new(-e, 0, e), ColorOf(surface), StyleOf(surface));
    }

    private void AddArea(Area area)
    {
        foreach (var i in Polygon.Triangulate(area.Points))
            Flat.Add(new(area.Points[i].Lift(), new(ColorOf(area.Surface), StyleOf(area.Surface))));
    }

    private void AddRoads(World world)
    {
        var roads = world.All<Road>().Select(r => (Road: r, Line: world.CurveOf(r).Sample())).ToList();
        var ends = roads.SelectMany(r => new[] { (Node: r.Road.StartNode, r.Road), (Node: r.Road.EndNode, r.Road) })
            .ToLookup(x => x.Node, x => x.Road);

        // All pavements first, then all asphalt on top: the asphalt cuts the junctions open by itself.
        foreach (var (road, line) in roads)
            if (road.SidewalkWidth > 0) AddRibbon(line, 0, road.GetWidth() / 2 + road.SidewalkWidth, SidewalkColor);
        foreach (var node in ends)
            if (node.Any(r => r.SidewalkWidth > 0))
                AddDisc(world.Get<RoadNode>(node.Key).Position,
                    node.Where(r => r.SidewalkWidth > 0).Max(r => r.GetWidth() / 2 + r.SidewalkWidth), SidewalkColor);

        foreach (var surface in new[] { RoadSurface.Dirt, RoadSurface.Asphalt })
        {
            var color = surface == RoadSurface.Dirt ? DirtColor : AsphaltColor;
            foreach (var (road, line) in roads)
                if (road.Surface == surface) AddRibbon(line, 0, road.GetWidth() / 2, color);
            foreach (var node in ends)
                if (node.Any(r => r.Surface == surface))
                    AddDisc(world.Get<RoadNode>(node.Key).Position, node.Where(r => r.Surface == surface).Max(r => r.GetWidth() / 2), color);
        }

        foreach (var (road, line) in roads)
            if (road.Surface == RoadSurface.Asphalt)
                AddLaneLines(road, line, JunctionRadius(road.StartNode), JunctionRadius(road.EndNode));

        float JunctionRadius(string node) =>
            ends[node].Count() < 3 ? 0 : ends[node].Max(r => r.GetWidth() / 2 + r.SidewalkWidth) + 1;
    }

    private void AddLaneLines(Road road, Vector3[] line, float trimStart, float trimEnd)
    {
        for (var i = 1; i < road.Lanes; i++)
        {
            var isCentre = !road.OneWay && i * 2 == road.Lanes;
            var offset = (i - road.Lanes / 2f) * road.LaneWidth;
            var dash = isCentre && road.Lanes > 2 ? float.MaxValue : 3f;
            AddDashes(line, offset, dash, 5, trimStart, trimEnd, isCentre ? YellowLine : WhiteLine);
        }
    }

    private void AddDashes(Vector3[] line, float offset, float dash, float gap, float trimStart, float trimEnd, Vector3 color)
    {
        var lengths = new float[line.Length];
        for (var i = 1; i < line.Length; i++) lengths[i] = lengths[i - 1] + Vector3.Distance(line[i - 1], line[i]);
        var end = lengths[^1] - trimEnd;
        for (var start = trimStart; start < end; start += dash + gap)
        {
            var stop = Math.Min(start + dash, end);
            var piece = new List<Vector3> { At(start) };
            for (var i = 0; i < line.Length; i++)
                if (lengths[i] > start && lengths[i] < stop) piece.Add(line[i]);
            piece.Add(At(stop));
            AddRibbon([.. piece], offset, 0.09f, color);
        }

        Vector3 At(float distance)
        {
            var i = 1;
            while (i < line.Length - 1 && lengths[i] < distance) i++;
            var length = lengths[i] - lengths[i - 1];
            return length <= 0 ? line[i] : Vector3.Lerp(line[i - 1], line[i], (distance - lengths[i - 1]) / length);
        }
    }

    private void AddRibbon(Vector3[] line, float offset, float halfWidth, Vector3 color)
    {
        Vector3 previousLeft = default, previousRight = default;
        for (var i = 0; i < line.Length; i++)
        {
            var along = line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)];
            if (along.LengthSquared() < 1e-8f) along = Vector3.UnitX;
            var side = Vector3.Normalize(new(-along.Z, 0, along.X));
            Vector3 left = line[i] + side * (offset - halfWidth), right = line[i] + side * (offset + halfWidth);
            if (i > 0) AddQuad(previousLeft, left, right, previousRight, color, FlatStyle.Paint);
            (previousLeft, previousRight) = (left, right);
        }
    }

    private void AddDisc(Vector3 center, float radius, Vector3 color)
    {
        const int steps = 32;
        var paint = new Vector4(color, FlatStyle.Paint);
        for (var i = 0; i < steps; i++)
        {
            Flat.Add(new(center, paint));
            Flat.Add(new(OnCircle(i), paint));
            Flat.Add(new(OnCircle(i + 1), paint));
        }

        Vector3 OnCircle(int i) =>
            center + new Vector3(MathF.Cos(i * MathF.Tau / steps), 0, MathF.Sin(i * MathF.Tau / steps)) * radius;
    }

    private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 color, float style)
    {
        var paint = new Vector4(color, style);
        Flat.AddRange([new(a, paint), new(b, paint), new(c, paint), new(a, paint), new(c, paint), new(d, paint)]);
    }

    private void AddObject(WorldObject obj)
    {
        var shape = ObjectCatalog.Find(obj.Type)?.Shape ?? ObjectShape.Box;
        var color = WorldColor.Parse(obj.Color);
        var placement = Matrix4x4.CreateRotationY(float.DegreesToRadians(obj.Rotation)) * Matrix4x4.CreateTranslation(obj.Position);
        var (trunk, metal) = (new Vector3(0.42f, 0.30f, 0.21f), new Vector3(0.30f, 0.31f, 0.35f));

        // Positions and sizes are fractions of the object's size, so every shape stretches with it.
        switch (shape)
        {
            case ObjectShape.Building:
                Part(SolidMesh.Box, new(0, 0, 0), new(1, 1, 1), color, SolidStyle.Windows);
                Part(SolidMesh.Box, new(0.15f, 1, 0.1f), new(0.35f, 2.5f / obj.Size.Y, 0.35f), color * 0.75f);
                break;
            case ObjectShape.House:
                Part(SolidMesh.Box, new(0, 0, 0), new(0.92f, 0.6f, 0.94f), color, SolidStyle.Windows);
                Part(SolidMesh.Roof, new(0, 0.6f, 0), new(1, 0.4f, 1), Vector3.Lerp(new(0.62f, 0.31f, 0.27f), color, 0.5f));
                break;
            case ObjectShape.Tree:
                Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.09f, 0.4f, 0.09f), trunk);
                Part(SolidMesh.Sphere, new(0, 0.28f, 0), new(1, 0.72f, 1), color);
                break;
            case ObjectShape.Palm:
                Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.07f, 0.88f, 0.07f), trunk * 1.35f);
                for (var i = 0; i < 7; i++)
                {
                    var turn = Matrix4x4.CreateRotationY(i * MathF.Tau / 7);
                    var leaf = Matrix4x4.CreateScale(0.5f, 0.035f, 0.13f) * Matrix4x4.CreateTranslation(0.25f, 0, 0) *
                               Matrix4x4.CreateRotationZ(-0.3f) * turn * Matrix4x4.CreateTranslation(0, 0.9f, 0);
                    Solids[SolidMesh.Sphere].Add(new(leaf * Matrix4x4.CreateScale(obj.Size) * placement, new(color, SolidStyle.Plain)));
                }
                break;
            case ObjectShape.Bush or ObjectShape.Rock:
                Part(SolidMesh.Sphere, new(0, -0.25f, 0), new(1, 1.25f, 1), color);
                break;
            case ObjectShape.Streetlight:
                Part(SolidMesh.Cylinder, new(-0.45f, 0, 0), new(0.1f, 0.97f, 0.3f), metal);
                Part(SolidMesh.Box, new(0, 0.96f, 0), new(1, 0.02f, 0.25f), metal);
                Part(SolidMesh.Box, new(0.3f, 0.93f, 0), new(0.4f, 0.03f, 0.7f), color, SolidStyle.Glow);
                break;
            case ObjectShape.Marker:
                Part(SolidMesh.Cylinder, new(0, 0, 0), new(0.12f, 0.6f, 0.12f), metal);
                Part(SolidMesh.Sphere, new(0, 0.5f, 0), new(1, 0.5f, 1), color, SolidStyle.Glow);
                break;
            default:
                Part(SolidMesh.Box, new(0, 0, 0), new(1, 1, 1), color);
                break;
        }

        void Part(SolidMesh mesh, Vector3 at, Vector3 size, Vector3 rgb, float style = SolidStyle.Plain) =>
            Solids[mesh].Add(new(
                Matrix4x4.CreateScale(size * obj.Size) * Matrix4x4.CreateTranslation(at * obj.Size) * placement, new(rgb, style)));
    }
}
