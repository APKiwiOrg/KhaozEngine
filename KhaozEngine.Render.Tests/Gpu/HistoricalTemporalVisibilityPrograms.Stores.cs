using System;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static partial class HistoricalTemporalVisibilityPrograms
{
    /// <summary>The depth store that also writes the visibility history, for a Fine frame whose grids differ.</summary>
    static string TemporalDepthVisibilityStoreFragment() => TemporalStoreSplice(TemporalStoreSplice(ShaderSources.TemporalDepthStoreFrag,
        "layout(location=0) out vec4 oDepth;\n", @"layout(set=0, binding=4) uniform texture2D KeyShadowVisibility;
layout(location=1) out vec4 oVisibility;
"), "    oDepth = vec4(", TemporalVisibilityStoreGlsl("oVisibility", "texel", "Samp"), before: true);

    /// <summary>The validity pass that also writes previous depth and the visibility history, for matching grids.</summary>
    static string TemporalDetailClassifyStoreFragment(TemporalResolvePrecision precision) =>
        ShaderSources.TemporalDetailClassify(precision, @"layout(location=1) out vec4 oDepth;
layout(location=2) out vec4 oVisibility;
", @"    ivec2 storeTexel = ivec2(gl_FragCoord.xy);
    float storeNdcDepth = texelFetch(sampler2D(SceneDepth, LinearClamp), storeTexel, 0).r;
    vec2 storeMotion = texelFetch(sampler2D(MotionTex, LinearClamp), storeTexel, 0).rg;
    float storeViewDepth = temporalViewDepth(storeMotion, storeNdcDepth);
    oDepth = vec4(storeViewDepth + vUv.x * 1.0e-30, 0.0, 0.0, 1.0);
" + TemporalVisibilityStoreGlsl("oVisibility", "storeTexel", "LinearClamp"));

    // The source R8 code q is recovered exactly, and q plus a quarter code stores q under truncating and nearest
    // UNORM writes alike, so the attachment holds the byte the visibility copy would.
    static string TemporalVisibilityStoreGlsl(string output, string texel, string sampler) =>
        $"    float storeVisibilityCode = round(texelFetch(sampler2D(KeyShadowVisibility, {sampler}), {texel}, 0).r * 255.0);\n"
        + $"    {output} = vec4((storeVisibilityCode + 0.25) / 255.0, 0.0, 0.0, 1.0);\n";

    static string TemporalStoreSplice(string source, string anchor, string text, bool before = false)
    {
        int at = source.IndexOf(anchor, StringComparison.Ordinal);
        if (at < 0 || source.IndexOf(anchor, at + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("A splice anchor must occur exactly once.");
        int insert = before ? at : at + anchor.Length;
        return source[..insert] + text + source[insert..];
    }
}
