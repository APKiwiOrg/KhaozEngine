using System;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapTileWideCases
{
    internal sealed record Tile(MapTileCoord Coord, string[] Rows);
    internal sealed record World(int Size, Tile[] Tiles);
    static readonly string[] Keys = ["placements", "spawns", "playerSpawns", "sculpt"];
    static readonly int[] Sizes = [17, 31, 33];
    static readonly MapTileCoord[] Coords =
    [
        new(0, 0), new(-1, -1), new(0, -1), new(-1, 0), new(17, -16), new(-17, 19),
        new(12003, -13015), new(-12003, 13015), new(3, -15), new(-16, 2), new(15, 9), new(16, 9),
    ];

    internal static World Wide(int count, bool duplicate)
    {
        int size = Sizes[count % Sizes.Length];
        var tiles = new Tile[count];
        for (int i = 0; i < tiles.Length; i++)
        {
            var coord = Coords[(i + count * 5) % Coords.Length];
            int x = coord.X * size, z = coord.Z * size;
            string suffix = i.ToString(CultureInfo.InvariantCulture);
            string id = duplicate && i < 2 ? "duplicate" : "place" + suffix;
            string placements = count == 12 ? "" : Point(id, x, z, ""","kind":"kit","y":1,"yaw":-0,"scale":1.25,"tags":["z","a"]""");
            string spawns = "";
            if ((count + i) % 2 == 0)
            {
                string left = i % 2 == 0 ? """\uE000""" : """\uD800\uDC00""";
                string right = i % 2 == 0 ? """\uD800\uDC00""" : """\uE000""";
                spawns = Point(left + suffix, x + size - 1, z, ""","archetypeId":"npc","enabled":false""") + "," +
                    Point(right + suffix, x, z + size - 1, ",\"archetypeId\":\"npc\"");
            }
            string player = (count + i) % 3 == 0 ? "" :
                Point("start" + suffix, x + 1, z + 1, ""","yaw":1e-45,"tags":["walk","z"]""");
            string sculpt = Sculpt(new(CeilSixteenths(x), CeilSixteenths(z)), (uint)(count + i), "-0");
            tiles[i] = new(coord, [placements, spawns, player, sculpt]);
        }
        return new(size, tiles);
    }

    internal static string Globals(int size) =>
        FormattableString.Invariant($"{{\"formatVersion\":9,\"id\":\"wide\",\"tileSize\":{size}") +
        ""","bounds":{"minX":-500000,"minZ":-500000,"maxX":500000,"maxZ":500000},"playableBounds":{"minX":-500000,"minZ":-500000,"maxX":500000,"maxZ":500000},"resolverIdentity":{"payloadVersion":1,"resolverVersion":2}""" + ",\"supportRecipe\":\"AuthoredBindingsV2\"";

    internal static string Whole(World world)
    {
        var text = new StringBuilder(Globals(world.Size));
        for (int i = 0; i < Keys.Length - 1; i++)
            text.Append(",\"").Append(Keys[i]).Append("\":[").Append(Join(i)).Append(']');
        return text.Append(""","terrainOverrides":{"cellSize":0.5,"tiles":[""").Append(Join(3)).Append("]}}").ToString();

        string Join(int index) => string.Join(',', world.Tiles.Select(tile => tile.Rows[index]).Where(row => row.Length != 0));
    }

    internal static string TileText(Tile tile)
    {
        var text = new StringBuilder("{\"$schema\":\"wide\"");
        for (int i = 0; i < Keys.Length; i++)
            text.Append(",\"").Append(Keys[i]).Append("\":[").Append(tile.Rows[i]).Append(']');
        return text.Append('}').ToString();
    }

    internal static string RichTile(uint seed)
    {
        string text = Encoding.UTF8.GetString(MapTileCases.Input(false, "valid", seed));
        Insert("placements",
            """{"id":"rich-p","kind":"rich-kind","x":0.25,"z":0.5,"y":-0.25,"yaw":4.25,"scale":1.25,"tags":["rich-p-tag","second"],"numericId":"9223372036854775807","assetId":"rich-asset","displayName":"rich-display","supportBinding":{"kind":"Surface","surfaceId":"rich-surface","spaceId":"rich-space","referenceY":0.75,"searchBelow":1.25,"searchAbove":1.75}}""");
        Insert("spawns", """{"id":"rich-n","archetypeId":"rich-npc","x":1.25,"z":1.5,"tags":["rich-n-tag"],"enabled":false}""");
        Insert("playerSpawns", """{"id":"rich-s","x":2.25,"z":2.5,"yaw":5.25,"tags":["rich-s-tag"],"enabled":false}""");
        Insert("sculpt", Sculpt(new(1, 1), seed, "0.25"));
        return text;

        void Insert(string key, string row)
        {
            string name = $"\"{key}\":[";
            int first = text.IndexOf(name, StringComparison.Ordinal) + name.Length;
            text = text.Insert(first, text[first] == ']' ? row : row + ",");
        }
    }

    static string Point(string id, int x, int z, string members) =>
        FormattableString.Invariant($"{{\"id\":\"{id}\",\"x\":{x},\"z\":{z}{members}}}");

    static int CeilSixteenths(int value) => value < 0 ? value / 16 : (value + 15) / 16;

    static string Sculpt(MapTileCoord coord, uint seed, string first)
    {
        var text = new StringBuilder(FormattableString.Invariant($"{{\"tileX\":{coord.X},\"tileZ\":{coord.Z},\"deltas\":[")).Append(first);
        for (uint i = 1; i < 1024; i++)
            text.Append(i == seed % 29 + 1 ? ",1e-45" : ",0");
        return text.Append("]}").ToString();
    }
}
