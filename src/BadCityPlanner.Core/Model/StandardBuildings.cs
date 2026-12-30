using System.Numerics;

namespace BadCityPlanner.Core.Model;

/// <summary>The buildings of the standard library, and a source of new ones.</summary>
public static class StandardBuildings
{
    public static IEnumerable<ObjectType> All { get; } =
    [
        Type("house", "House", "#d9a77f", new BuildingBlock
        {
            Size = new(10, 12), Floors = 1, FloorHeight = 3.4f, WindowSpacing = 2.6f, Doors = BlockSides.Front,
            Roof = RoofShape.Gable, RoofHeight = 3.6f, Overhang = 0.5f, RoofColor = "#8c4a3e", Chimney = 0.7f
        }),
        Type("villa", "Villa", "#ece3d0",
            new BuildingBlock
            {
                Position = new(-3, 1), Size = new(12, 9), Doors = BlockSides.Front, Roof = RoofShape.Hip, RoofHeight = 2.6f, Overhang = 0.6f, RoofColor = "#7a4038", Chimney = 0.6f
            },
            new BuildingBlock { Position = new(6, 0), Size = new(6, 13), Floors = 1, Windows = WindowStyle.Tall, Roof = RoofShape.Hip, RoofHeight = 1.8f, Overhang = 0.5f, RoofColor = "#7a4038" }),
        Type("town-house", "Town house", "#b9785f", new BuildingBlock
        {
            Size = new(8, 11), Floors = 3, Windows = WindowStyle.Tall, WindowSpacing = 2.4f, Doors = BlockSides.Front, Ledges = true,
            Roof = RoofShape.Mansard, RoofHeight = 2.6f, RoofColor = "#4d4f5c", Chimney = 0.6f
        }),
        Type("shop", "Shop", "#5fb7b0", new BuildingBlock
        {
            Size = new(14, 12), Floors = 1, FloorHeight = 5, GroundFloor = GroundFloor.Shop, WindowSpacing = 3.5f, Doors = BlockSides.Front, Awnings = BlockSides.Front,
            RoofHeight = 1, RoofColor = "#c4574d", Equipment = true
        }),
        Type("apartments", "Apartments", "#e08fa0", new BuildingBlock
        {
            Size = new(20, 16), Floors = 7, FloorHeight = 3.3f, WindowSpacing = 3.4f, Doors = BlockSides.Front, Balconies = BlockSides.FrontAndBack,
            RoofHeight = 0.9f, Equipment = true
        }),
        Type("office", "Office", "#c9cdd4",
            new BuildingBlock { Size = new(28, 22), Floors = 2, FloorHeight = 4, GroundFloor = GroundFloor.Shop, Doors = BlockSides.FrontAndBack, WindowSpacing = 4, RoofHeight = 0.8f },
            new BuildingBlock { Position = new(-3, 1), Size = new(20, 16), Bottom = 8, Floors = 7, FloorHeight = 3.6f, Windows = WindowStyle.Band, WindowSpacing = 4, RoofHeight = 0.8f, Equipment = true }),
        Type("tower", "Tower", "#7f9cc9",
            new BuildingBlock { Size = new(26, 26), Floors = 2, FloorHeight = 5, GroundFloor = GroundFloor.Shop, Doors = BlockSides.All, Windows = WindowStyle.Glass, WindowSpacing = 4.4f, RoofHeight = 0.8f },
            new BuildingBlock { Size = new(21, 21), Bottom = 10, Floors = 12, FloorHeight = 3.5f, Windows = WindowStyle.Glass, WindowSpacing = 3.5f, Ledges = true, RoofHeight = 0.8f },
            new BuildingBlock { Size = new(14, 14), Bottom = 52, Floors = 5, FloorHeight = 3.4f, Windows = WindowStyle.Glass, WindowSpacing = 3.5f, RoofHeight = 1, Equipment = true, Mast = 14 }),
        Type("warehouse", "Warehouse", "#9a9488", new BuildingBlock
        {
            Size = new(34, 22), Floors = 1, FloorHeight = 7.5f, Windows = WindowStyle.None, WindowSpacing = 5.5f, GroundFloor = GroundFloor.Gates, Roof = RoofShape.Gable, RoofHeight = 2.5f, Overhang = 0.3f
        }),
        Type("factory", "Factory", "#a8674f",
            new BuildingBlock { Position = new(-5, 0), Size = new(30, 24), Floors = 1, FloorHeight = 6.5f, Windows = WindowStyle.Tall, WindowSpacing = 3.8f, Roof = RoofShape.Sawtooth, RoofHeight = 2.8f, Ledges = true },
            new BuildingBlock { Position = new(15, -4), Size = new(10, 16), Floors = 3, Doors = BlockSides.Front, Windows = WindowStyle.Band, Chimney = 13 }),
        Type("barn", "Barn", "#a6483c", new BuildingBlock
        {
            Size = new(12, 18), Floors = 1, FloorHeight = 4.6f, Windows = WindowStyle.Small, WindowSpacing = 4, GroundFloor = GroundFloor.Windows, Doors = BlockSides.FrontAndBack,
            Roof = RoofShape.Gable, RoofHeight = 5, Overhang = 0.6f, RoofColor = "#5a5d63"
        }),
        Type("silo", "Silo", "#c8ccd0", new BuildingBlock
        {
            Shape = BlockShape.Round, Size = new(6, 6), Floors = 4, FloorHeight = 3, Windows = WindowStyle.None, GroundFloor = GroundFloor.Blank, Ledges = true, Roof = RoofShape.Dome, RoofHeight = 2, RoofColor = "#9aa1a8"
        }),
        Type("canopy", "Canopy", "#e4e4e4", new BuildingBlock
        {
            Size = new(16, 9), Floors = 1, FloorHeight = 4.8f, WindowSpacing = 4, GroundFloor = GroundFloor.Open, RoofHeight = 0.7f, Overhang = 1, RoofColor = "#8b8d94"
        })
    ];

