using System.Numerics;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Editor.Viewport;

namespace BadCityPlanner.Editor.Export;

internal enum LayerKind
{
    /// <summary>Lies on the ground.</summary>
    Ground,
    /// <summary>Level, at its own height.</summary>
    Water,
    /// <summary>Has its own height at every corner, like the deck of a bridge.</summary>
    Raised,
    /// <summary>Not visible: takes away the ground, for tunnel mouths.</summary>
    Hole
}

/// <summary>Something flat that covers what was added before it.</summary>
/// <param name="Kind">How it gets its height.</param>
/// <param name="Paint">What it is made of.</param>
/// <param name="Owner">ID of the entity it belongs to, or empty for the ground.</param>
/// <param name="Height">Height of water.</param>
internal sealed record Layer(LayerKind Kind, Paint Paint, string Owner = "", float Height = 0);

/// <summary>
/// Turns layers that lie on top of each other into pieces that lie next to each other. The editor can
/// simply paint one over the other, but in a game engine surfaces at the same height flicker.
/// </summary>
internal sealed class SurfaceCutter(Ground ground)
{
    /// <summary>Heights closer than this are the same surface.</summary>
    internal const float SameHeight = 0.01f;
    /// <summary>
    /// Paint on a deck is not exactly as high as the deck, and a deck that meets the ground is not exactly as
    /// high as the ground. Closer than this, the upper one replaces the lower one.
    /// </summary>
    internal const float SameDeck = 0.25f;
    /// <summary>The bottom only starts at this depth. Right at the shore it would be too close to the water.</summary>
    private const float ShoreDepth = 0.05f;
    /// <summary>
    /// The sea reaches up to here on bare ground. Raised ground starts with a very faint slope along the terrain
    /// grid, which would give islands a jagged shore.
    /// </summary>
    internal const float SeaReach = 0.02f;

    private sealed record Shape(Layer Layer, Vector2[] Outline, Plane Plane);
    private readonly record struct Piece(Layer Layer, Vector2[] Outline, Plane Plane);

    /// <summary>A height for every X/Z, relative to a nearby point to keep it precise far from the origin.</summary>
    private readonly record struct Plane(Vector2 Origin, float Height, Vector2 Slope)
    {
        public float At(Vector2 p) => Height + Vector2.Dot(p - Origin, Slope);

        public static Plane Through(Vector3 a, Vector3 b, Vector3 c)
        {
            Vector2 ab = b.Flat() - a.Flat(), ac = c.Flat() - a.Flat();
            float up = b.Y - a.Y, across = c.Y - a.Y, area = ab.X * ac.Y - ab.Y * ac.X;
            return new(a.Flat(), a.Y, new Vector2(up * ac.Y - across * ab.Y, across * ab.X - up * ac.X) / area);
        }
    }

    private readonly List<Shape> _shapes = [];

    /// <summary>Adds triangles, three corners each. Only raised layers use the heights.</summary>
    public void Add(Layer layer, IReadOnlyList<Vector3> triangles)
    {
        for (var i = 0; i < triangles.Count; i += 3)
        {
            Vector3 a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
            if (Convex.Triangle(a.Flat(), b.Flat(), c.Flat()) is { } outline) _shapes.Add(new(layer, outline, Plane.Through(a, b, c)));
        }
    }

    public void Add(Layer layer, IEnumerable<Vector2> triangles) => Add(layer, [.. triangles.Select(p => p.Lift(0))]);

    /// <summary>Adds a convex outline with a positive area to the ground.</summary>
    public void AddOutline(Layer layer, Vector2[] outline) => _shapes.Add(new(layer, outline, default));

    /// <summary>Everything raised, cut into squares of <paramref name="cell"/> metres to keep the pieces near each other.</summary>
    public IEnumerable<(Layer Layer, Vector3[] Outline)> CutRaised(float cell)
    {
        foreach (var (key, shapes) in Sort(_shapes, cell).OrderBy(c => c.Key))
        {
            var min = new Vector2(key.X, key.Z) * cell;
            var square = Convex.Rectangle(min, min + new Vector2(cell));
            var visible = new List<Piece>();
            foreach (var shape in shapes)
            {
                if (Convex.Inside(shape.Outline, square) is not { } outline) continue;
                Cover(visible, outline, lower => c => Math.Abs(lower.Plane.At(c) - shape.Plane.At(c)) < SameDeck);
                visible.Add(new(shape.Layer, outline, shape.Plane));
            }
            foreach (var piece in visible) yield return (piece.Layer, [.. piece.Outline.Select(p => p.Lift(piece.Plane.At(p)))]);
        }
    }

