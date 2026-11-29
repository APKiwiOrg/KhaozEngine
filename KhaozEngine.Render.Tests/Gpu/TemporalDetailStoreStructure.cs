using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A Fine frame's recorded passes from the validity pass to the fine store, as attachment formats and copies.</summary>
internal static class TemporalDetailStoreStructure
{
    const string VisibilityCopy = "visibility copy";

    static readonly string Resolve = Formats(TemporalFormats.HistoryColor, TemporalFormats.HistoryConfidence,
        TemporalFormats.HistoryColor, TemporalFormats.HistoryColor, TemporalFormats.HistoryColor, TemporalFormats.HistoryColor);

    static readonly string Store = Formats(TemporalFormats.HistoryColor);

    /// <summary>The separate depth draw and visibility copy, the validity pass storing both, or the depth draw storing both.</summary>
    internal static string[] Expected(TemporalDetailStores stores, bool matchingGrids) => stores switch
    {
        TemporalDetailStores.SeparateForTests => [Formats(TemporalFormats.DetailClassification), Resolve,
            Formats(TemporalFormats.PreviousDepth), VisibilityCopy, Store],
        _ when matchingGrids => [Formats(TemporalFormats.DetailClassification, TemporalFormats.PreviousDepth,
            ShadowVisibilityTargets.Format), Resolve, Store],
        _ => [Formats(TemporalFormats.DetailClassification), Resolve,
            Formats(TemporalFormats.PreviousDepth, ShadowVisibilityTargets.Format), Store],
    };

    /// <summary>The entry fragments <see cref="Expected"/>'s passes compile, as the renderer reports them.</summary>
    internal static string[] ExpectedFragments(TemporalDetailStores stores, bool matchingGrids, IGpuDevice device)
    {
        TemporalResolvePrecision precision = TemporalResolvePrecisionPolicy.For(device);
        string Gathered(string source) => TemporalVisibilityGatherPolicy.ForBackend(source, device.Backend);
        string resolve = Gathered(ShaderSources.TemporalDetailResolveFragment(precision));
        string classify = Gathered(ShaderSources.TemporalDetailClassifyFragment(precision));
        return stores switch
        {
            TemporalDetailStores.SeparateForTests => [classify, resolve, ShaderSources.TemporalDepthStoreFrag],
            _ when matchingGrids => [Gathered(ShaderSources.TemporalDetailClassifyStoreFragment(precision)), resolve],
            _ => [classify, resolve, ShaderSources.TemporalDepthVisibilityStoreFrag],
        };
    }

    /// <summary>The recorded steps from the draw before the fine resolve through the next fine store draw.</summary>
    internal static string[] Recorded(RecordingGpuCommandList recorder, Scene3D scene)
    {
        IGpuTexture visibility = scene.TemporalResolveRendererForTests!.VisibilityHistory
            .Texture(scene.TemporalHistory.WriteIndex);
        List<RecordingGpuCommandList.Step> steps = recorder.Steps!;
        string[] named = steps.Select(step => step.Framebuffer is { } framebuffer
            ? Formats(framebuffer.Outputs.Colour)
            : ReferenceEquals(step.CopyDestination, visibility) ? VisibilityCopy : "copy").ToArray();
        int resolve = Array.IndexOf(named, Resolve);
        if (resolve < 1) return named;
        int store = Array.IndexOf(named, Store, resolve + 1);
        return store < 0 ? named[(resolve - 1)..] : named[(resolve - 1)..(store + 1)];
    }

    static string Formats(params GpuPixelFormat[] formats) => string.Join("+", formats);
}
