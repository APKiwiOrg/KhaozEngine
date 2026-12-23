using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;
using static KhaozEngine.Native.Interop.khaoz_render_temporal_entry;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Compares the state and uniforms of one resolved frame, which pixels and digests alone do not pin.</summary>
internal static class PairedResolveState
{
    internal static khaoz_render_temporal_resolve_diagnostics? Compare(Scene3D managed, Scene3D native,
        RecordingGpuCommandList trace)
    {
        var recorded = Recorded(native);
        var packed = Packed(native, KHAOZ_RENDER_IMAGE_TEMPORAL_RESOLVE);
        Assert.Equal(managed.ResolvedLastRenderForTests, recorded is not null);
        Assert.Equal(managed.ResolvedLastRenderForTests, packed.Length != 0);
        Assert.Equal(managed.FrameImageForTests.Slice(120, 8).ToArray(), Packed(native, KHAOZ_RENDER_IMAGE_MODEL_FRAME)[120..128]);
        if (recorded is not { } state)
        {
            NativeRendererMotionTests.Compare(managed, native, trace);
            return null;
        }

        var resolve = managed.TemporalResolveRendererForTests!;
        var expected = resolve.LastUniforms;
        Assert.Equal(UniformBytes(expected), packed);
        // The managed motion buffers exist only once a frame drew a rigid row.
        if (Packed(native, KHAOZ_RENDER_IMAGE_MOTION_SLOTS).Length != 0) NativeRendererMotionTests.Compare(managed, native, trace);
        else
        {
            Assert.Equal(0, managed.DrawnInstances);
            NativeRendererMotionTests.CompareState(managed, native);
        }

        Assert.Equal(managed.LastTemporalDiagnostics.FrameIndex, state.frame_index);
        Assert.Equal(resolve.LastEntry == TemporalResolveEntry.Fused ? KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED
            : KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT, (khaoz_render_temporal_entry)state.entry);
        Assert.Equal(managed.TemporalHistory.IsValid, state.history_valid != 0);
        Assert.Equal(expected.Jitter.W > 0, state.history_readable != 0);
        Assert.Equal(expected.Jitter.Z > 1, state.upscaled != 0);
        Assert.Equal(resolve.LastVisibilityDecisionSkipped, state.certified != 0);
        Assert.Equal(resolve.LastCurrentVisibilityFullyLit, state.visibility_fully_lit != 0);
        Assert.Equal(resolve.LastVisibilityUniforms.PreviousJitter,
            new Vector4(state.previous_jitter[0], state.previous_jitter[1], state.visibility_ready, 0));
        Assert.Equal((uint)managed.TemporalHistoryDetailInEffect, state.history_detail);
        Assert.Equal((uint)managed.TemporalHistoryDetailFallback, state.detail_fallback);

        float sharpness = managed.Post.Temporal.ResolvedSharpness;
        var sharpen = Packed(native, KHAOZ_RENDER_IMAGE_SHARPEN);
        Assert.Equal(sharpness > 0, state.sharpened != 0);
        Assert.Equal(sharpness > 0 ? 16 : 0, sharpen.Length);
        if (sharpness > 0) AssertUploaded(trace, sharpen);
        AssertUploaded(trace, Packed(native, KHAOZ_RENDER_IMAGE_TEMPORAL_DEPTH_STORE));
        return state;
    }

    internal static khaoz_render_temporal_resolve_diagnostics? Recorded(Scene3D native)
    {
        khaoz_render_temporal_resolve_diagnostics state = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1));
        int written = native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_RESOLVE, bytes);
        if (written == 0) return null;
        Assert.Equal(bytes.Length, written);
        return state;
    }

    internal static khaoz_render_temporal_diagnostics Temporal(Scene3D native)
    {
        khaoz_render_temporal_diagnostics state = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1));
        Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL, bytes));
        return state;
    }

    /// <summary>The resolve uniforms of the last view, empty when it did not resolve.</summary>
    internal static byte[] Uniforms(Scene3D scene)
    {
        if (scene.LastFrameRenderer == RendererKind.Native) return Packed(scene, KHAOZ_RENDER_IMAGE_TEMPORAL_RESOLVE);
        return scene.ResolvedLastRenderForTests ? UniformBytes(scene.TemporalResolveRendererForTests!.LastUniforms) : [];
    }

    static byte[] UniformBytes(TemporalResolveUniforms uniforms) =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<TemporalResolveUniforms>(in uniforms)).ToArray();

    static byte[] Packed(Scene3D native, khaoz_render_image_kind kind)
    {
        var image = new byte[native.CopyNativePackedImage(kind, [])];
        Assert.Equal(image.Length, native.CopyNativePackedImage(kind, image));
        return image;
    }

    static void AssertUploaded(RecordingGpuCommandList trace, byte[] image) =>
        Assert.Contains(trace.Uploads, upload => upload.Data.AsSpan().SequenceEqual(image));
}
