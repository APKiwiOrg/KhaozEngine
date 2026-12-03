using System.Collections.Generic;

namespace KhaozEngine.Tests.Gpu;

internal static class BundledRender3DFragmentKeys
{
    internal static IEnumerable<(string Id, string Variant, bool Discards)> All()
    {
        yield return ("ao.composite", "", true);
        yield return ("ao.horizon", "", false);
        foreach (var (id, variant, sites) in CoverageKeys())
            yield return (id, variant, sites != 0);
        yield return ("decal.ground", "", true);
        yield return ("decal.ground", "ambient-blob", true);
        foreach (string effect in new[] { "billboard", "distortion", "line", "particle" })
            yield return ($"effects.{effect}", "", false);
        foreach (string effect in new[] { "beam", "overlay-mesh", "textured-billboard", "trail" })
        {
            yield return ($"effects.{effect}", "", false);
            yield return ($"effects.{effect}", "visibility3", false);
            yield return ($"effects.{effect}-motion", "", false);
            yield return ($"effects.{effect}-motion", "visibility4", false);
        }
        foreach (var (id, variant) in FoliageKeys())
        {
            bool discards = id is not ("foliage.opaque" or "foliage.opaque-motion" or "foliage.prepared-opaque"
                or "foliage.prepared-opaque-motion" or "foliage.cascade" or "foliage.prepared-cascade");
            yield return (id, variant, discards);
        }
        foreach (var (id, variant) in GroundKeys())
            yield return (id, variant, false);
        foreach (var (id, variant) in ModelKeys())
            yield return (id, variant, true);
        foreach (var key in OutlineKeys())
            yield return key;
        foreach (string effect in new[] { "blit", "bloomBlur", "bloomBright", "bloomComposite", "distortionApply", "edge",
                     "edgeTemporal", "fxaa", "motionVectorsView", "palette", "tonemap", "transitionCrossfade", "transitionSolid" })
            yield return ($"post.{effect}", "", false);
        yield return ("post.tonemap", "grade", false);
        foreach (var key in ShadowKeys())
            yield return key;
        foreach (string effect in new[] { "background", "multi-scattering", "sky-view", "starfield", "transmittance" })
            yield return ($"sky.{effect}", "", false);
        foreach (var key in TemporalKeys())
            yield return key;
        foreach (var key in WaterKeys())
            yield return key;
    }

    internal static IEnumerable<(string Id, string Variant, int DiscardSites)> CoverageKeys()
    {
        foreach (string variant in new[] { "", "visibility3", "ambient3", "visibility3-ambient4" })
        {
            yield return ("coverage.model", variant, 1);
            yield return ("coverage.model-dissolve", variant, 2);
        }
        foreach (string variant in new[] { "", "visibility4", "ambient4", "visibility4-ambient5" })
        {
            yield return ("coverage.model-motion", variant, 1);
            yield return ("coverage.model-dissolve-motion", variant, 2);
        }
        yield return ("coverage.cascade", "", 0);
        yield return ("coverage.cascade-dissolve", "", 1);
        yield return ("coverage.cascade-dissolve-inverted", "", 1);
        yield return ("coverage.point", "", 2);
        yield return ("coverage.point-dissolve", "", 3);
        yield return ("coverage.point-dissolve-inverted", "", 3);
        yield return ("coverage.outline-full", "", 1);
        yield return ("coverage.outline-visible", "", 2);
    }

    internal static IEnumerable<(string Id, string Variant)> GroundKeys()
    {
        foreach (string material in new[] { "splat", "tile", "relief", "relief-hex" })
        {
            foreach (string variant in new[] { "", "visibility3", "ambient3", "visibility3-ambient4" })
                yield return ($"ground.{material}", variant);
            foreach (string variant in new[] { "", "visibility4", "ambient4", "visibility4-ambient5" })
                yield return ($"ground.{material}-motion", variant);
        }
    }

    internal static IReadOnlyList<string> FoliageCasterIds { get; } =
    [
        "foliage.cascade",
        "foliage.cascade-cutout",
        "foliage.prepared-cascade",
        "foliage.prepared-cascade-cutout",
        "foliage.prepared-point",
    ];

    internal static IEnumerable<(string Id, string Variant)> FoliageKeys()
    {
        foreach (string material in new[] { "lit", "opaque", "prepared-lit", "prepared-opaque" })
        {
            foreach (string variant in new[] { "", "visibility3", "ambient3", "visibility3-ambient4" })
                yield return ($"foliage.{material}", variant);
            foreach (string variant in new[] { "", "visibility4", "ambient4", "visibility4-ambient5" })
                yield return ($"foliage.{material}-motion", variant);
        }
        foreach (string id in FoliageCasterIds)
            yield return (id, "");
    }

    static IEnumerable<(string Id, string Variant)> ModelKeys()
    {
        foreach (string route in new[] { "rigid", "rigid-dissolve", "skinned", "skinned-dissolve" })
            foreach (string variant in new[] { "", "visibility3", "ambient3", "visibility3-ambient4" })
                yield return ($"model.{route}", variant);
        foreach (string route in new[] { "cpu-skinned-dissolve", "cpu-skinned", "rigid", "skinned-dissolve", "skinned" })
            foreach (string variant in new[] { "", "visibility4", "ambient4", "visibility4-ambient5" })
                yield return ($"model.{route}-motion", variant);
    }

    static IEnumerable<(string Id, string Variant, bool Discards)> OutlineKeys()
    {
        yield return ("outline.composite", "", false);
        yield return ("outline.rigid-full", "", true);
        yield return ("outline.rigid-visible", "", true);
        yield return ("outline.silhouette", "", true);
        yield return ("outline.silhouette", "visibility3", true);
        yield return ("outline.silhouette-motion", "", true);
        yield return ("outline.silhouette-motion", "visibility4", true);
        yield return ("outline.skinned-full", "", true);
        yield return ("outline.skinned-visible", "", true);
    }

    static IEnumerable<(string Id, string Variant, bool Discards)> ShadowKeys()
    {
        yield return ("shadow.cascade", "", false);
        yield return ("shadow.cascade-skinned", "", false);
        yield return ("shadow.point-clear", "", false);
        foreach (string route in new[] { "cascade-cutout", "cascade-dissolve", "cascade-skinned-dissolve", "point-dissolve", "point-skinned-dissolve" })
        {
            yield return ($"shadow.{route}", "", true);
            yield return ($"shadow.{route}-inverted", "", true);
        }
        yield return ("shadow.point", "", true);
        yield return ("shadow.point-skinned", "", true);
    }

    static IEnumerable<(string Id, string Variant, bool Discards)> TemporalKeys()
    {
        foreach (string pass in new[] { "accumulate", "accumulate-display", "debug", "probe", "resolve" })
        {
            yield return ($"temporal.{pass}", "checked", false);
            yield return ($"temporal.{pass}", "certified", false);
        }
        foreach (string pass in new[] { "depth-store", "depth-visibility-store", "detail-classify",
                     "detail-classify-store", "detail-debug", "detail-probe", "detail-resolve", "detail-update",
                     "prepare", "sharpen" })
            yield return ($"temporal.{pass}", "", false);
    }

    static IEnumerable<(string Id, string Variant, bool Discards)> WaterKeys()
    {
        yield return ("water.bounded", "", true);
        yield return ("water.caustic-field", "", false);
        yield return ("water.caustic-sheet", "", false);
        yield return ("water.caustic-subtract", "", false);
        yield return ("water.clipmap", "", true);
        yield return ("water.clipmap-triangle", "", true);
        yield return ("water.surface", "", true);
        yield return ("water.triangle", "", true);
    }
}
