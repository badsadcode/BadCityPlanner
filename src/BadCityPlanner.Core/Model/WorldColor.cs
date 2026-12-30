using System.Globalization;
using System.Numerics;

namespace BadCityPlanner.Core.Model;

public static class WorldColor
{
    public static bool TryParse(string? hex, out Vector3 rgb)
    {
        rgb = default;
        if (hex is not { Length: 7 } || hex[0] != '#' ||
            !int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v))
            return false;
        rgb = new Vector3(v >> 16 & 255, v >> 8 & 255, v & 255) / 255f;
        return true;
    }

    /// <summary>Parses a colour, falling back to hot pink so that mistakes are easy to spot.</summary>
    public static Vector3 Parse(string? hex) => TryParse(hex, out var rgb) ? rgb : new Vector3(1, 0, 1);
}
