using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Geometry;

/// <param name="Name">What it is, such as Wall or Glass.</param>
/// <param name="Color">Null for the colour of the object.</param>
public readonly record struct BuildingPaint(string Name, string? Color);

/// <summary>
/// The triangles of a building, in metres around the middle of its base, with its front to the north. Three corners per
/// triangle, counter-clockwise when you look at the front.
/// </summary>
public sealed class BuildingMesh
{
    private const float Recess = 0.16f;
    private readonly BuildingDesign _design;
    private readonly BuildingPaint _trim, _glass, _door = new("Door", "#6b4a3a"), _metal = new("Metal", "#8d9199");
    private BuildingBlock _block = null!;
    private int _index;
    private BuildingPaint _wall, _roof;

    public Dictionary<BuildingPaint, List<Vector3>> Triangles { get; } = [];

    public BuildingMesh(BuildingDesign design)
    {
        _design = design;
        (_trim, _glass) = (new("Trim", design.TrimColor), new("Glass", design.GlassColor));
        for (_index = 0; _index < design.Blocks.Length; _index++)
        {
            _block = design.Blocks[_index];
            (_wall, _roof) = (new("Wall", _block.WallColor), new("Roof", _block.RoofColor));
            AddWalls();
            AddRoof();
            AddExtras();
        }
    }

    // Everything below is in the directions of the block: x to the right, y up, z to the back.

    // ---- Triangles ----

    private Vector3 Place(Vector3 p)
    {
        var flat = _block.ToBuilding(new(p.X, p.Z)) - _design.Middle;
        // Someone who looks at the front looks south, so their right is west.
        return new(-flat.X, p.Y, flat.Y);
    }

    /// <summary>Adds a triangle that is visible from the side that a direction points to.</summary>
    private void Triangle(BuildingPaint paint, Vector3 a, Vector3 b, Vector3 c, Vector3 facing)
    {
        var turned = Vector2.TransformNormal(new(facing.X, facing.Z), Matrix3x2.CreateRotation(float.DegreesToRadians(_block.Turn)));
        (a, b, c) = (Place(a), Place(b), Place(c));
        var front = Vector3.Cross(b - a, c - a);
        if (front.LengthSquared() < 1e-9f) return;
        if (!Triangles.TryGetValue(paint, out var list)) Triangles[paint] = list = [];
        list.AddRange(Vector3.Dot(front, new(-turned.X, facing.Y, turned.Y)) < 0 ? [a, c, b] : [a, b, c]);
    }

    private void Quad(BuildingPaint paint, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing)
    {
        Triangle(paint, a, b, c, facing);
        Triangle(paint, a, c, d, facing);
    }

    /// <summary>A solid with six sides, from its lower and its upper quad.</summary>
    private void Solid(BuildingPaint paint, Vector3[] low, Vector3[] high)
    {
        Quad(paint, low[0], low[1], low[2], low[3], -Vector3.UnitY);
        Quad(paint, high[0], high[1], high[2], high[3], Vector3.UnitY);
        var middle = (low[0] + low[1] + low[2] + low[3]) / 4;
        for (var i = 0; i < 4; i++)
        {
            var next = (i + 1) % 4;
            Quad(paint, low[i], low[next], high[next], high[i], (low[i] + low[next]) / 2 - middle);
        }
    }

