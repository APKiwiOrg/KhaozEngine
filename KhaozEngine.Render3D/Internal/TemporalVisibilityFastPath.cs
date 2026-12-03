using System;

namespace KhaozEngine.Render3D.Internal;

internal static class TemporalVisibilityFastPath
{
    /// <summary>Whether the binade boundary can make the two FXC jitter associations round differently.</summary>
    internal static bool SlowForBinade(int at, float jitter) =>
        at > 0 && (at & (at - 1)) == 0 && BitConverter.SingleToInt32Bits(jitter) > 0;
}
