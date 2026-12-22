using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays Pathfinder steps through the shipping TilePathfinder and TileCollisionMap.</summary>
internal static class TilePathRows
{
    /// <summary>One search. Goals holds the single goal when the search is not ordered.</summary>
    private sealed record Query(bool Ordered, TileCoord Start, int Plane, int BodySize, int Radius, TileCoord[] Goals);

    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        uint operation = payload.ReadUInt32();
        if (operation is not (PathOracle.FindPathOperation or PathOracle.FindPathToAnyOperation))
            throw new InvalidDataException($"Unknown Pathfinder operation {operation}.");
        bool ordered = operation == PathOracle.FindPathToAnyOperation;
        var map = new TileCollisionMap(payload.ReadInt32());
        Query[] queries = TileMapParityTests.Many(payload, () => new Query(ordered, Tile(),
            payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32(),
            ordered ? TileMapParityTests.Many(payload, Tile) : [Tile()]));

        // One scratch for the whole step, so a small window also runs in storage that a larger one left behind.
        var scratch = new TilePathfinderScratch();
        List<TileRow> rows = [];
        while (payload.BaseStream.Position < payload.BaseStream.Length)
        {
            TileMapParityTests.Apply(payload, map);
            rows.AddRange(queries.SelectMany(query => Rows(map, scratch, query)));
        }
        return TileOracleTests.AssertRows(command, [.. rows]);

        TileCoord Tile() => new(payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32());
    }

    private static TileRow[] Rows(TileCollisionMap map, TilePathfinderScratch scratch, Query query)
    {
        scratch.ClearCounters();
        int goalIndex = -1;
        TilePath path;
        try
        {
            path = query.Ordered
                ? TilePathfinder.FindPathToAny(map, query.Plane, query.Start, query.Goals, query.BodySize, query.Radius, scratch, out goalIndex)
                : TilePathfinder.FindPath(map, query.Plane, query.Start, query.Goals[0], query.BodySize, query.Radius, scratch);
        }
        catch (ArgumentOutOfRangeException error)
        {
            return TileOutcomeRows.Failure(error);
        }
        return
        [
            new(1, TileFieldType.Bool, path.Reached ? 1u : 0u),
            new(2, TileFieldType.I32, (uint)goalIndex, Present: query.Ordered),
            .. Tile(3, path.End),
            new(6, TileFieldType.I64, (ulong)scratch.CellsExpanded),
            new(7, TileFieldType.I32, (uint)scratch.SearchesRun),
            new(8, TileFieldType.U32, (uint)path.Tiles.Count),
            .. path.Tiles.SelectMany(tile => Tile(9, tile)),
        ];

        static TileRow[] Tile(uint first, TileCoord tile) =>
        [
            new(first, TileFieldType.I32, (uint)tile.X),
            new(first + 1, TileFieldType.I32, (uint)tile.Z),
            new(first + 2, TileFieldType.I32, (uint)tile.Plane),
        ];
    }
}
