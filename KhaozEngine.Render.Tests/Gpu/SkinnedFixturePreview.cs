using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The preview a skinned fixture draws through. A native row traces its captures, and those of other fixtures, once per renderer.</summary>
internal sealed class SkinnedFixturePreview(IGpuDevice device, int width, int height) : IDisposable
{
    internal readonly record struct Shot(ulong Digest, byte[] Pixels, int Width, int Height, RenderFrameStats Stats,
        (int Drawn, int Culled) Skins, FoliageFrameStats Foliage, string Backend);

    [ThreadStatic]
    static List<Shot>? s_trace;

    [ThreadStatic]
    static RendererKind s_renderer;

    [ThreadStatic]
    static List<Shot>? s_managed;

    readonly Render3DPreview _preview = new(device, width, height);

    internal Render3DPreview Preview => _preview;

    internal Scene3D Scene => _preview.Scene;

    /// <summary>Whether a native row traces the fixture that runs on this thread.</summary>
    internal static bool Traces => s_trace is not null;

    internal static List<Shot> Trace(RendererKind renderer, Action fixture)
    {
        string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
        Environment.SetEnvironmentVariable("KE_RENDERER", renderer == RendererKind.Native ? "native" : "managed");
        try
        {
            s_renderer = renderer;
            s_trace = [];
            fixture();
            return s_trace;
        }
        finally
        {
            s_trace = null;
            Environment.SetEnvironmentVariable("KE_RENDERER", previous);
        }
    }

    /// <summary>Runs a fixture with either renderer and holds native captures to the managed ones, with a digest of its own where one takes a new motion key.</summary>
    internal static void HoldOnNative(string name, Action fixture, ITestOutputHelper output, int[]? ownDigestShots = null, bool ownFields = false)
    {
        var managed = s_managed = Trace(RendererKind.Managed, fixture);
        List<Shot> native;
        try { native = Trace(RendererKind.Native, fixture); }
        finally { s_managed = null; }
        Assert.NotEmpty(native);
        Assert.Equal(managed.Select(shot => (shot.Stats, shot.Skins, shot.Foliage)),
            native.Select(shot => (shot.Stats, shot.Skins, shot.Foliage)));
        for (int i = 0; i < native.Count; i++)
            PairedPixelComparison.AssertWithinBar(managed[i].Digest, ownFields || ownDigestShots?.Contains(i) == true ? managed[i].Digest : native[i].Digest,
                managed[i].Pixels, native[i].Pixels, native[i].Width, native[i].Height, $"{name}_{i}",
                native[i].Backend, GoldenCompare.EvidenceDir(), output);
    }

    /// <summary>Whether managed drew this capture of the native trace with the same pixels.</summary>
    internal static bool ManagedDrew(byte[] pixels) =>
        s_managed is { } managed && s_trace!.FindIndex(shot => ReferenceEquals(shot.Pixels, pixels)) is >= 0 and var at
        && at < managed.Count && managed[at].Pixels.AsSpan().SequenceEqual(pixels);

    /// <summary>A snapshot of a fixture, added to the trace when there is one.</summary>
    internal static byte[] Snapshot(int width, int height, Action<Scene3D> setup, Action<Scene3D> drawFrame, int frames = 1,
        ShadowSettings? shadows = null)
    {
        if (s_trace is null) return Render3DSnapshot.Capture(width, height, setup, drawFrame, frames, shadows);
        byte[] pixels = [];
        Sequence(width, height, setup, (scene, _) => drawFrame(scene), frames, (_, capture) => pixels = capture.Rgba,
            warmupFrames: frames - 1, shadows);
        return pixels;
    }

