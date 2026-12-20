using System;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class ResidencyOracle
{
    internal const byte Load = (byte)'L', Move = (byte)'M', Save = (byte)'S',
        Unload = (byte)'U', Delete = (byte)'D', Restore = (byte)'R';

    internal static TileCommand[] Cases() =>
    [
        TileOracleInput.Edit(10001, Encoding.UTF8.GetBytes("LM")),
        TileOracleInput.Edit(10002, Encoding.UTF8.GetBytes("LMS")),
        TileOracleInput.Edit(10003, Encoding.UTF8.GetBytes("LDR")),
        TileOracleInput.Unload(11001, Encoding.UTF8.GetBytes("LU")),
        TileOracleInput.Unload(11002, Encoding.UTF8.GetBytes("LMU")),
        TileOracleInput.Unload(11003, Encoding.UTF8.GetBytes("LMSU")),
        TileOracleInput.Delete(12001, Encoding.UTF8.GetBytes("D")),
        TileOracleInput.Delete(12002, Encoding.UTF8.GetBytes("LMD")),
        TileOracleInput.Reload(13001, Encoding.UTF8.GetBytes("L")),
        TileOracleInput.Reload(13002, Encoding.UTF8.GetBytes("LMSUL")),
    ];

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        bool known = true, resident = false, dirty = false, refused = false;
        uint indexed = 1, live = 0, saved = 1;
        foreach (byte operation in input.Payload)
        {
            switch (operation)
            {
                case Load:
                    resident = known;
                    live = saved;
                    break;
                case Move:
                    live = 9;
                    dirty = true;
                    break;
                case Save:
                    saved = live;
                    dirty = false;
                    break;
                case Unload:
                    if (dirty) { refused = true; break; }
                    indexed = live;
                    resident = false;
                    break;
                case Delete:
                    known = resident = false;
                    break;
                case Restore:
                    resident = true;
                    break;
                default:
                    throw new InvalidOperationException();
            }
        }
        string canonical = Canonical(indexed);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return
        [
            new(1, TileFieldType.Bool, known ? 1u : 0u),
            new(2, TileFieldType.Bool, resident ? 1u : 0u),
            new(3, TileFieldType.Bool, dirty ? 1u : 0u, Present: resident),
            new(4, TileFieldType.I32, live, Present: resident),
            new(5, TileFieldType.I32, indexed, Present: known),
            TileRow.String(6, TileFieldType.Utf8, known && !resident ? hash : null),
            new(7, TileFieldType.U32, 2, Present: refused),
            new(8, TileFieldType.I32, 0, Present: refused),
            new(9, TileFieldType.I32, 0, Present: refused),
        ];
    }

    internal static string Canonical(uint indexed) => indexed == 1
            ? """{"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[{"name":"gate","x":1,"z":2,"plane":0,"tags":["north"]}]}"""
            : """{"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[{"name":"gate","x":9,"z":2,"plane":0,"tags":["north"]}]}""";
}
