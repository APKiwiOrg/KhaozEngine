using System;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    static readonly MapTileCoord Coord = new(-3, 4);
    static readonly MapDocRegistry Registry = MapDocRegistry.CreateDefault();

    [Theory]
    [InlineData("//x\r?", 1L, 0L)]
    [InlineData("//x\n?", 1L, 0L)]
    [InlineData("//x\r\n?", 1L, 0L)]
    [InlineData("/* x\ry */?", 0L, 9L)]
    [InlineData("/* x\r\ny */?", 1L, 4L)]
    [InlineData("{\"id\":\r?", 0L, 7L)]
    [InlineData("{\"id\":// x\r  ?}", 1L, 2L)]
    [InlineData("{\"id\":\"// x\", \r?}", 0L, 15L)]
    public void Roots_and_tiles_report_authored_syntax_byte_positions(string input, long line, long position)
    {
        var tile = Assert.Throws<MapDocumentException>(() => Parse(input));
        var root = Assert.Throws<MapDocumentException>(() => MapDocumentFile.LoadText(input));
        foreach (var error in new[] { tile, root })
        {
            Assert.Equal(MapDocumentRefusal.SchemaMalformed, error.Reason);
            Assert.Equal(line, error.LineNumber);
            Assert.Equal(position, error.BytePositionInLine);
        }
    }

    [Fact]
    public void Tile_dto_values_keep_authored_order_and_binary32_bits()
    {
        string json = """
            {
                "$schema": "example",
                "Placements": [
                    {"id":"z","kind":"\u006b","x":-0,"z":1e0,"scale":0.5,"y":2,"yaw":3,
                     "tags":["second",null,"first"],"supportBinding":{"kind":"Space","spaceId":"s","referenceY":5,
                     "searchBelow":6,"searchAbove":7},"numericId":"9223372036854775807","assetId":"a","displayName":"d"},
                    {"id":"a","tags":null}
                ],
                "spawns":[{"id":"npc","archetypeId":"arch","x":2,"z":-4,"enabled":false,"tags":["tag"]}],
                "playerSpawns":[{"id":"player","x":3,"z":4,"yaw":1.5,"enabled":false}],
                "sculpt":[{"tileX":-7,"tileZ":8,"deltas":[-0,1e-45
            """ + string.Concat(Enumerable.Repeat(",0", 1022)) + "]}],// allowed\n}";
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            MapTileContent value = Parse(File.ReadAllText(file));
            Assert.Equal(Coord, value.Coord);
            Assert.Equal(new[] { "z", "a" }, value.Placements.Select(row => row.Id));
            MapPlacement first = value.Placements[0];
            Assert.Equal("k", first.Kind);
            Assert.Equal(0x80000000u, BitConverter.SingleToUInt32Bits(first.X));
            Assert.Equal(1f, first.Z);
            Assert.Equal(0.5f, first.Scale);
            Assert.Equal(2f, first.Y);
            Assert.Equal(3f, first.Yaw);
            Assert.Equal(new[] { "second", null, "first" }, first.Tags);
            Assert.Equal(new MapSupportBinding(MapSupportBindingKind.Space, null, "s", 5, 6, 7), first.SupportBinding);
            Assert.Equal(long.MaxValue, first.NumericId);
            Assert.Equal("a", first.AssetId);
            Assert.Equal("d", first.DisplayName);
            Assert.Equal(1f, value.Placements[1].Scale);
            Assert.Null(value.Placements[1].Tags);
            MapSpawn spawn = Assert.Single(value.Spawns);
            Assert.Equal("npc", spawn.Id);
            Assert.Equal("arch", spawn.ArchetypeId);
            Assert.Equal(2f, spawn.X);
            Assert.Equal(-4f, spawn.Z);
            Assert.False(spawn.Enabled);
            Assert.Equal(new[] { "tag" }, spawn.Tags);
            MapPlayerSpawn player = Assert.Single(value.PlayerSpawns);
            Assert.Equal("player", player.Id);
            Assert.Equal(3f, player.X);
            Assert.Equal(4f, player.Z);
            Assert.Equal(1.5f, player.Yaw);
            Assert.False(player.Enabled);
            Assert.Empty(player.Tags);
            MapSculptTile sculpt = Assert.Single(value.SculptTiles);
            Assert.Equal((-7, 8), (sculpt.TileX, sculpt.TileZ));
            Assert.Equal(1024, sculpt.Deltas.Length);
            Assert.Equal(0x80000000u, BitConverter.SingleToUInt32Bits(sculpt.Deltas[0]));
            Assert.Equal(1u, BitConverter.SingleToUInt32Bits(sculpt.Deltas[1]));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("""{"x":1,]""", MapDocumentRefusal.SchemaMalformed, null)]
    [InlineData("null", MapDocumentRefusal.SchemaObjectRequired, "$")]
    [InlineData("""{"unknown":0,"placements":[{"id":"x","ID":"y"}]}""", MapDocumentRefusal.SchemaMemberDuplicate, "$.placements[0]")]
    [InlineData("""{"placements":[{"x":true}],"bad.field":0}""", MapDocumentRefusal.SchemaMemberUnknown, "$['bad.field']")]
    [InlineData("""{"placements":[{"supportBinding":{"surfaceId":"x"}}]}""", MapDocumentRefusal.SchemaMemberMissing, "$.placements[0].supportBinding.kind")]
    [InlineData("""{"placements":[{"supportBinding":{"kind":null}}]}""", MapDocumentRefusal.SchemaMemberNull, "$.placements[0].supportBinding.kind")]
    [InlineData("""{"$schema":false}""", MapDocumentRefusal.SchemaMalformed, "$.$schema")]
    [InlineData("""{"placements":[{"tags":[12]}]}""", MapDocumentRefusal.SchemaMalformed, "$.placements[0].tags[0]")]
    [InlineData("""{"sculpt":[{"deltas":[0]}],"spawns":[{"enabled":"no"}]}""", MapDocumentRefusal.SchemaMalformed, "$.spawns[0].enabled")]
    [InlineData("""{"sculpt":[{"deltas":[0]}]}""", MapDocumentRefusal.SchemaMalformed, "$.sculpt[0].deltas")]
    [InlineData("""{"sculpt":[{"deltas":null}]}""", MapDocumentRefusal.SchemaMalformed, "$.sculpt[0].deltas")]
    [InlineData("""{"placements":[{"numericId":"0"}]}""", MapDocumentRefusal.ValueOutsideRange, "$")]
    public void Tile_refusals_carry_the_first_fault_and_tile_context(string input, MapDocumentRefusal reason, string? field)
    {
        var error = Assert.Throws<MapDocumentException>(() => Parse(input));
        Assert.Equal(reason, error.Reason);
        Assert.Equal(field, error.FieldPath);
        Assert.Equal("test", error.SourceName);
        Assert.Equal(MapTileFile.PathOf("test", Coord, "hash"), error.Path);
        Assert.Equal(Coord, error.Tile);
    }

    [Fact]
    public void A_broken_surrogate_prevents_the_converter_from_reading_a_numeric_id()
    {
        Assert.Throws<InvalidOperationException>(() => Parse("""{"placements":[{"numericId":"\uD800"}]}"""));
    }

    [Fact]
    public void Null_sculpt_row_fails_before_the_next_rows_invalid_delta_count()
    {
        Assert.Throws<NullReferenceException>(() => Parse("""{"sculpt":[null,{"deltas":[]}]}"""));
    }

    [Fact]
    public void Whole_map_preserves_entity_order_and_keeps_the_last_sculpt_at_a_coordinate()
    {
        string deltas = string.Concat(Enumerable.Repeat(",0", 1023));
        string json = """
            {"formatVersion":9,"id":"example","bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},
            "placements":[{"id":"b","kind":"kit"},{"id":"a","kind":"kit"}],
            "spawns":[{"id":"s","archetypeId":"arch"}],"playerSpawns":[{"id":"p"}],
            "terrainOverrides":{"cellSize":0.5,"tiles":[
            """ + Sculpt(-1, 1, "1") + "," + Sculpt(2, -1, "-0") + "," + Sculpt(-1, 1, "2") + "]}}";
        MapDocument map = MapDocumentFile.LoadText(json);

        Assert.Equal(new[] { "b", "a" }, map.Placements.Select(row => row.Id));
        Assert.Equal("s", Assert.Single(map.Spawns).Id);
        Assert.Equal("p", Assert.Single(map.PlayerSpawns).Id);
        var tiles = map.TerrainOverrides!.Tiles;
        Assert.Equal(new[] { (2, -1), (-1, 1) }, tiles.Select(row => (row.TileX, row.TileZ)));
        Assert.Equal(0x80000000u, BitConverter.SingleToUInt32Bits(tiles[0].Deltas[0]));
        Assert.Equal(2f, tiles[1].Deltas[0]);

        string Sculpt(int x, int z, string first) => FormattableString.Invariant(
            $"{{\"tileX\":{x},\"tileZ\":{z},\"deltas\":[{first}{deltas}]}}");
    }

    static MapTileContent Parse(string input) => MapTileFile.Parse(input, "test", Coord, "hash", Registry);
}