    /// <summary>
    /// The ground from one corner to another, one square of <paramref name="size"/> metres at a time.
    /// </summary>
    /// <param name="min">North-west corner, on a multiple of the size.</param>
    /// <param name="max">South-east corner, on a multiple of the size.</param>
    /// <param name="size">Side of a square: a terrain tile.</param>
    /// <param name="basis">What is there before anything is added.</param>
    public IEnumerable<(Vector2 Corner, List<(Layer Layer, Vector3[] Outline)> Pieces)> CutGround(Vector2 min, Vector2 max, int size, Layer[] basis)
    {
        var tiles = Sort(_shapes, size);
        for (var z = min.Y; z < max.Y; z += size)
            for (var x = min.X; x < max.X; x += size)
            {
                var corner = new Vector2(x, z);
                yield return (corner, CutTile(corner, size, basis, tiles.GetValueOrDefault(((int)(x / size), (int)(z / size)), [])));
            }
    }

    private List<(Layer, Vector3[])> CutTile(Vector2 corner, int size, Layer[] basis, List<Shape> shapes)
    {
        const int fine = Core.Model.TerrainTile.CellSize, coarse = 32;
        var isLevel = ground.TilesUnder(corner, corner + new Vector2(size)).Count == 0;
        var cell = isLevel ? coarse : fine;
        var side = size / cell;
        var cells = Sort(shapes, cell);
        var result = new List<(Layer, Vector3[])>();
        // Cells that show one thing only. They are joined into bigger rectangles afterwards.
        var whole = new Dictionary<(Layer Layer, float Height), bool[]>();

        for (var row = 0; row < side; row++)
            for (var column = 0; column < side; column++)
            {
                Vector2 min = corner + new Vector2(column, row) * cell, max = min + new Vector2(cell);
                var here = cells.GetValueOrDefault(((int)MathF.Floor(min.X / cell), (int)MathF.Floor(min.Y / cell)), []);
                Vector3 nw = ground.Drop(min), ne = ground.Drop(new Vector2(max.X, min.Y)), se = ground.Drop(max), sw = ground.Drop(new Vector2(min.X, max.Y));
                if (nw.Y == ne.Y && nw.Y == se.Y && nw.Y == sw.Y)
                {
                    var square = Convex.Rectangle(min, max);
                    foreach (var piece in CutCell(square, new(min, nw.Y, Vector2.Zero), basis, here))
                        if (ReferenceEquals(piece.Outline, square)) MarkWhole(piece, row * side + column);
                        else Emit(piece);
                    continue;
                }
                // The same two triangles that the terrain is made of.
                Vector2[] north = [min, ne.Flat(), max], south = [min, max, sw.Flat()];
                List<Piece> inNorth = CutCell(north, Plane.Through(nw, ne, se), basis, here), inSouth = CutCell(south, Plane.Through(nw, se, sw), basis, here);
                foreach (var piece in inNorth)
                {
                    // Water does not care how the ground below it is split.
                    var twin = piece.Layer.Kind == LayerKind.Water && ReferenceEquals(piece.Outline, north)
                        ? inSouth.FindIndex(p => p.Layer == piece.Layer && ReferenceEquals(p.Outline, south)) : -1;
                    if (twin < 0) Emit(piece);
                    else
                    {
                        inSouth.RemoveAt(twin);
                        MarkWhole(piece, row * side + column);
                    }
                }
                foreach (var piece in inSouth) Emit(piece);
            }
        foreach (var ((layer, height), cellsShown) in whole)
            foreach (var (min, max) in Rectangles(cellsShown, side))
                result.Add((layer, [.. Convex.Rectangle(corner + min * cell, corner + max * cell).Select(p => p.Lift(height))]));
        return result;

        // Corners take their height from the ground and not from the plane, so that neighbours match exactly.
        void Emit(Piece piece) => result.Add((piece.Layer,
            [.. piece.Outline.Select(p => piece.Layer.Kind == LayerKind.Water ? p.Lift(piece.Layer.Height) : ground.Drop(p))]));

        void MarkWhole(Piece piece, int index)
        {
            var key = (piece.Layer, piece.Layer.Kind == LayerKind.Water ? piece.Layer.Height : piece.Plane.Height);
            if (!whole.TryGetValue(key, out var shown)) whole[key] = shown = new bool[side * side];
            shown[index] = true;
        }
    }

