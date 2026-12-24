using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.ReachChannelOracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the Walk and Reach channel steps by placing each surface in the live document.</summary>
internal static class TileWalkChannelRows
{
    private static readonly string[] SourceNames = ["rx", "rz", "plane", "object_slot", "surface_slot"];

    private static readonly string[] SurfaceNames =
    [
        .. SourceNames.Select(name => "source." + name), "object_id", "archetype_key", "anchor_tile.x", "anchor_tile.z", "anchor_tile.plane",
        "rotated_size_x", "rotated_size_z", "mesh_min_x", "mesh_max_x", "mesh_min_z", "mesh_max_z", "anchor_local_x", "anchor_local_z",
        "legacy_world_x", "legacy_world_z", "anchor_y", "local_height", "top_y", "cos_yaw", "sin_yaw", "roof", "valid",
    ];

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (Environment.GetEnvironmentVariable("KETT_ROWS") is { Length: > 0 } folder) Write(folder, command);
        var rows = new List<TileRow>();
        int queries = 1;
        foreach (var scene in WalkRowsOracle.Scenes(command, ref queries))
        {
            var live = new TileWorldDocument();
            var catalogs = TileWalkRowsParityTests.Apply(live, scene, new TileWorldCatalogs());
            for (int at = queries; at < command.Payload.Length / sizeof(uint);)
            {
                var region = new RegionCoord(LatticeOracle.Next(command, ref at), LatticeOracle.Next(command, ref at));
                int plane = LatticeOracle.Next(command, ref at);
                rows.AddRange(Frame(command.Word(0) == BuildWalk
                    ? new(Origin(region.OriginX, region.OriginZ, live.TileSize), [.. Surfaces(live, catalogs, region, plane)])
                    : new([], [.. Sources(live, catalogs, region, plane)])));
            }
        }
        return TileOracleTests.AssertRows(command, [.. rows]);
    }

    private static IEnumerable<TileRow[]> Surfaces(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord region, int plane) =>
        TileWalkRowsParityTests.LiveRows(live, catalogs, region, plane).Select(row => Declared([.. TileWalkRowsParityTests.Fields(row)]));

    private static IEnumerable<TileRow[]> Sources(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord region, int plane) =>
        live.LoadedRegions.Select(loaded => loaded.Coord).OrderBy(key => key.Rx).ThenBy(key => key.Rz)
            .SelectMany(key => Surfaces(live, catalogs, key, plane))
            .Where(row => Touches(row, region.OriginX, region.OriginZ, live.TileSize)).Select(Source);

    /// <summary>Every row of a step as text, for compare-tile-rows.py.</summary>
    private static void Write(string folder, TileCommand command)
    {
        bool walk = command.Word(0) == BuildWalk;
        using var file = new StreamWriter(Path.Combine(folder, $"{command.Step}-{(walk ? "surfaces" : "sources")}.managed.tsv")) { NewLine = "\n" };
        file.WriteLine(string.Join('\t', (string[])["answer", .. walk ? SurfaceNames : SourceNames]));
        foreach (var (answer, channel) in Read(command).Index())
            foreach (var row in channel.Rows)
                file.WriteLine(string.Join('\t', (string[])[Text(answer), .. row.Select(Spelled)]));

        static string Spelled(TileRow field) => field.Type switch
        {
            TileFieldType.F32 => $"0x{field.Bits:x8}",
            TileFieldType.I32 => Text((int)field.Bits),
            TileFieldType.RawUtf16LE => field.Text is null ? "absent" : "u" + string.Concat(field.Text.Select(unit => $"-{(int)unit:x4}")),
            _ => Text((long)field.Bits),
        };

        static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
