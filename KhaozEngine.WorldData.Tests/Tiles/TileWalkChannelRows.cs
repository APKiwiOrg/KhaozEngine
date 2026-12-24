using System.Collections.Generic;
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
        if (TileChannelTables.Folder is { } folder) Write(folder, command);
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

    private static void Write(string folder, TileCommand command)
    {
        bool walk = command.Word(0) == BuildWalk;
        TileChannelTables.Write(folder, command.Step, walk ? "surfaces" : "sources", ["answer", .. walk ? SurfaceNames : SourceNames],
            Read(command).SelectMany((channel, answer) => channel.Rows.Select(row => ((int[])[answer], row))));
    }
}
