namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen floored division, linked by every project that reads a frozen map.</summary>
internal static partial class CoordinatesOracle
{
    internal static int FloorDiv(int a, int b)
    {
        int q = a / b;
        if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
        return q;
    }

    internal static int FloorMod(int a, int b)
    {
        int m = a % b;
        return m < 0 ? m + b : m;
    }
}
