using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal static class TileValueEquality
{
    internal static bool SameBits(float? a, float? b) => a.HasValue == b.HasValue &&
        BitConverter.SingleToUInt32Bits(a.GetValueOrDefault()) == BitConverter.SingleToUInt32Bits(b.GetValueOrDefault());

    internal static bool SameTags(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (a is null || b is null) return a == b;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}