    /// <summary>A sequence of a fixture, whose delivered frames are added to the trace when there is one.</summary>
    internal static void Sequence(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> drawFrame, int frames,
        Action<int, Render3DCapture> onFrame, int warmupFrames, ShadowSettings? shadows = null)
    {
        var trace = s_trace;
        Scene3D? drawn = null;
        Render3DSnapshot.CaptureSequence(width, height, scene =>
        {
            drawn = scene;
            if (trace is not null && s_renderer == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
            setup(scene);
        }, drawFrame, frames, (frame, capture) =>
        {
            if (trace is not null)
            {
                Assert.Equal(s_renderer, drawn!.LastFrameRenderer);
                trace.Add(Describe(drawn, capture.Rgba, width, height, GoldenCompare.GoldenBackendToken(capture.Backend)));
            }
            onFrame(frame, capture);
        }, warmupFrames, shadows);
    }

    /// <summary>The same for a capture that makes its own scene, which it hands to the given setup before the first frame.</summary>
    internal static byte[] Snapshot(int width, int height, Func<Action<Scene3D>, byte[]> capture)
    {
        if (s_trace is not { } trace) return capture(static _ => { });
        Scene3D? drawn = null;
        Shot shot = default;
        var observed = Render3DSnapshotRunner.FrameRecorded;
        Render3DSnapshotRunner.FrameRecorded = renderer =>
        {
            observed?.Invoke(renderer);
            Assert.Equal(s_renderer, renderer);
            shot = Describe(drawn!, [], width, height, GoldenCompare.GoldenBackendToken(GpuBackendSelector.Select()));
        };
        try
        {
            byte[] pixels = capture(scene =>
            {
                drawn = scene;
                if (s_renderer == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
            });
            trace.Add(shot with { Pixels = pixels });
            return pixels;
        }
        finally { Render3DSnapshotRunner.FrameRecorded = observed; }
    }

    /// <summary>The cascade atlas of the renderer that drew the last frame.</summary>
    internal static float[] ReadShadowMap(Scene3D scene) => scene.LastFrameRenderer == RendererKind.Native
        ? scene.ReadNativeShadowMap() : scene.DebugReadShadowMap(out _, out _);

    /// <summary>The point shadow rows that last from frame to frame, of the renderer that drew the last frame.</summary>
    internal static float[] ReadPointShadowAtlas(Scene3D scene) => scene.LastFrameRenderer == RendererKind.Native
        ? scene.ReadNativePointShadowAtlas(transient: false) : scene.DebugReadPointShadowAtlas(out _, out _);

    /// <summary>The motion target of the renderer that drew the last frame.</summary>
    internal static MotionTargetReadback ReadMotion(Scene3D scene) => scene.LastFrameRenderer == RendererKind.Native
        ? scene.ReadNativeMotionTarget() : scene.ReadMotionTargetForTests();

    /// <summary>The scene color of the renderer that drew the last frame, before the post passes.</summary>
    internal static float[] ReadSceneColor(IGpuDevice device, Scene3D scene)
    {
        if (scene.LastFrameRenderer == RendererKind.Managed) return TemporalTextureIo.Read(device, scene.ColorTargetsForTests.ColorTex);
        const uint kind = (uint)KHAOZ_RENDER_DIAGNOSTIC_SCENE_COLOR;
        var texels = new Half[scene.CopyNativeRecordedDiagnostics(kind, []) / Marshal.SizeOf<Half>()];
        scene.CopyNativeRecordedDiagnostics(kind, MemoryMarshal.AsBytes(texels.AsSpan()));
        return Array.ConvertAll(texels, channel => (float)channel);
    }

    /// <summary>The render-relative cascade matrices of the renderer that drew the last frame.</summary>
    internal static Matrix4x4[] ReadCascadeFit(Scene3D scene)
    {
        if (scene.LastFrameRenderer == RendererKind.Managed) return scene.CascadeFitRelativeForTests.ToArray();
        const uint kind = (uint)KHAOZ_RENDER_DIAGNOSTIC_CASCADE_RECEIVER_TAIL;
        const int countLane = 64;
        var tail = new float[scene.CopyNativeRecordedDiagnostics(kind, []) / sizeof(float)];
        scene.CopyNativeRecordedDiagnostics(kind, MemoryMarshal.AsBytes(tail.AsSpan()));
        return MemoryMarshal.Cast<float, Matrix4x4>(tail)[..(int)tail[countLane]].ToArray();
    }

    /// <summary>The atlas rows a light was given by the renderer that drew the last frame, or -1.</summary>
    internal static (int Base, int Transient) ReadPointShadowRows(Scene3D scene, int light)
    {
        if (scene.LastFrameRenderer == RendererKind.Managed)
            return (scene.PointShadowBaseSlotForLight(light), scene.PointShadowTransientSlotForLight(light));
        const uint kind = (uint)KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS;
        var records = new ModelRenderer.PointLightGpuData[scene.CopyNativeRecordedDiagnostics(kind, [])
            / ModelRenderer.PointLightRecordBytes];
        if (records.Length == 0) return (-1, -1);
        scene.CopyNativeRecordedDiagnostics(kind, MemoryMarshal.AsBytes(records.AsSpan()));
        return ((int)records[light].ShadowParams.X, (int)records[light].ShadowParams.W);
    }

    internal byte[] Capture(Action<Scene3D> draw) => Observe(device, Scene, _preview.Width, _preview.Height, () =>
    {
        _preview.Capture(draw);
        return _preview.ReadbackRgba();
    });

    /// <summary>Keeps the packet digests of a scene whose frames come before the capture that <see cref="Observe"/> runs.</summary>
    internal static void Follow(Scene3D scene)
    {
        if (s_trace is not null && s_renderer == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
    }

    /// <summary>Runs one capture of a scene and adds it to the trace, when there is one.</summary>
    internal static byte[] Observe(IGpuDevice device, Scene3D scene, int width, int height, Func<byte[]> capture)
    {
        Follow(scene);
        byte[] pixels = capture();
        if (s_trace is null) return pixels;
        Assert.Equal(s_renderer, scene.LastFrameRenderer);
        NativeRendererAtmosphereTests.CheckValidation(device);
        s_trace.Add(Describe(scene, pixels, width, height, GoldenCompare.GoldenBackendToken(device.Backend)));
        return pixels;
    }

    static Shot Describe(Scene3D scene, byte[] pixels, int width, int height, string backend) =>
        new(NativeRendererMotionTests.PacketDigest(scene), pixels, width, height,
            scene.LastFrameStats, (scene.DrawnSkinnedInstances, scene.CulledSkinnedInstances), scene.LastFoliageStats, backend);

    public void Dispose() => _preview.Dispose();
}