    private static ObjectType Type(string key, string name, string color, params BuildingBlock[] blocks)
    {
        var design = new BuildingDesign { Blocks = [.. blocks] };
        return new() { Key = $"building.{key}", Name = name, Category = "Buildings", Shape = ObjectShape.Building, Color = color, LevelGround = true, Building = design, Size = design.Size };
    }

    /// <summary>
    /// A first design in the size of a type that had none.
    /// </summary>
    public static BuildingDesign For(ObjectType type)
    {
        var hasGable = type.Shape == ObjectShape.House;
        var (width, height, depth) = (Math.Max(type.Size.X, 1), Math.Max(type.Size.Y, 1), Math.Max(type.Size.Z, 1));
        var roof = hasGable ? height * 0.4f : Math.Min(0.8f, height * 0.1f);
        var floors = Math.Clamp((int)MathF.Round((height - roof) / 3.3f), 1, 300);
        return new()
        {
            Blocks =
            [
                new()
                {
                    Size = new(width, depth), Floors = floors, FloorHeight = (height - roof) / floors, RoofHeight = roof, Doors = BlockSides.Front,
                    Roof = hasGable ? RoofShape.Gable : RoofShape.Flat, Overhang = hasGable ? 0.4f : 0, RoofColor = hasGable ? "#8c4a3e" : "#5c5a66"
                }
            ]
        };
    }

