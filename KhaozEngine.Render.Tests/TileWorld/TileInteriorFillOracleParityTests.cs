using System.Collections.Generic;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.InteriorFillOracle;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Holds the frozen fill of the TileWorld trace, which the native one answers to, against the shipping one.</summary>
public sealed class TileInteriorFillOracleParityTests
{
    private const int Size = TileRegion.Size;

    /// <summary>Rooms by region, plane and the tiles in it: x, z, width and height.</summary>
    private static readonly (int Rx, int Rz, int Plane, TileRect[] Tiles)[] House =
    [
        (0, 0, 0, [new(0, 0, 6, 3), new(4, 3, 2, 5), new(6, 8, 3, 3)]), (0, 0, 1, [new(0, 0, 2, 2)]),
        (-1, 0, 0, [new(60, 1, 4, 1)]), (0, -1, 0, [new(2, 58, 1, 6)]), (-1, -1, 0, [new(62, 60, 2, 4)]),
    ];

    public static TheoryData<string, int, int, int> Seeds => new()
    {
        { "house", 5, 7, 0 }, { "house", 6, 8, 0 }, { "house", -4, 1, 0 }, { "house", 1, 1, 1 }, { "house", 30, 30, 0 }, { "house", 900, 0, 0 },
        { "exact", 0, 0, 0 }, { "exact", 40, 7, 0 }, { "one more", 0, 0, 0 }, { "one more", 64, 30, 0 }, { "far too large", 64, 64, 0 }, { "far too large", 3, 100, 0 },
    };

    [Theory]
    [MemberData(nameof(Seeds))]
    public void FrozenFillHoldsTheTilesOfTheShippingOne(string rooms, int x, int z, int plane)
    {
        var whole = new TileRect(0, 0, Size, Size);
        var document = Authored(rooms switch
        {
            "house" => House,
            "exact" => [(0, 0, 0, [whole])],
            "one more" => [(0, 0, 0, [whole]), (1, 0, 0, [new(0, 30, 1, 1)])],
            _ => [(0, 0, 0, [whole]), (1, 0, 0, [whole]), (0, 1, 0, [whole]), (1, 1, 0, [whole])],
        });
        var seed = new TileCoord(x, z, plane);
        var live = new TileInteriorFill();
        live.Rebuild(document, seed, (document.GetSettings(x, z, plane) & TileSettings.Indoors) != 0);

        var frozen = Rebuild([.. document.Regions.Values.Select(region =>
            new Rooms(region.Coord.Rx, region.Coord.Rz, [.. region.Planes.Select(layers => layers.Settings?.ToArray())]))], document.PlaneCount, x, z, plane);
        Assert.Equal(Stop.None, frozen.Stopped);
        Assert.Equal(live.Count, frozen.Tiles.Length);
        Assert.All(frozen.Tiles, tile => Assert.True(live.Contains(tile.X, tile.Z)));
        Assert.Equal(live.Truncated, frozen.Truncated);
        Assert.Equal(live.Bounds, new TileRect(frozen.X, frozen.Z, frozen.Width, frozen.Height));
    }

    private static TileWorldDocument Authored(IEnumerable<(int Rx, int Rz, int Plane, TileRect[] Tiles)> rooms)
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        foreach (var (rx, rz, plane, areas) in rooms)
        {
            document.GetOrCreateRegion(new(rx, rz));
            foreach (var area in areas)
                for (int z = area.Z; z < area.Z1; z++)
                    for (int x = area.X; x < area.X1; x++)
                        document.SetSettings(rx * Size + x, rz * Size + z, plane, TileSettings.Indoors);
        }
        return document;
    }
}
