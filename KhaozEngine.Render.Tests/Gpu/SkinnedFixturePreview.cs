using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The preview a skinned fixture draws through, whose captures a native row traces once per renderer.</summary>
internal sealed class SkinnedFixturePreview(IGpuDevice device, int width, int height) : IDisposable
{
    internal readonly record struct Shot(ulong Digest, byte[] Pixels, int Width, int Height, RenderFrameStats Stats, string Backend);

    [ThreadStatic]
    static List<Shot>? s_trace;

    [ThreadStatic]
    static RendererKind s_renderer;

    readonly Render3DPreview _preview = new(device, width, height);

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

    internal byte[] Capture(Action<Scene3D> draw)
    {
        if (s_trace is not null && s_renderer == RendererKind.Managed) Scene.EnableManagedFrameDigestCapture();
        _preview.Capture(draw);
        byte[] pixels = _preview.ReadbackRgba();
        if (s_trace is null) return pixels;
        Assert.Equal(s_renderer, Scene.LastFrameRenderer);
        NativeRendererAtmosphereTests.CheckValidation(device);
        s_trace.Add(new(NativeRendererMotionTests.PacketDigest(Scene), pixels, _preview.Width, _preview.Height,
            Scene.LastFrameStats, GoldenCompare.GoldenBackendToken(device.Backend)));
        return pixels;
    }

    public void Dispose() => _preview.Dispose();
}
