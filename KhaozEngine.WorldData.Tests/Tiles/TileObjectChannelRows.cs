using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.ObjectChannelOracle;
using Channel = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle.Channel;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the Objects, Archetypes and world description steps from live documents and catalogs.</summary>
internal static class TileObjectChannelRows
{
    private static readonly string[] OriginNames = ["origin.x", "origin.z", "metres_per_tile"];

    private static readonly string[] ObjectNames =
    [
        "object_slot", "object_id", "archetype_key", "anchor_tile.x", "anchor_tile.z", "anchor_tile.plane", "raw_rotation",
        .. new[] { "resolved", "roof", "rotated_size_x", "rotated_size_z", "anchor_local_x", "anchor_local_z", "anchor_y", "yaw_radians" }
            .Select(name => "placement." + name),
    ];

    private static readonly string[] ArchetypeNames =
    [
        "key", "mesh", "lod_mesh", "source_name", "is_file", "roof", "size_x", "size_z", "yaw_offset_degrees", "collision", "tag_offset", "tag_count",
    ];

    private static readonly string[] WorldNames = ["plane_count", "metres_per_tile"];
    private static readonly string[] RegionNames = ["rx", "rz"];

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (TileChannelTables.Folder is { } folder) Write(folder, command, Read(command));
        var answers = command.Word(0) switch
        {
            BuildObjects => Objects(command),
            BuildArchetypes => ReadCatalogs(command).Select(Archetypes),
            _ => Descriptions(ReadWorlds(command)),
        };
        return TileOracleTests.AssertRows(command, [.. answers.SelectMany(WaterChannelOracle.Frame)]);
    }

    private static IEnumerable<Channel> Objects(TileCommand command)
    {
        int queries = 1;
        var live = new TileWorldDocument();
        var catalogs = new TileWorldCatalogs();
        foreach (var scene in PlacementOracle.Scenes(command, ref queries))
        {
            catalogs = TilePlacementParityTests.Apply(live, scene, catalogs);
            for (int at = queries; at < command.Payload.Length / sizeof(uint); at += GroundChannelOracle.QueryWords)
            {
                GroundChannelOracle.ReadQuery(command, at, out var key, out int plane);
                yield return Placed(live, catalogs, new(key.Rx, key.Rz), plane);
            }
        }
    }

    private static Channel Placed(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord region, int plane)
    {
        var origin = new TileCoord(region.OriginX, region.OriginZ, 0);
        var objects = live.GetRegion(region)!.Objects;
        return new(WaterChannelOracle.OriginRow(origin.X, origin.Z, live.TileSize),
            [[.. Enumerable.Range(0, objects.Count).Where(slot => objects[slot].Plane == plane).Select(slot => ObjectRow(
                [.. TilePlacementParityTests.Fields(TilePlacementParityTests.LiveRow(
                    live, catalogs, TilePlacementParityTests.Attached(region, (uint)slot, origin), out _), attached: true)],
                objects[slot].ArchetypeId))]]);
    }

    /// <summary>No load accepts an empty key, so the entries go into the catalogs as rows.</summary>
    private static Channel Archetypes(Archetype[] entries)
    {
        var catalogs = TileWorldCatalogs.FromRows(new([], [.. entries.Select(entry =>
            new TileCatalogRows.Archetype(entry.Key, entry.SourceName, entry.IsFile, new()
            {
                Id = entry.Id!, MeshRef = entry.Mesh!, LodMeshRef = entry.LodMesh, SizeX = entry.SizeX, SizeZ = entry.SizeZ,
                YawOffsetDegrees = entry.YawOffset, CollisionKind = (TileCollisionKind)entry.Collision, IsRoof = entry.Roof,
                Tags = entry.Tags?.ToList()!,
            }))]));
        var listed = catalogs.Archetypes.Keys.Where(key => catalogs.Archetype(key) is not null).Order(StringComparer.Ordinal)
            .Select(key => Current(catalogs, key)).ToArray();
        return ArchetypeRows(listed, listed.Length);
    }

    private static Archetype Current(TileWorldCatalogs catalogs, string key)
    {
        var live = catalogs.Archetype(key)!;
        var (source, isFile) = catalogs.ArchetypeOrigin(key);
        return new(key, live.Id, live.MeshRef, live.LodMeshRef, live.SizeX, live.SizeZ, live.YawOffsetDegrees, (int)live.CollisionKind,
            live.IsRoof, live.Tags?.ToArray(), source, isFile);
    }

    /// <summary>Edits one document from world to world, so that a later one deletes and creates regions.</summary>
    private static IEnumerable<Channel> Descriptions(Regions[] worlds)
    {
        var live = new TileWorldDocument();
        foreach (var world in worlds)
        {
            foreach (var gone in live.Regions.Keys.Except(world.Resident.Select(Coord)).ToArray()) live.DeleteRegion(gone);
            live.UnloadedRegionHashes.Clear();
            foreach (var key in world.Unloaded) live.UnloadedRegionHashes.Add(Coord(key), "AbC");
            (live.PlaneCount, live.TileSize, live.PlaneHeight) = (world.PlaneCount, world.TileSize, world.PlaneHeight);
            foreach (var key in world.Resident) live.GetOrCreateRegion(Coord(key));
            yield return WorldRows(live.PlaneCount, live.TileSize, Sorted(live.Regions.Keys), Sorted(live.UnloadedRegionHashes.Keys));
        }

        static RegionCoord Coord(LatticeOracle.Key key) => new(key.Rx, key.Rz);
        static LatticeOracle.Key[] Sorted(IEnumerable<RegionCoord> regions) =>
            [.. regions.OrderBy(region => region.Rz).ThenBy(region => region.Rx).Select(region => new LatticeOracle.Key(region.Rx, region.Rz))];
    }

    private static void Write(string folder, TileCommand command, Channel[] answers)
    {
        switch (command.Word(0))
        {
            case BuildObjects:
                Table("origins", OriginNames, answer => [answer.Origin]);
                Table("objects", ObjectNames, answer => answer.Tables[0]);
                break;
            case BuildArchetypes:
                Table("archetypes", ArchetypeNames, answer => answer.Tables[0]);
                Table("tags", ["tag"], answer => answer.Tables[1]);
                break;
            default:
                Table("worlds", WorldNames, answer => [answer.Origin]);
                Table("resident", RegionNames, answer => answer.Tables[0]);
                Table("unloaded", RegionNames, answer => answer.Tables[1]);
                break;
        }

        void Table(string name, string[] columns, Func<Channel, TileRow[][]> rows) => TileChannelTables.Write(folder, command.Step, name,
            ["answer", .. columns], answers.SelectMany((channel, answer) => rows(channel).Select(row => ((int[])[answer], row))));
    }
}