    private void Box(BuildingPaint paint, Vector3 min, Vector3 max) => Solid(paint,
        [min, new(max.X, min.Y, min.Z), new(max.X, min.Y, max.Z), new(min.X, min.Y, max.Z)],
        [new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z), max, new(min.X, max.Y, max.Z)]);

    /// <summary>A plate below a quad.</summary>
    private void Plate(BuildingPaint paint, float thickness, params Vector3[] top) =>
        Solid(paint, [.. top.Select(p => p - new Vector3(0, thickness, 0))], top);

    /// <summary>The outline of the block, this much larger or smaller.</summary>
    private Vector3[] Ring(float outwards, float y)
    {
        var half = Vector2.Max(_block.Size / 2 + new Vector2(outwards), default);
        if (_block.Shape == BlockShape.Round)
            return [.. Enumerable.Range(0, Sides).Select(i => -MathF.PI / 2 + (i - 0.5f) * MathF.Tau / Sides)
                .Select(a => new Vector3(MathF.Cos(a) * half.X, y, MathF.Sin(a) * half.Y))];
        return [new(-half.X, y, -half.Y), new(half.X, y, -half.Y), new(half.X, y, half.Y), new(-half.X, y, half.Y)];
    }

    private int Sides => _block.Windows == WindowStyle.None ? 24
        : Math.Clamp((int)MathF.Round(MathF.PI * (_block.Size.X + _block.Size.Y) / 2 / _block.WindowSpacing), 12, 64);

    private void Between(BuildingPaint paint, Vector3[] low, Vector3[] high)
    {
        for (var i = 0; i < low.Length; i++)
        {
            var next = (i + 1) % low.Length;
            var outwards = (low[i] + low[next]) with { Y = 0 };
            // Roofs also face up. Level strips only do that.
            Quad(paint, low[i], low[next], high[next], high[i], low[i].Y == high[i].Y ? Vector3.UnitY : outwards);
        }
    }

    private void Cap(BuildingPaint paint, Vector3[] ring, int up)
    {
        for (var i = 1; i < ring.Length - 1; i++) Triangle(paint, ring[0], ring[i], ring[i + 1], new(0, up, 0));
    }

    // ---- Walls ----

    /// <summary>A straight piece of wall, seen from outside.</summary>
    private readonly record struct Wall(Vector3 From, Vector3 Along, Vector3 Out, float Length, bool IsMiddle)
    {
        public Vector3 At(float along, float y, float outwards = 0) => (From + Along * along + Out * outwards) with { Y = y };

        public bool IsOn(BlockSides sides)
        {
            var side = Math.Abs(Out.Z) >= Math.Abs(Out.X) - 0.001f ? Out.Z < 0 ? BlockSides.Front : BlockSides.Back : Out.X < 0 ? BlockSides.Left : BlockSides.Right;
            return sides == BlockSides.All || sides == side || sides == (side is BlockSides.Front or BlockSides.Back ? BlockSides.FrontAndBack : BlockSides.LeftAndRight);
        }
    }

    private readonly record struct Opening(float Left, float Right, float Low, float High, BuildingPaint Paint, bool HasBalcony);

    private IEnumerable<Wall> Walls()
    {
        var ring = Ring(0, 0);
        for (var i = 0; i < ring.Length; i++)
        {
            Vector3 a = ring[i], b = ring[(i + 1) % ring.Length], along = Vector3.Normalize(b - a);
            Vector3 outwards = new(along.Z, 0, -along.X);
            // Of a round block, the middle of a side is where it looks exactly that way.
            var isMiddle = ring.Length == 4 || Math.Max(Math.Abs(outwards.X), Math.Abs(outwards.Z)) > MathF.Cos(MathF.PI / ring.Length) - 0.0001f;
            yield return new(a, along, outwards, Vector3.Distance(a, b), isMiddle);
        }
    }

    private void AddWalls()
    {
        var b = _block;
        foreach (var wall in Walls())
        {
            var bays = b.Shape == BlockShape.Round ? 1 : Math.Clamp((int)MathF.Round(wall.Length / b.WindowSpacing), 1, 300);
            for (var floor = 0; floor < b.Floors; floor++)
            {
                if (floor == 0 && b.GroundFloor == GroundFloor.Open) AddColumns(wall, bays);
                else AddFloor(wall, bays, floor);
                if (b.Ledges) AddLedge(wall, b.Bottom + (floor + 1) * b.FloorHeight);
            }
            if (b.Floors > 0 && wall.IsOn(b.Awnings) && !IsCovered(wall, 0, wall.Length, b.Bottom, b.Bottom + b.FloorHeight).Any)
            {
                float y = b.Bottom + Math.Min(3.1f, b.FloorHeight * 0.9f), d = Math.Min(1.4f, y / 2);
                Plate(_roof, 0.06f, wall.At(0.1f, y), wall.At(wall.Length - 0.1f, y), wall.At(wall.Length - 0.1f, y - d * 0.4f, d), wall.At(0.1f, y - d * 0.4f, d));
            }
        }
        if (b.Bottom > 0) Cap(_wall, Ring(0, b.Bottom), -1);
        if (b.GroundFloor != GroundFloor.Open || b.Floors == 0) return;
        Cap(_trim, Ring(0, b.Bottom + b.FloorHeight), -1);
        // Something has to hold the lift. A roof on columns needs nothing.
        var core = b.Size * 0.22f;
        if (b.Floors > 1) Box(_wall, new(-core.X, b.Bottom, -core.Y), new(core.X, b.Bottom + b.FloorHeight, core.Y));
    }

    private void AddColumns(Wall wall, int bays)
    {
        var half = Math.Min(0.25f, Math.Min(_block.Size.X, _block.Size.Y) / 8);
        // Every second bay, and the end belongs to the next wall.
        var count = _block.Shape == BlockShape.Round ? 1 : Math.Max(1, bays / 2);
        for (var i = 0; i < count; i++)
        {
            var foot = wall.At(wall.Length * i / count, 0);
            foot -= new Vector3(Math.Sign(foot.X), 0, Math.Sign(foot.Z)) * half;
            Box(_trim, foot + new Vector3(-half, _block.Bottom, -half), foot + new Vector3(half, _block.Bottom + _block.FloorHeight, half));
        }
    }

    private void AddFloor(Wall wall, int bays, int floor)
    {
        float width = wall.Length / bays, low = _block.Bottom + floor * _block.FloorHeight, high = low + _block.FloorHeight;
        var cells = Enumerable.Range(0, bays).Select(i => IsCovered(wall, i * width, (i + 1) * width, low, high)).ToArray();
        var openings = Enumerable.Range(0, bays).Select(i => cells[i].Any ? null : OpeningIn(wall, i, bays, width, floor, low)).ToArray();
        for (var i = 0; i < bays; i++)
        {
            if (cells[i].All) continue;
            float left = i * width, right = left + width;
            if (openings[i] is not { } o)
            {
                Quad(_wall, wall.At(left, low), wall.At(right, low), wall.At(right, high), wall.At(left, high), wall.Out);
                continue;
            }
            // Corner to corner, so that no edge ends in the middle of another one: that would show as a crack.
            Frame(_wall, wall, (left, right, low, high), 0, (o.Left, o.Right, o.Low, o.High), 0);
            var frame = _block.Windows is WindowStyle.Band or WindowStyle.Glass || o.Paint != _glass ? _wall : _trim;
            var opensLeft = o.Left <= left && (i > 0 && openings[i - 1] is not null || _block.Shape == BlockShape.Round);
            var opensRight = o.Right >= right && (i < bays - 1 && openings[i + 1] is not null || _block.Shape == BlockShape.Round);
            Quad(frame, wall.At(o.Left, o.High), wall.At(o.Right, o.High), wall.At(o.Right, o.High, -Recess), wall.At(o.Left, o.High, -Recess), -Vector3.UnitY);
            if (o.Low > low || low > 0) Quad(frame, wall.At(o.Left, o.Low), wall.At(o.Right, o.Low), wall.At(o.Right, o.Low, -Recess), wall.At(o.Left, o.Low, -Recess), Vector3.UnitY);
            if (!opensLeft) Quad(frame, wall.At(o.Left, o.Low), wall.At(o.Left, o.High), wall.At(o.Left, o.High, -Recess), wall.At(o.Left, o.Low, -Recess), wall.Along);
            if (!opensRight) Quad(frame, wall.At(o.Right, o.Low), wall.At(o.Right, o.High), wall.At(o.Right, o.High, -Recess), wall.At(o.Right, o.Low, -Recess), -wall.Along);
            Quad(o.Paint, wall.At(o.Left, o.Low, -Recess), wall.At(o.Right, o.Low, -Recess), wall.At(o.Right, o.High, -Recess), wall.At(o.Left, o.High, -Recess), wall.Out);
            if (o.HasBalcony) AddBalcony(wall, Math.Max(left + 0.1f, o.Left - 0.7f), Math.Min(right - 0.1f, o.Right + 0.7f), low);
        }
    }

    /// <summary>The strip between two rectangles on a wall, one inside the other.</summary>
    private void Frame(BuildingPaint paint, Wall wall, (float Left, float Right, float Low, float High) outer, float outerDepth, (float Left, float Right, float Low, float High) inner, float innerDepth)
    {
        Vector3[] a = [wall.At(outer.Left, outer.Low, outerDepth), wall.At(outer.Right, outer.Low, outerDepth), wall.At(outer.Right, outer.High, outerDepth), wall.At(outer.Left, outer.High, outerDepth)];
        Vector3[] b = [wall.At(inner.Left, inner.Low, innerDepth), wall.At(inner.Right, inner.Low, innerDepth), wall.At(inner.Right, inner.High, innerDepth), wall.At(inner.Left, inner.High, innerDepth)];
        for (var i = 0; i < 4; i++) Quad(paint, a[i], a[(i + 1) % 4], b[(i + 1) % 4], b[i], wall.Out);
    }

    private Opening? OpeningIn(Wall wall, int bay, int bays, float width, int floor, float low)
    {
        var (b, left, height) = (_block, bay * width, _block.FloorHeight);
        if (floor == 0)
        {
            var isShop = b.GroundFloor == GroundFloor.Shop;
            if (bay == bays / 2 && wall.IsMiddle && wall.IsOn(b.Doors))
                return Centred(Math.Min(isShop ? 1.8f : 1.2f, width * 0.8f), 0, Math.Min(2.4f, height * 0.85f), isShop ? _glass : _door);
            switch (b.GroundFloor)
            {
                case GroundFloor.Blank: return null;
                case GroundFloor.Shop: return Centred(Math.Max(width - 0.5f, width * 0.6f), Math.Min(0.4f, height * 0.1f), Math.Min(3.2f, height * 0.85f), _glass);
                case GroundFloor.Gates: return Centred(width * 0.8f, 0, Math.Min(4.5f, height * 0.8f), _metal);
            }
        }
        if (floor > 0 && b.Windows != WindowStyle.None && wall.IsOn(b.Balconies))
            return Centred(Math.Min(1.8f, width * 0.6f), 0.02f, height * 0.78f, _glass) with { HasBalcony = true };
        switch (b.Windows)
        {
            case WindowStyle.Small: return Centred(width * 0.3f, height * 0.42f, height * 0.72f, _glass);
            case WindowStyle.Normal: return Centred(width * 0.48f, height * 0.28f, height * 0.8f, _glass);
            case WindowStyle.Tall: return Centred(width * 0.42f, height * 0.1f, height * 0.86f, _glass);
            case WindowStyle.Glass: return Centred(width - Math.Min(0.16f, width * 0.2f), height * 0.04f, height * 0.94f, _glass);
            case WindowStyle.Band:
                // Posts at the corners, unless there are none.
                var post = b.Shape == BlockShape.Round ? 0 : Math.Min(0.4f, width / 4);
                return new(left + (bay == 0 ? post : 0), left + width - (bay == bays - 1 ? post : 0), low + height * 0.3f, low + height * 0.8f, _glass, false);
            default: return null;
        }

        Opening Centred(float size, float from, float to, BuildingPaint paint) =>
            new(left + (width - size) / 2, left + (width + size) / 2, low + from, low + to, paint, false);
    }

    private void AddBalcony(Wall wall, float left, float right, float y)
    {
        const float depth = 1.3f, rail = 0.06f, height = 1;
        Plate(_trim, 0.16f, wall.At(left, y), wall.At(right, y), wall.At(right, y, depth), wall.At(left, y, depth));
        Rail(left, right, depth - rail, depth);
        Rail(left, left + rail, 0, depth - rail);
        Rail(right - rail, right, 0, depth - rail);

        void Rail(float from, float to, float near, float far) => Plate(_metal, height - 0.1f,
            wall.At(from, y + height, near), wall.At(to, y + height, near), wall.At(to, y + height, far), wall.At(from, y + height, far));
    }

    private void AddLedge(Wall wall, float y)
    {
        const float d = 0.14f;
        if (IsCovered(wall, 0, wall.Length, y - 0.1f, y + 0.1f).All) return;
        // Corners are mitred: each end reaches as far as the one of the next wall.
        var more = _block.Shape == BlockShape.Round ? d * MathF.Tan(MathF.PI / Sides) : d;
        Vector3 Out(float along, float height) => wall.At(along, height, d);
        var (low, high) = (y - 0.15f, y + 0.1f);
        Quad(_trim, Out(-more, low), Out(wall.Length + more, low), Out(wall.Length + more, high), Out(-more, high), wall.Out);
        Quad(_trim, wall.At(0, high), wall.At(wall.Length, high), Out(wall.Length + more, high), Out(-more, high), Vector3.UnitY);
        Quad(_trim, wall.At(0, low), wall.At(wall.Length, low), Out(wall.Length + more, low), Out(-more, low), -Vector3.UnitY);
    }

    /// <summary>
    /// How much of a rectangle on a wall is inside other blocks or flat against them. Where two walls are in the same
    /// place, only the one of the first block stays.
    /// </summary>
    private (bool Any, bool All) IsCovered(Wall wall, float left, float right, float low, float high)
    {
        const float margin = 0.03f;
        var (any, all) = (false, true);
        if (_design.Blocks.Length == 1) return (false, false);
        foreach (var x in (ReadOnlySpan<float>)[left + margin, (left + right) / 2, right - margin])
            foreach (var y in (ReadOnlySpan<float>)[low + margin, (low + high) / 2, high - margin])
            {
                var covered = false;
                for (var i = 0; i < _design.Blocks.Length && !covered; i++)
                {
                    var other = _design.Blocks[i];
                    var from = other.GroundFloor == GroundFloor.Open ? other.Bottom + other.FloorHeight : other.Bottom;
                    if (i == _index || y < from || y > other.WallTop) continue;
                    var p = wall.At(x, y, i < _index ? -margin / 2 : margin / 2);
                    covered = other.Contains(_block.ToBuilding(new(p.X, p.Z)));
                }
                any |= covered;
                all &= covered;
            }
        return (any, all);
    }

    // ---- Roofs ----

    private void AddRoof()
    {
        var b = _block;
        float top = b.WallTop, height = b.RoofHeight;
        var isRound = b.Shape == BlockShape.Round;
        var half = Math.Min(b.Size.X, b.Size.Y) / 2;
        switch (b.Roof)
        {
            case RoofShape.Flat: AddFlatRoof(); break;
            case RoofShape.Dome:
                Cap(_roof, Ring(0, top), 1);
                const int steps = 7;
                Vector3[]? below = null;
                for (var i = 0; i <= steps; i++)
                {
                    var (sin, cos) = MathF.SinCos(i * MathF.PI / 2 / steps);
                    Vector3[] ring = [.. Enumerable.Range(0, 24).Select(k => k * MathF.Tau / 24)
                        .Select(a => new Vector3(MathF.Cos(a) * b.Size.X / 2 * cos, top + height * sin, MathF.Sin(a) * b.Size.Y / 2 * cos))];
                    if (below is not null) Between(_roof, below, ring);
                    below = ring;
                }
                break;
            case RoofShape.Mansard:
                var inset = Math.Min(height * 0.45f, half * 0.6f);
                AddEaves(top);
                Between(_roof, Ring(b.Overhang, top), Ring(-inset, top + height));
                Cap(_roof, Ring(-inset, top + height), 1);
                break;
            case RoofShape.Gable when !isRound: AddGable(); break;
            case RoofShape.Shed when !isRound: AddShed(); break;
            case RoofShape.Sawtooth when !isRound: AddSawtooth(); break;
            default:
                // All sides rise equally, down to where the overhang ends.
                var eaves = top - height * b.Overhang / half;
                AddEaves(eaves);
                var peak = Ring(-half, top + height);
                Between(_roof, Ring(b.Overhang, eaves), isRound ? [.. peak.Select(_ => new Vector3(0, top + height, 0))] : peak);
                break;
        }

        void AddEaves(float y)
        {
            if (b.Overhang <= 0) return;
            Between(_roof, Ring(b.Overhang, y - 0.15f), Ring(b.Overhang, y));
            Cap(_trim, Ring(b.Overhang, y - 0.15f), -1);
        }
    }

    private void AddFlatRoof()
    {
        float top = _block.WallTop, height = _block.RoofHeight, thickness = Math.Min(0.3f, Math.Min(_block.Size.X, _block.Size.Y) / 6);
        if (_block.Overhang > 0)
        {
            var upper = top + Math.Max(0.1f, height);
            Between(_trim, Ring(_block.Overhang, top), Ring(_block.Overhang, upper));
            Cap(_trim, Ring(_block.Overhang, top), -1);
            Cap(_roof, Ring(_block.Overhang, upper), 1);
            return;
        }
        Cap(_roof, Ring(0, top), 1);
        if (height < 0.05f) return;
        Vector3[] outer = Ring(0, top), inner = Ring(-thickness, top);
        Vector3 up = new(0, height, 0);
        for (var i = 0; i < outer.Length; i++)
        {
            var next = (i + 1) % outer.Length;
            var outwards = (outer[i] + outer[next]) with { Y = 0 };
            foreach (var (from, to) in Uncovered(outer[i], outer[next], inner[i], inner[next]))
            {
                Vector3 a = Vector3.Lerp(outer[i], outer[next], from), b = Vector3.Lerp(outer[i], outer[next], to);
                Vector3 c = Vector3.Lerp(inner[i], inner[next], from), d = Vector3.Lerp(inner[i], inner[next], to);
                Quad(_wall, a, b, b + up, a + up, outwards);
                Quad(_wall, c, d, d + up, c + up, -outwards);
                Quad(_trim, a + up, b + up, d + up, c + up, Vector3.UnitY);
                if (from > 0) Quad(_wall, a, c, c + up, a + up, a - b);
                if (to < 1) Quad(_wall, b, d, d + up, b + up, b - a);
            }
        }
    }

    /// <summary>The parts of the wall around a flat roof that do not cut through the roof of another block.</summary>
    private List<(float From, float To)> Uncovered(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        List<(float From, float To)> parts = [(0, 1)];
        Vector3 start = (a + c) / 2, end = (b + d) / 2;
        foreach (var other in _design.Blocks)
        {
            // Lower blocks, and those that start higher, are not in the way.
            if (ReferenceEquals(other, _block) || other.Bottom > _block.WallTop || other.Top < _block.WallTop - 0.01f) continue;
            const int steps = 64;
            float? first = null;
            var last = 0f;
            for (var i = 0; i <= steps; i++)
            {
                var p = Vector3.Lerp(start, end, i / (float)steps);
                if (!other.Contains(_block.ToBuilding(new(p.X, p.Z)))) continue;
                first ??= i / (float)steps;
                last = i / (float)steps;
            }
            if (first is not { } from) continue;
            from = Edge(from, from - 1f / steps);
            last = Edge(last, last + 1f / steps);
            parts = [.. parts.SelectMany(p => new[] { (p.From, To: Math.Min(p.To, from)), (From: Math.Max(p.From, last), p.To) }).Where(p => p.To - p.From > 0.001f)];

            // Blocks are convex, so there is one border between a point inside and one outside.
            float Edge(float inside, float outside)
            {
                if (outside is < 0 or > 1) return Math.Clamp(outside, 0, 1);
                for (var i = 0; i < 12; i++)
                {
                    var middle = (inside + outside) / 2;
                    var p = Vector3.Lerp(start, end, middle);
                    if (other.Contains(_block.ToBuilding(new(p.X, p.Z)))) inside = middle;
                    else outside = middle;
                }
                return outside;
            }
        }
        return parts;
    }

    // Roofs with a ridge are made for one that runs to the right, and turned when it does not.

    private bool RidgeGoesBack => _block.Size.Y > _block.Size.X != _block.RoofTurned;
    private Vector3 Along(bool back, float ridge, float across, float y) => back ? new(across, y, ridge) : new(ridge, y, across);

    private void AddGable()
    {
        var back = RidgeGoesBack;
        var (length, half) = back ? (_block.Size.Y / 2, _block.Size.X / 2) : (_block.Size.X / 2, _block.Size.Y / 2);
        float top = _block.WallTop, peak = _block.Top, slope = _block.RoofHeight / half;
        // A little more than the wall, so that the two are never in the same place.
        var over = Math.Max(_block.Overhang, 0.05f);
        foreach (var side in (ReadOnlySpan<int>)[-1, 1])
        {
            var edge = (half + over) * side;
            Plate(_roof, 0.18f, Along(back, -length - over, 0, peak), Along(back, length + over, 0, peak),
                Along(back, length + over, edge, top - slope * over), Along(back, -length - over, edge, top - slope * over));
            Triangle(_wall, Along(back, length * side, -half, top), Along(back, length * side, half, top), Along(back, length * side, 0, peak), Along(back, side, 0, 0));
        }
    }

    private void AddShed()
    {
        // It rises to the back, or to the right.
        var back = _block.RoofTurned;
        var (length, half) = back ? (_block.Size.Y / 2, _block.Size.X / 2) : (_block.Size.X / 2, _block.Size.Y / 2);
        AddSlope(back, length, -half, half, Math.Max(_block.Overhang, 0.05f), _wall);
    }

    private void AddSawtooth()
    {
        var back = RidgeGoesBack;
        var (length, half) = back ? (_block.Size.X / 2, _block.Size.Y / 2) : (_block.Size.Y / 2, _block.Size.X / 2);
        var teeth = Math.Clamp((int)MathF.Round(half * 2 / 7), 1, 60);
        for (var i = 0; i < teeth; i++) AddSlope(!back, length, -half + i * half * 2 / teeth, -half + (i + 1) * half * 2 / teeth, 0.05f, _glass);
    }

    /// <summary>A roof that rises from one side to the other, with the walls that this needs.</summary>
    private void AddSlope(bool back, float length, float from, float to, float over, BuildingPaint high)
    {
        float top = _block.WallTop, peak = _block.Top, slope = _block.RoofHeight / (to - from);
        Plate(_roof, 0.16f, Along(back, -length - over, from - over, top - slope * over), Along(back, length + over, from - over, top - slope * over),
            Along(back, length + over, to + over, peak + slope * over), Along(back, -length - over, to + over, peak + slope * over));
        foreach (var side in (ReadOnlySpan<int>)[-1, 1])
            Triangle(_wall, Along(back, length * side, from, top), Along(back, length * side, to, top), Along(back, length * side, to, peak), Along(back, side, 0, 0));
        Quad(high, Along(back, -length, to, top), Along(back, length, to, top), Along(back, length, to, peak), Along(back, -length, to, peak), Along(back, 0, 1, 0));
    }

    // ---- On the roof ----

    private void AddExtras()
    {
        var (b, size) = (_block, _block.Size);
        if (b.Chimney > 0)
        {
            var half = Math.Clamp(b.Chimney / 10, 0.4f, 1.5f);
            Vector3 at = new(size.X * 0.24f, 0, size.Y * 0.14f);
            Box(new("Chimney", "#8a5748"), at + new Vector3(-half, b.WallTop, -half), at + new Vector3(half, b.Top + b.Chimney, half));
            Box(_trim, at + new Vector3(-half - 0.08f, b.Top + b.Chimney, -half - 0.08f), at + new Vector3(half + 0.08f, b.Top + b.Chimney + 0.15f, half + 0.08f));
        }
        if (b.Mast > 0)
        {
            var half = Math.Clamp(b.Mast / 60, 0.08f, 0.5f);
            var foot = b.Roof == RoofShape.Flat ? b.WallTop : b.Top - 0.2f;
            Box(_metal, new(-half, foot, -half), new(half, b.Top + b.Mast * 0.6f, half));
            Box(_metal, new(-half / 2, b.Top + b.Mast * 0.6f, -half / 2), new(half / 2, b.Top + b.Mast, half / 2));
        }
        if (!b.Equipment || b.Roof is not (RoofShape.Flat or RoofShape.Mansard)) return;
        var y = b.Roof == RoofShape.Mansard || b.Overhang > 0 ? b.Top : b.WallTop;
        var scale = Math.Clamp(Math.Min(size.X, size.Y) / 14, 0.3f, 1.4f);
        Unit(_wall, -0.17f, 0.15f, 3.6f, 3, 2.7f);
        Unit(_metal, 0.17f, 0.19f, 2, 1.6f, 1.3f);
        Unit(_metal, 0.17f, -0.05f, 2, 1.6f, 1.3f);
        Unit(_metal, -0.15f, -0.2f, 3.4f, 1.2f, 0.9f);

        void Unit(BuildingPaint paint, float x, float z, float width, float depth, float height)
        {
            Vector3 middle = new(size.X * x, y, size.Y * z), half = new Vector3(width, 0, depth) * scale / 2;
            Box(paint, middle - half, middle + half + new Vector3(0, height * scale, 0));
        }
    }
}