    /// <summary>What is visible in one outline over which the ground is a plane.</summary>
    private static List<Piece> CutCell(Vector2[] region, Plane plane, Layer[] basis, List<Shape> shapes)
    {
        float lowest = region.Min(plane.At), highest = region.Max(plane.At);
        var visible = new List<Piece>();
        foreach (var layer in basis) Lay(layer, region, plane);
        foreach (var shape in shapes)
            if (Convex.Inside(region, shape.Outline) is { } outline) Lay(shape.Layer, outline, shape.Plane);

        // On a slope the shore decides what is visible, not the order: water ends where the ground comes out.
        foreach (var water in visible.Where(p => p.Layer.Kind == LayerKind.Water && !IsLevelWith(p.Layer.Height)).ToList())
        {
            var height = water.Layer.Height;
            visible.Remove(water);
            if (Convex.Where(water.Outline, p => height - plane.At(p)) is not { } wet) continue;
            if (Convex.Where(wet, p => plane.At(p) - height + ShoreDepth) is { } shore)
                Cover(visible, shore, lower => _ => lower.Layer.Kind == LayerKind.Ground);
            visible.Add(water with { Outline = wet });
        }
        if (basis is [var land, { Kind: LayerKind.Water } sea] && lowest < sea.Height + SeaReach && highest > sea.Height)
            foreach (var bare in visible.Where(p => p.Layer == land).ToList())
                if (Convex.Where(bare.Outline, p => sea.Height + SeaReach - plane.At(p)) is { } low &&
                    Convex.Where(low, p => plane.At(p) - sea.Height) is { } reached)
                {
                    Cover(visible, reached, lower => _ => lower == bare);
                    visible.Add(new(sea, reached, plane));
                }
        return visible;

        bool IsLevelWith(float height) => height - lowest < SameHeight && highest - height < SameHeight;

        void Lay(Layer layer, Vector2[] outline, Plane own)
        {
            switch (layer.Kind)
            {
                case LayerKind.Ground:
                    Cover(visible, outline, lower => _ => lower.Layer.Kind == LayerKind.Ground || IsLevelWith(lower.Layer.Height));
                    visible.Add(new(layer, outline, plane));
                    break;
                case LayerKind.Water:
                    var isFlat = IsLevelWith(layer.Height);
                    Cover(visible, outline, lower => _ => lower.Layer.Kind == LayerKind.Ground ? isFlat : Math.Abs(lower.Layer.Height - layer.Height) < SameHeight);
                    visible.Add(new(layer, outline, plane));
                    break;
                case LayerKind.Raised:
                    Cover(visible, outline, lower => c => lower.Layer.Kind == LayerKind.Ground && Math.Abs(own.At(c) - plane.At(c)) < SameDeck);
                    break;
                case LayerKind.Hole:
                    Cover(visible, outline, lower => _ => lower.Layer.Kind == LayerKind.Ground);
                    break;
            }
        }
    }

    /// <summary>Takes an outline away from every visible piece that it hides.</summary>
    /// <param name="visible">The pieces so far.</param>
    /// <param name="outline">What covers them.</param>
    /// <param name="hides">Decides for a piece, and the middle of the part that would go.</param>
    private static void Cover(List<Piece> visible, Vector2[] outline, Func<Piece, Func<Vector2, bool>> hides)
    {
        for (var i = visible.Count - 1; i >= 0; i--)
        {
            var piece = visible[i];
            var rest = new List<Vector2[]>();
            if (Convex.Inside(piece.Outline, outline, rest) is not { } covered || !hides(piece)(Convex.Center(covered))) continue;
            visible.RemoveAt(i);
            visible.InsertRange(i, rest.Select(r => piece with { Outline = r }));
        }
    }

    /// <summary>Lists, for every square of a grid, the shapes whose box touches it. They stay in order.</summary>
    private static Dictionary<(int X, int Z), List<Shape>> Sort(List<Shape> shapes, float size)
    {
        var result = new Dictionary<(int, int), List<Shape>>();
        foreach (var shape in shapes)
        {
            Vector2 min = shape.Outline.Aggregate(Vector2.Min) / size, max = shape.Outline.Aggregate(Vector2.Max) / size;
            for (var z = (int)MathF.Floor(min.Y); z <= (int)MathF.Floor(max.Y); z++)
                for (var x = (int)MathF.Floor(min.X); x <= (int)MathF.Floor(max.X); x++)
                {
                    if (!result.TryGetValue((x, z), out var list)) result[(x, z)] = list = [];
                    list.Add(shape);
                }
        }
        return result;
    }

    /// <summary>Covers the marked cells with few rectangles: as wide as possible, then as tall as possible.</summary>
    private static IEnumerable<(Vector2 Min, Vector2 Max)> Rectangles(bool[] marked, int side)
    {
        for (var row = 0; row < side; row++)
            for (var column = 0; column < side; column++)
            {
                if (!marked[row * side + column]) continue;
                int right = column, bottom = row + 1;
                while (right < side && marked[row * side + right]) right++;
                while (bottom < side && marked.AsSpan(bottom * side + column, right - column).IndexOf(false) < 0) bottom++;
                for (var z = row; z < bottom; z++) marked.AsSpan(z * side + column, right - column).Clear();
                yield return (new(column, row), new(right, bottom));
            }
    }
}
