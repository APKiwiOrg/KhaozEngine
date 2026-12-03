using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A separately compiled specialization of the shared accumulation. Only the visibility decision becomes
/// false. Its unused declarations and helpers are removed to match the compact layout, the shimmer score's shadow
/// evidence with them, so the score there reads the luma record alone. Every other release stays unchanged.</summary>
internal static partial class HistoricalTemporalVisibilityPrograms
{
    internal static string WithoutDecision(string source)
    {
        const string first = "    bool visibilityReleased = ";
        const string last = "    if (visibilityReleased) lockValue = 0.0;";
        int start = source.IndexOf(first, StringComparison.Ordinal);
        if (start < 0) return source;
        int end = source.IndexOf(last, start, StringComparison.Ordinal);
        if (end < 0 || source.IndexOf(first, start + first.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("The visibility specialization requires one complete decision.");
        string certified = source[..start] + "    bool visibilityReleased = false;\n" + source[end..];
        return certified.Replace(ShaderSources.TemporalResolveVisibilityBindingsGlsl, string.Empty, StringComparison.Ordinal)
            .Replace(ShaderSources.TemporalAccumulateVisibilityBindingsGlsl, string.Empty, StringComparison.Ordinal)
            .Replace(ShaderSources.TemporalVisibilityGlsl, string.Empty, StringComparison.Ordinal)
            .Replace(ShaderSources.TemporalShimmerVisibilityGlsl, string.Empty, StringComparison.Ordinal);
    }

    internal static IEnumerable<ShippedGraphicsProgram> WithShippedGraphicsPrograms()
        => ShippedShaderPrograms.GraphicsPrograms().Concat(GraphicsPrograms());

    internal static string RestoreDecision(string source)
    {
        if (!source.Contains("bool visibilityReleased = false;", StringComparison.Ordinal)) return source;
        foreach (var program in OrdinaryPrograms())
            if (source == WithoutDecision(program.FragmentGlsl)) return program.FragmentGlsl;
        throw new InvalidOperationException("The archived input does not match a known compact temporal program.");
    }

    internal static IEnumerable<ShippedGraphicsProgram> GraphicsPrograms()
    {
        foreach (var program in OrdinaryPrograms())
        {
            yield return program;
            if (program.FragmentGlsl.Contains("bool visibilityReleased = ", StringComparison.Ordinal))
                yield return new(program.Name + "FullyLit", program.VertexGlsl, WithoutDecision(program.FragmentGlsl));
        }
        foreach (var program in TemporalDetailPrograms()) yield return program;
    }

    static IEnumerable<ShippedGraphicsProgram> OrdinaryPrograms()
    {
        yield return new("PostTemporalSharpen", ShaderSources.FullscreenVert, ShaderSources.TemporalSharpenFrag);
        yield return new("TemporalResolve", ShaderSources.FullscreenVert, ShaderSources.TemporalResolveFrag);
        yield return new("TemporalDepthStore", ShaderSources.FullscreenVert, ShaderSources.TemporalDepthStoreFrag);
        yield return new("TemporalDebugView", ShaderSources.FullscreenVert, ShaderSources.TemporalDebugFrag);
        yield return new("TemporalCountProbe", ShaderSources.FullscreenVert, ShaderSources.TemporalProbeFrag);
        yield return new("TemporalPrepare", ShaderSources.FullscreenVert, ShaderSources.TemporalPrepareFrag);
        yield return new("TemporalAccumulate", ShaderSources.FullscreenVert, ShaderSources.TemporalAccumulateFrag);
        yield return new("TemporalResolveHalf", ShaderSources.FullscreenVert, ShaderSources.TemporalResolveHalfFrag);
        yield return new("TemporalAccumulateHalf", ShaderSources.FullscreenVert,
            ShaderSources.TemporalAccumulateHalfFrag);
        yield return new("TemporalDebugViewHalf", ShaderSources.FullscreenVert, ShaderSources.TemporalDebugHalfFrag);
        yield return new("TemporalCountProbeHalf", ShaderSources.FullscreenVert, ShaderSources.TemporalProbeHalfFrag);
        yield return new("TemporalAccumulateAtDisplaySize", ShaderSources.FullscreenVert,
            ShaderSources.TemporalAccumulateAtDisplaySizeFrag);
        yield return new("TemporalAccumulateAtDisplaySizeHalf", ShaderSources.FullscreenVert,
            ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag);
    }
}
