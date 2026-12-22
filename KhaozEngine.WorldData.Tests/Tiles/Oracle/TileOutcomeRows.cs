using System;
using System.Runtime.ExceptionServices;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>The two fields that replace the product fields of a failed query, for the oracle and the managed replay.</summary>
internal static class TileOutcomeRows
{
    internal static TileRow[] Failure(Exception error)
    {
        Type type = error.GetType();
        ulong kind = 0;
        if (type == typeof(ArgumentOutOfRangeException)) kind = (ulong)KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE;
        else if (type == typeof(IndexOutOfRangeException)) kind = (ulong)KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE;
        else if (type == typeof(NullReferenceException)) kind = (ulong)KHAOZ_TILES_OUTCOME_NULL_REFERENCE;
        else if (type == typeof(InvalidOperationException)) kind = (ulong)KHAOZ_TILES_OUTCOME_INVALID_OPERATION;
        else ExceptionDispatchInfo.Throw(error);
        return
        [
            new(900, TileFieldType.U8, kind),
            TileRow.String(901, TileFieldType.Utf8, (error as ArgumentException)?.ParamName),
        ];
    }
}
