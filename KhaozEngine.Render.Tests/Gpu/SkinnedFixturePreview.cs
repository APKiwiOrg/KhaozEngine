using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The preview a skinned fixture draws through. A native row traces its captures, and those of other fixtures, once per renderer.</summary>
internal sealed class SkinnedFixturePreview(IGpuDevice device, int width, int height) : IDisposable
{
    internal readonly record struct Shot(ulong Digest, byte[] Pixels, int Width, int Height, RenderFrameStats Stats,
        (int Drawn, int Culled) Skins, string Backend);

    [ThreadStatic]
    static List<Shot>? s_trace;

    [ThreadStatic]
    static RendererKind s_renderer;

    readonly Render3DPreview _preview = new(device, width, height);

    internal Render3DPreview Preview => _preview;

    internal Scene3D Scene => _preview.Scene;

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

    internal byte[] Capture(Action<Scene3D> draw) => Observe(device, Scene, _preview.Width, _preview.Height, () =>
    {
        _preview.Capture(draw);
        return _preview.ReadbackRgba();
    });

    /// <summary>Runs one capture of a scene and adds it to the trace, when there is one.</summary>
    internal static byte[] Observe(IGpuDevice device, Scene3D scene, int width, int height, Func<byte[]> capture)
    {
        if (s_trace is not null && s_renderer == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
        byte[] pixels = capture();
        if (s_trace is null) return pixels;
        Assert.Equal(s_renderer, scene.LastFrameRenderer);
        NativeRendererAtmosphereTests.CheckValidation(device);
        s_trace.Add(new(NativeRendererMotionTests.PacketDigest(scene), pixels, width, height,
            scene.LastFrameStats, (scene.DrawnSkinnedInstances, scene.CulledSkinnedInstances),
            GoldenCompare.GoldenBackendToken(device.Backend)));
        return pixels;
    }

    public void Dispose() => _preview.Dispose();
}
