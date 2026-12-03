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

    internal static (string Id, string Variant)[] ShippedPrograms(bool matchingGrids) => matchingGrids
        ? [("temporal.detail-classify-store", ""), ("temporal.detail-resolve", ""), ("temporal.detail-update", "")]
        : [("temporal.detail-classify", ""), ("temporal.detail-resolve", ""), ("temporal.depth-visibility-store", ""),
            ("temporal.detail-update", "")];

    /// <summary>The recorded steps from the draw before the fine resolve through the next fine store draw.</summary>
    internal static string[] Recorded(RecordingGpuCommandList recorder, Scene3D scene) =>
        DetailSteps(recorder).Select(step => Name(scene, step)).ToArray();

    static string Name(Scene3D scene, RecordingGpuCommandList.Step step)
    {
        IGpuTexture visibility = scene.TemporalResolveRendererForTests!.VisibilityHistory
            .Texture(scene.TemporalHistory.WriteIndex);
        return step.Framebuffer is { } framebuffer
            ? Formats(framebuffer.Outputs.Colour)
            : ReferenceEquals(step.CopyDestination, visibility) ? VisibilityCopy : "copy";
    }

    internal static IEnumerable<RecordingGpuCommandList.Step> DetailSteps(RecordingGpuCommandList recorder)
    {
        List<RecordingGpuCommandList.Step> steps = recorder.Steps!;
        string?[] named = steps.Select(step => step.Framebuffer is { } framebuffer
            ? Formats(framebuffer.Outputs.Colour) : null).ToArray();
        int resolve = Array.IndexOf(named, Resolve);
        if (resolve < 1) return steps;
        int store = Array.IndexOf(named, Store, resolve + 1);
        return steps.GetRange(resolve - 1, (store < 0 ? steps.Count : store + 1) - (resolve - 1));
    }

    static string Formats(params GpuPixelFormat[] formats) => string.Join("+", formats);
}
