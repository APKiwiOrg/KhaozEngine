using System;
using System.Collections.Generic;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.MetadataOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class LiveOracle
{
    internal static TileCommand[] Cases() =>
    [
        TileOracleInput.Live(7001, [1]), TileOracleInput.Live(7002, [2]),
        TileOracleInput.Live(7003, [3]), TileOracleInput.Live(7004, [4]),
        TileOracleInput.Live(7005, [5]), TileOracleInput.Live(7006, [6]),
        TileOracleInput.Live(7007, [7]), TileOracleInput.Live(7008, [8]),
        TileOracleInput.Live(7009, [9]), TileOracleInput.Live(7010, [10]),
    ];

    internal static TileRow[] Evaluate(in TileCommand input) => input.Payload[0] switch
    {
        1 => Header(false),
        2 => Catalog(),
        10 => Header(true),
        >= 3 and <= 9 => Body(input.Payload[0]),
        _ => throw new InvalidOperationException(),
    };

    private static TileRow N(uint id, uint value) => new(id, TileFieldType.U32, value);
    private static TileRow Flag(uint id, bool value) => new(id, TileFieldType.Bool, value ? 1u : 0u);
    private static TileRow Action(uint id, byte value) => new(id, TileFieldType.U8, value);

    private static TileRow[] Header(bool edited)
    {
        var rows = new List<TileRow>
        {
            N(1, 1), S(2, ""), S(3, ""), F(4, edited ? -0f : 1f), I(5, 1), F(6, 3f),
            new(7, TileFieldType.I64, 1), N(8, 0), N(9, edited ? 2u : 0u), N(10, 0),
        };
        if (edited)
        {
            rows.Add(Flag(12, true)); rows.Add(I(13, 3)); rows.Add(I(14, -1)); rows.Add(S(15, "AbC"));
            rows.Add(Flag(12, true)); rows.Add(I(13, 2)); rows.Add(I(14, 0)); rows.Add(S(15, null));
        }
        rows.Add(S(23, null)); rows.Add(S(24, ""));
        rows.Add(Action(25, 1)); rows.Add(Action(49, 1));
        return rows.ToArray();
    }

    private static TileRow[] Catalog() =>
    [
        N(1, 1), new(2, TileFieldType.U16, 9), S(3, "label"), Flag(4, false),
        new(5, TileFieldType.U16, 2), S(6, "soil"), S(7, "#ffffff"), S(8, null), S(9, null), S(10, null), S(11, null),
        Flag(12, false), Flag(14, true), Flag(15, true), F(16, -0f), Flag(17, false), I(19, 0), I(20, 0),
        Flag(21, false), Flag(23, false),
        N(29, 1), S(30, "oak"), S(31, "label"), Flag(32, false), S(33, "ash"), S(34, "tree"), S(35, "tree.glb"),
        S(36, null), I(37, 1), I(38, 1), I(39, 0), Flag(40, false), Flag(41, false),
        new(42, TileFieldType.F32, 0x7fc00123), N(43, 0), Flag(45, true), N(46, 1), Flag(47, false),
        Flag(57, false), Flag(59, true), N(60, 0),
    ];

    private static TileRow[] Body(byte edit)
    {
        bool heightOnly = edit is 5 or 6 or 7;
        var rows = new List<TileRow>
        {
            I(1, 0), I(2, 0), new(3, TileFieldType.U64), N(4, 1), Action(5, heightOnly ? (byte)1 : (byte)63),
        };
        byte[]? bytes = edit switch { 5 or 7 => new byte[8192], 8 => new byte[2], _ => null };
        if (edit == 5) bytes![0] = 37;
        if (edit == 8) bytes![0] = 1;
        rows.Add(new(6, TileFieldType.Bytes, Bytes: bytes, Present: bytes is not null));
        if (!heightOnly)
            for (uint id = 7; id <= 11; id++)
            {
                byte[]? data = edit == 8 && id == 11 ? new byte[4097] : edit == 8 && id == 9 ? new byte[0] : null;
                rows.Add(new(id, TileFieldType.Bytes, Bytes: data, Present: data is not null));
            }
        rows.Add(Flag(12, !heightOnly));
        if (!heightOnly)
        {
            rows.Add(N(13, edit is 3 or 4 ? 2u : edit == 9 ? 1u : 0u));
            if (edit == 9) rows.Add(Flag(14, false));
            if (edit is 3 or 4)
                for (int i = 0; i < 2; i++)
                {
                    rows.Add(Flag(14, true)); rows.Add(new(15, TileFieldType.I64, 7)); rows.Add(S(16, i == 0 ? "z" : "a"));
                    rows.Add(I(17, 0)); rows.Add(I(18, 0)); rows.Add(I(19, 0));
                    rows.Add(I(20, i == 0 ? (edit == 3 ? 5 : 1) : -1));
                    rows.Add(new(21, TileFieldType.U32, Present: i == 1));
                }
        }
        rows.Add(Flag(23, !heightOnly));
        if (!heightOnly)
        {
            rows.Add(N(24, edit == 9 ? 1u : 0u));
            if (edit == 9) rows.Add(Flag(25, false));
        }
        return rows.ToArray();
    }

    internal static string? Canonical(uint step) => step switch
    {
        7003 or 7004 => """{"rx":0,"rz":0,"planes":[null],"objects":[{"id":7,"archetypeId":"z","x":0,"z":0,"plane":0,"rotation":1},{"id":7,"archetypeId":"a","x":0,"z":0,"plane":0,"rotation":3}],"markers":[]}""",
        7008 => """{"rx":0,"rz":0,"planes":[{"heights":"AQA="}],"objects":[],"markers":[]}""",
        _ => null,
    };
}
