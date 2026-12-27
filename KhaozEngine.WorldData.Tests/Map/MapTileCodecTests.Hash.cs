using System;
using System.Linq;
using KhaozEngine.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    [Fact]
    public void Tile_hash_normalizes_ID_order_sculpt_order_and_optional_members()
    {
        const string input = """
            {
                "$schema":"annotation",
                "placements":[{"id":"\uE000","kind":"k","x":-0,"z":1e0,"y":null,"tags":["z","a",null],
                               "supportBinding":{"kind":"space","spaceId":"hall","referenceY":2},
                               "numericId":"9223372036854775807","assetId":"res","displayName":"label"},
                              {"id":"\uD800\uDC00","kind":"s","x":2,"yaw":1.50}],
                "spawns":[{"id":"s2","archetypeId":"two"},{"id":"s1","archetypeId":"one","enabled":false}],
                "playerSpawns":[{"id":"p2","enabled":false,"tags":null},{"id":"p1"}],
                "sculpt":[
            """;
        string deltas = "-0,1e-45" + string.Concat(Enumerable.Repeat(",0", 1022));
        string Sculpt(int x, int z) => FormattableString.Invariant($"{{\"tileX\":{x},\"tileZ\":{z},\"deltas\":[{deltas}]}}");
        MapTileContent tile = Parse(input + Sculpt(1, 1) + "," + Sculpt(2, -1) + "," + Sculpt(-1, 1) + "]}");

        Assert.Equal("295e6c8b3740a8553db948eb7525897dc3cb6ad4cfd7f2c730d108370c7e87cc",
            MapDocumentHash.OfLists(tile.Lists, Registry));
    }
}