    /// <summary>Makes up a building.</summary>
    public static (BuildingDesign Design, string Color) Surprise(Random random)
    {
        string[] walls = ["#e8dcc5", "#c98f6b", "#b5614c", "#dfe3e6", "#8fa7b8", "#e0b35f", "#9fb59a", "#d79a9f", "#a89bb8", "#7d8791"];
        string[] roofs = ["#8c4a3e", "#4d4f5c", "#6b6f78", "#7a5a44", "#3f5a5a"];
        var roofColor = Pick(roofs);
        var design = random.Next(5) switch { 0 => Home(), 1 => Wings(), 2 => Steps(), 3 => RoundCorner(), _ => Slab() };
        return (design, Pick(walls));

        T Pick<T>(params T[] from) => from[random.Next(from.Length)];
        float Between(int low, int high) => random.Next(low, high + 1);
        bool Chance(double chance) => random.NextDouble() < chance;

        BuildingBlock Base(float width, float depth, int floors) => new()
        {
            Size = new(width, depth), Floors = floors, FloorHeight = Pick(3, 3.2f, 3.5f), Doors = BlockSides.Front, RoofColor = roofColor,
            Windows = Pick(WindowStyle.Normal, WindowStyle.Normal, WindowStyle.Tall, WindowStyle.Band), WindowSpacing = Pick(2.5f, 3, 3.5f), Ledges = Chance(0.35)
        };

        BuildingBlock Pitched(BuildingBlock b)
        {
            var shape = Pick(RoofShape.Gable, RoofShape.Gable, RoofShape.Hip, RoofShape.Mansard);
            return b with { Roof = shape, RoofHeight = MathF.Round(Math.Min(b.Size.X, b.Size.Y) * (0.22f + random.NextSingle() * 0.15f), 1), Overhang = shape == RoofShape.Mansard ? 0 : 0.5f, Ledges = false };
        }

        BuildingDesign Home()
        {
            var main = Pitched(Base(Between(9, 14), Between(8, 11), random.Next(1, 4))) with { Chimney = Chance(0.6) ? 0.7f : 0 };
            if (Chance(0.35)) return new() { Blocks = [main] };
            var wing = main with { Size = new(Between(5, 7), main.Size.Y + Between(2, 5)), Floors = Math.Max(1, main.Floors - 1), Chimney = 0, Doors = BlockSides.None, RoofTurned = false };
            return new() { Blocks = [main, wing with { Position = new((main.Size.X + wing.Size.X) / 2 - 1, 0), RoofHeight = Math.Min(wing.RoofHeight, 2.4f) }] };
        }

        BuildingDesign Wings()
        {
            // An L or a U around a yard at the back.
            var pitched = Chance(0.5);
            var main = Base(Between(24, 38), 11, random.Next(3, 7)) with { GroundFloor = Pick(GroundFloor.Windows, GroundFloor.Shop), Equipment = !pitched };
            if (pitched) main = Pitched(main);
            var wing = main with { Size = new(11, Between(12, 20)), Doors = BlockSides.None, GroundFloor = GroundFloor.Windows, Equipment = false, Balconies = Chance(0.5) ? BlockSides.LeftAndRight : BlockSides.None };
            var (x, y) = ((main.Size.X - 11) / 2, (wing.Size.Y + 11) / 2 - 1);
            return new() { Blocks = Chance(0.5) ? [main, wing with { Position = new(x, y) }] : [main, wing with { Position = new(x, y) }, wing with { Position = new(-x, y) }] };
        }

        BuildingDesign Steps()
        {
            var blocks = new List<BuildingBlock>();
            var style = Pick(WindowStyle.Glass, WindowStyle.Band, WindowStyle.Tall);
            float width = Between(22, 34), depth = Between(20, 28), bottom = 0;
            var count = random.Next(2, 5);
            for (var i = 0; i < count; i++)
            {
                var block = Base(width, depth, i == 0 ? 2 : random.Next(4, 12)) with { Bottom = bottom, Windows = style, Doors = i == 0 ? BlockSides.FrontAndBack : BlockSides.None, GroundFloor = i == 0 ? GroundFloor.Shop : GroundFloor.Windows };
                blocks.Add(block);
                bottom = block.WallTop;
                (width, depth) = (width - Between(3, 6), depth - Between(3, 5));
            }
            blocks[^1] = blocks[^1] with { Equipment = true, Mast = Chance(0.5) ? Between(8, 18) : 0 };
            return new() { Blocks = [.. blocks] };
        }

        BuildingDesign RoundCorner()
        {
            var main = Base(Between(18, 28), Between(14, 18), random.Next(3, 7)) with { GroundFloor = GroundFloor.Shop, RoofHeight = 0.8f, Equipment = true };
            var corner = main with
            {
                Shape = BlockShape.Round, Size = new(9, 9), Position = new(-main.Size.X / 2 + 1, -main.Size.Y / 2 + 1), Floors = main.Floors + 1, Equipment = false,
                Doors = BlockSides.None, Roof = Pick(RoofShape.Dome, RoofShape.Hip), RoofHeight = Between(3, 6), Overhang = 0
            };
            return new() { Blocks = [main, corner] };
        }

        BuildingDesign Slab() => new()
        {
            Blocks =
            [
                Base(Between(18, 44), Between(12, 16), random.Next(4, 13)) with
                {
                    Balconies = Pick(BlockSides.Front, BlockSides.FrontAndBack, BlockSides.None), RoofHeight = 0.8f, Equipment = true, GroundFloor = Pick(GroundFloor.Windows, GroundFloor.Shop, GroundFloor.Open)
                }
            ]
        };
    }
}
