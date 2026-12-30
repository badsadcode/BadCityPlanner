using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Serialization;

namespace BadCityPlanner.Core.Model;

public enum BlockShape { Box, Round }
public enum WindowStyle { None, Small, Normal, Tall, Band, Glass }
/// <summary>What the lowest floor of a block looks like. Open leaves only columns.</summary>
public enum GroundFloor { Windows, Blank, Shop, Gates, Open }
/// <summary>On a round block, gables, sheds and saw teeth become a cone like a hip roof.</summary>
public enum RoofShape { Flat, Gable, Hip, Mansard, Shed, Sawtooth, Dome }
public enum BlockSides { None, Front, Back, Left, Right, FrontAndBack, LeftAndRight, All }

/// <summary>
/// One part of a building, such as a wing or a tower. Left, right, front and back are as seen by someone who stands in
/// front of the building and looks at it.
/// </summary>
public sealed record BuildingBlock
{
    public BlockShape Shape { get; init; }
    /// <summary>Its middle: metres to the right, and to the back.</summary>
    public Vector2 Position { get; init; }
    /// <summary>Width and depth.</summary>
    public Vector2 Size { get; init; } = new(10, 10);
    /// <summary>Degrees, counter-clockwise from above.</summary>
    public float Turn { get; init; }
    /// <summary>How far above the ground it starts, to put it on top of another one.</summary>
    public float Bottom { get; init; }
    public int Floors { get; init; } = 2;
    public float FloorHeight { get; init; } = 3.2f;

    /// <summary>Null means the colour of the object, which can differ from building to building.</summary>
    public string? WallColor { get; init; }
    public WindowStyle Windows { get; init; } = WindowStyle.Normal;
    /// <summary>Metres from one window to the next, stretched a little to fit.</summary>
    public float WindowSpacing { get; init; } = 3;
    public GroundFloor GroundFloor { get; init; }
    public BlockSides Doors { get; init; }
    public BlockSides Balconies { get; init; }
    public BlockSides Awnings { get; init; }
    /// <summary>Thin bands around the block at every floor.</summary>
    public bool Ledges { get; init; }

    public RoofShape Roof { get; init; }
    /// <summary>For a flat roof, the height of the wall around it.</summary>
    public float RoofHeight { get; init; } = 0.6f;
    /// <summary>How far the roof sticks out over the walls.</summary>
    public float Overhang { get; init; }
    /// <summary>Whether the ridge goes along the short side instead of the long one.</summary>
    public bool RoofTurned { get; init; }
    public string RoofColor { get; init; } = "#5c5a66";
    /// <summary>Height above the roof, or 0 for none.</summary>
    public float Chimney { get; init; }
    /// <summary>Height above the roof, or 0 for none.</summary>
    public float Mast { get; init; }
    /// <summary>Air conditioning and a way up, for flat roofs.</summary>
    public bool Equipment { get; init; }

    /// <summary>Where the walls end.</summary>
    [JsonIgnore]
    public float WallTop => Bottom + Floors * FloorHeight;
    [JsonIgnore]
    public float Top => WallTop + RoofHeight;

    /// <summary>From the block's own directions to those of the building.</summary>
    public Vector2 ToBuilding(Vector2 p) => Position + Vector2.TransformNormal(p, Matrix3x2.CreateRotation(float.DegreesToRadians(Turn)));
    public Vector2 FromBuilding(Vector2 p) => Vector2.TransformNormal(p - Position, Matrix3x2.CreateRotation(-float.DegreesToRadians(Turn)));

    /// <summary>Whether a point is on the block, seen from above.</summary>
    public bool Contains(Vector2 p)
    {
        var local = Vector2.Abs(FromBuilding(p)) / (Size / 2);
        return Shape == BlockShape.Round ? local.LengthSquared() < 1 : local.X < 1 && local.Y < 1;
    }

    /// <summary>Half the size of the upright rectangle around it.</summary>
    internal Vector2 Reach()
    {
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(Turn));
        Vector2 x = new Vector2(cos, sin) * Size.X / 2, y = new Vector2(-sin, cos) * Size.Y / 2;
        return Shape == BlockShape.Round ? new(new Vector2(x.X, y.X).Length(), new Vector2(x.Y, y.Y).Length()) : Vector2.Abs(x) + Vector2.Abs(y);
    }
}

/// <summary>How a building is put together. Objects that use it stretch it to their own size.</summary>
public sealed record BuildingDesign
{
    public ImmutableArray<BuildingBlock> Blocks { get; init; } = [];
    /// <summary>Window frames, ledges and railings.</summary>
    public string TrimColor { get; init; } = "#efeae0";
    public string GlassColor { get; init; } = "#3a4d68";

    /// <summary>The middle of the rectangle around all blocks. It goes to the position of the object.</summary>
    [JsonIgnore]
    public Vector2 Middle => (Corner(-1) + Corner(1)) / 2;

    /// <summary>
    /// Width, height and depth of the walls and roofs. What sticks out, such as eaves, balconies and chimneys, does not count.
    /// </summary>
    [JsonIgnore]
    public Vector3 Size
    {
        get
        {
            var size = Corner(1) - Corner(-1);
            return Vector3.Max(new(MathF.Round(size.X, 3), MathF.Round(Blocks.Select(b => b.Top).DefaultIfEmpty().Max(), 3), MathF.Round(size.Y, 3)), new(0.05f));
        }
    }

    private Vector2 Corner(int side) => Blocks.Length == 0 ? default
        : Blocks.Select(b => b.Position + b.Reach() * side).Aggregate(side < 0 ? Vector2.Min : Vector2.Max);

    // Lists only equal themselves, but two designs with the same blocks are the same design.
    public bool Equals(BuildingDesign? other) => other is not null && TrimColor == other.TrimColor && GlassColor == other.GlassColor && Blocks.SequenceEqual(other.Blocks);
    public override int GetHashCode() => Blocks.Aggregate(HashCode.Combine(TrimColor, GlassColor), HashCode.Combine);

    /// <summary>Says what is wrong with it, or null when nothing is.</summary>
    public string? FindProblem()
    {
        if (Blocks.IsDefaultOrEmpty) return "a building needs at least one block";
        if (Blocks.Length > 200) return "a building can have at most 200 blocks";
        foreach (var b in Blocks)
        {
            if (!(b.Size.X is > 0 and <= 1000 && b.Size.Y is > 0 and <= 1000)) return "blocks must be wider and deeper than 0 m, and at most 1000 m";
            if (b.Floors is < 0 or > 300 || !(b.FloorHeight is > 0 and <= 100)) return "blocks need 0 to 300 floors of at most 100 m";
            if (!(b.WindowSpacing >= 0.5f)) return "windowSpacing must be at least 0.5 m";
            if (!(b.Bottom >= 0 && b.RoofHeight >= 0 && b.Overhang >= 0 && b.Chimney >= 0 && b.Mast >= 0)) return "heights and overhangs of blocks cannot be negative";
        }
        return null;
    }
}
