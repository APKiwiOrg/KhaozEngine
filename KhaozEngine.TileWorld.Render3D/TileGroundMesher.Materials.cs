using System;

namespace KhaozEngine.TileWorld;

public static partial class TileGroundMesher
{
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
