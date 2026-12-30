using System.Collections.Immutable;

namespace BadCityPlanner.Core.Model;

/// <summary>
/// Ground heights for one square of the world. The tile owns the grid points on its north and west
/// edges; the ones on the far edges belong to its neighbours. Ground without a tile is at height zero.
/// </summary>
public sealed record TerrainTile : Entity
{
    /// <summary>Metres between grid points.</summary>
    public const int CellSize = 4;
    /// <summary>Grid points along one side.</summary>
    public const int Points = 64;
    public const int Metres = CellSize * Points;

    private readonly ImmutableArray<float> _heights;

    public required int X { get; init; }
    public required int Z { get; init; }

    /// <summary>Row by row from north to south, each from west to east.</summary>
    public required ImmutableArray<float> Heights
    {
        get => _heights;
        init
        {
            if (value.Length != Points * Points) throw new ArgumentException($"A tile has {Points * Points} heights, not {value.Length}.");
            _heights = value;
            Lowest = value.Min();
            Highest = value.Max();
        }
    }

    public float Lowest { get; private init; }
    public float Highest { get; private init; }

    /// <summary>The position is the identity: there is never more than one tile in a place.</summary>
    public static string IdOf(int x, int z) => $"terrain_{x}_{z}";

    public static TerrainTile Create(int x, int z, ImmutableArray<float> heights) =>
        new() { Id = IdOf(x, z), X = x, Z = z, Heights = heights };
}
