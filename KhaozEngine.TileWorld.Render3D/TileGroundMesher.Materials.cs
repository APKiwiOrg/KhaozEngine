using System;
using System.Numerics;

namespace KhaozEngine.TileWorld;

// The corner rules as public questions. The mesh itself comes from the native mesher, which states the same rules.
public static partial class TileGroundMesher
{
    /// <summary>The material at a lattice corner: the underlay id shared by the most of the up-to-four tiles
    /// that touch it, ties broken by the LOWER id, and 0 when none of them has a visible underlay. Void tiles and
    /// underlays hidden by unmarked full overlays are excluded, exactly as <see cref="CornerColor"/> excludes them.
    /// A <see cref="TileSettings.NoDraw"/> tile still decides the material at the corners it touches and the ground
    /// stays continuous across a hole punched for an object floor. The rule reads the global grid and breaks its
    /// ties without reference to which tile is asking, so every tile sharing a corner picks the same material
    /// there and the corner cannot seam.</summary>
    public static ushort CornerMaterial(TileWorldDocument doc, int worldX, int worldZ, int plane)
    {
        ArgumentNullException.ThrowIfNull(doc);

        Span<ushort> ids = stackalloc ushort[4];
        Span<int> counts = stackalloc int[4];
        int distinct = 0;
        for (int dz = -1; dz <= 0; dz++)
            for (int dx = -1; dx <= 0; dx++)
            {
                ushort underlay = VisibleUnderlay(doc, worldX + dx, worldZ + dz, plane);
                if (underlay == 0) continue;
                int at = 0;
                while (at < distinct && ids[at] != underlay) at++;
                if (at == distinct)
                {
                    ids[distinct] = underlay;
                    counts[distinct] = 0;
                    distinct++;
                }
                counts[at]++;
            }

        ushort best = 0;
        int bestCount = 0;
        for (int i = 0; i < distinct; i++)
        {
            if (counts[i] < bestCount) continue;
            if (counts[i] == bestCount && ids[i] >= best) continue;
            best = ids[i];
            bestCount = counts[i];
        }
        return best;
    }

    /// <summary>The brightness multiplier at a lattice corner: the mean of <see cref="TileColors.Jitter"/> over
    /// the same visible underlays <see cref="CornerMaterial"/> counts, so the ground varies softly across a corner instead of
    /// stepping at every tile edge, and 1 when none of them has an underlay. It is a MULTIPLIER the shader
    /// applies to the sampled albedo, so no jitter is 1 and never 0: a vertex carrying 0 renders black. That is
    /// why <paramref name="amplitude"/> is refused at 1 and above, which leaves every answer inside (0, 2).</summary>
    public static float CornerJitter(
        TileWorldDocument doc,
        int worldX,
        int worldZ,
        int plane,
        float amplitude = TileColors.DefaultJitterAmplitude)
    {
        ArgumentNullException.ThrowIfNull(doc);
        CheckedAmplitude(amplitude, nameof(amplitude));

        float sum = 0f;
        int count = 0;
        for (int dz = -1; dz <= 0; dz++)
            for (int dx = -1; dx <= 0; dx++)
            {
                int tx = worldX + dx;
                int tz = worldZ + dz;
                if (VisibleUnderlay(doc, tx, tz, plane) == 0) continue;
                sum += TileColors.Jitter(tx, tz, plane, amplitude);
                count++;
            }
        return count == 0 ? 1f : sum / count;
    }

    // The underlay seen by its neighbours. NoDraw remains visible for blending because another object supplies
    // that tile's surface. A drawn full overlay hides the underlay, so carrying it into a neighbouring tile would
    // make an exact overlay boundary grade into the material below it. Feathered overlays expose that material.
    static ushort VisibleUnderlay(TileWorldDocument doc, int x, int z, int plane)
    {
        ushort underlay = doc.GetUnderlay(x, z, plane);
        if (underlay == 0) return 0;
        bool drawnFullOverlay = (doc.GetSettings(x, z, plane) & TileSettings.NoDraw) == 0
            && (doc.GetSettings(x, z, plane) & TileSettings.FeatherOverlay) == 0
            && doc.GetOverlay(x, z, plane) != 0
            && doc.GetOverlayShape(x, z, plane) == TileOverlayShape.Full;
        return drawnFullOverlay ? (ushort)0 : underlay;
    }

    /// <summary>The amplitude back, or a throw: it runs from 0 (no jitter) up to but not including 1, so the
    /// multiplier stays strictly positive and no vertex can carry the 0 that renders black. NaN is refused by the
    /// same test.</summary>
    internal static float CheckedAmplitude(float amplitude, string parameterName) =>
        amplitude >= 0f && amplitude < 1f
            ? amplitude
            : throw new ArgumentOutOfRangeException(
                parameterName, amplitude, "the jitter amplitude runs from 0 up to but not including 1.");
}
