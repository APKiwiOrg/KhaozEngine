using System;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class PublicationOracle
{
    internal static TileCommand[] Cases() =>
    [
        TileOracleInput.Scope(9001, [1]), TileOracleInput.Scope(9002, [2]), TileOracleInput.Scope(9003, [3]),
        TileOracleInput.Scope(9004, [4]), TileOracleInput.Scope(9005, [5]), TileOracleInput.Scope(9006, [6]),
        TileOracleInput.Scope(9007, [7]), TileOracleInput.Scope(9008, [8]), TileOracleInput.Scope(9009, [9]),
        TileOracleInput.Scope(9010, [10]), TileOracleInput.Scope(9011, [11]), TileOracleInput.Scope(9012, [12]),
        TileOracleInput.Scope(9013, [13]), TileOracleInput.Scope(9014, [14]), TileOracleInput.Scope(9015, [15]),
    ];

    internal static TileRow[] Evaluate(in TileCommand input) => input.Payload[0] switch
    {
        1 or 3 or 15 => Snapshot(1, true, height: 7),
        2 => Snapshot(2, true, refusal: 4),
        4 or 5 => Snapshot(3, true, height: 37),
        6 => Snapshot(4, true, height: 37),
        7 => Snapshot(5, false, height: 37),
        8 => Snapshot(5, false, refusal: 2),
        9 or 10 => Snapshot(5, false, transport: 1),
        11 => Snapshot(5, false, height: 37),
        12 => Snapshot(6, false, height: 37),
        13 or 14 => Snapshot(6, false, refusal: 5),
        _ => throw new InvalidOperationException(),
    };

    private static TileRow[] Snapshot(ulong generation, bool catalog, uint height = 0, uint refusal = 0, uint transport = 0) =>
    [
        new(1, TileFieldType.U64, generation),
        new(2, TileFieldType.Bool, catalog ? 1u : 0u),
        new(3, TileFieldType.U32, transport),
        new(4, TileFieldType.U32, refusal, Present: refusal != 0),
        new(5, TileFieldType.I32, height, Present: height != 0),
    ];
}
