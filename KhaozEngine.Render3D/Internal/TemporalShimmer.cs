namespace KhaozEngine.Render3D.Internal;

/// <summary>Mirrors the bundled shimmer record's per-pixel exponential averages of signed luma drift and absolute swing.</summary>
internal static class TemporalShimmer
{
    /// <summary>The rate drift and swing average at for a display <paramref name="displayOverInternal"/> times the
    /// internal size per axis: one over the jitter's phase count (<see cref="TemporalJitter.PhaseCount"/>), so the
    /// record spans about one jitter cycle at every preset. The shader reads the ratio from the resolve uniforms'
    /// <c>Jitter.z</c>.</summary>
    public static float Rate(float displayOverInternal) => 1f / TemporalJitter.PhaseCount(displayOverInternal);
}
