using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Render3D;

/// <summary>Owns the headless scene and submission loop shared by final-frame and sequence captures. Each frame
/// is prepared at the capture size with <see cref="Scene3D.PrepareFrame(int,int)"/>, so bound water needs no
/// preparation in the draw callback. A callback that already prepared at that size stays valid because
/// preparation is latched per frame.</summary>
internal static class Render3DSnapshotRunner
{
    [field: ThreadStatic]
    internal static Action<RendererKind?>? FrameRecorded { get; set; }

    internal static void Validate(int width, int height, int frames, int warmupFrames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(warmupFrames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(warmupFrames, frames);
        if ((long)width * height > Array.MaxLength / 4)
            throw new ArgumentOutOfRangeException(nameof(width), "the RGBA8 image exceeds the maximum array length.");
    }

    internal static void Capture(int width, int height, Action<Scene3D> setup,
        Action<Scene3D, int> drawFrame, int frames, Action<int, Render3DCapture> onFrame,
        int firstReadbackFrame, ShadowSettings? shadows, bool measureGpuTime, bool finalFrameOnly = false)
    {
        RendererKind? request = RendererSelection.ReadRequest(null);
        RendererSelection.RequireManagedForGoldenBake(request);

        // A headless host has no AppWindow to register the native backend. Keep providers already seated by
        // the caller, and register both the resolved backend and the platform's fallback only when absent.
        GpuBackends.RegisterResolvedIfUnregistered();
        // Keep the original snapshot's no-depth, no-sync, standard clip-Y headless options.
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice gd = gpu.GpuDevice;
        RendererKind renderer = RendererSelection.ResolveRequest(gd, request);
        RendererSelection.RequireManagedForGoldenBake(renderer);
        if (finalFrameOnly)
        {
            frames = Math.Max(renderer == RendererKind.Native ? 2 : 1, frames);
            firstReadbackFrame = frames - 1;
        }
        var factory = gd.Factory;
        using IGpuTexture target = factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using IGpuFramebuffer framebuffer = factory.CreateFramebuffer(null, target);
        var oceanDiagnostic = OceanSnapshotDiagnostics.Current;
        using var scene = new Scene3D(gd, framebuffer.Outputs, shadows, renderer: renderer,
            keepNativeUploads: oceanDiagnostic is not null);
        using IGpuCommandList commands = factory.CreateCommandList();
        var tail = commands as IGpuCommandListTimestampEnd;
        bool timeCapture = measureGpuTime && firstReadbackFrame < frames && gd.Capabilities.SupportsTimestamps
            && gd.Capabilities.SupportsCompletionFences && tail is not null;
        using IGpuTimestampPool? pool = timeCapture ? factory.CreateTimestampPool(2) : null;
        using IGpuFence? completion = timeCapture ? factory.CreateFence() : null;
        var timing = pool is not null ? new SnapshotGpuTiming(pool, completion!, tail!) : null;
        try
        {
            setup(scene);
            for (int frame = 0; frame < frames; frame++)
            {
                scene.Begin();
                drawFrame(scene, frame);
                // Producers run before opening the render list. Nested recording corrupts Direct3D11's
                // immediate context, and PrepareFrame also advances pending temporal diagnostics. The capture
                // owns its image size, so bound water targets are prepared at that size.
                scene.PrepareFrame(width, height);
                bool timed = false;
                using (GpuRecording.Open(gd, commands, "Render3DSnapshot.Capture"))
                {
                    timed = frame >= firstReadbackFrame && timing?.Begin(commands) == true;
                    scene.RenderInternal(commands, width, height, framebuffer);
                    if (timed) timing!.End();
                }
                if (timed) gd.Submit(commands, completion!);
                else gd.Submit(commands);
                FrameRecorded?.Invoke(scene.LastFrameRenderer);
                oceanDiagnostic?.Submitted(scene, frame);
                if (frame < firstReadbackFrame) continue;
                byte[] rgba = GpuReadback.ToRgba(gd, target, width, height);
                oceanDiagnostic?.Delivered(scene, gd, target, rgba);
                onFrame(frame, new Render3DCapture(rgba, width, height, gd.Backend)
                {
                    Renderer = scene.LastFrameRenderer,
                    GpuTimeMs = timed ? timing!.Resolve() : null,
                });
            }
        }
        finally
        {
            // Also drain an all-warm-up sequence or a callback failure before disposing the command list.
            gd.WaitForIdle();
        }
    }
}
