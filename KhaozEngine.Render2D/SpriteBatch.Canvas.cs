using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Render2D;

public sealed partial class SpriteBatch
{
    private SpriteBatchCanvas? _canvas;
    internal Action<CanvasRows>? CanvasRecorder { get; set; }

    /// <summary>The native canvas is available for an active pass with a compatible framebuffer.</summary>
    internal bool HasCanvas => _batchActive &&
        _cl is IGpuCommandListNativeRecording { FramebufferForNativeRecording: { } target } &&
        target.Outputs.SampleCount == 1 && target.Outputs.Colour.Length == 1 &&
        NativeCanvas.Token(_gd) != 0 && NativeCanvas.Token(_cl) != 0 && NativeCanvas.Token(target) != 0;

    internal IGpuDevice Device => _gd;
    internal IFrameTheme? FrameTheme { get; set; }

    private (uint X, uint Y, uint Width, uint Height)? CanvasScissor =>
        _scissorStack.Count == 0 ? null : _scissorStack[^1];

    internal Vector4? CanvasClipBounds => CanvasScissor is { } clip
        ? new Vector4(clip.X, clip.Y, clip.Width, clip.Height) : null;

    /// <summary>Gets writable rows in base device pixels, applying any remaining transform at submission.</summary>
    internal CanvasRows? OpenCanvas(out CanvasPassSpace space)
    {
        space = default;
        if (!HasCanvas) return null;

        var target = ((IGpuCommandListNativeRecording)_cl).FramebufferForNativeRecording!;
        space = CanvasPassSpace.FromProjection(Clip(_vp), _viewport, target.Width, target.Height);
        _canvas ??= new SpriteBatchCanvas(_gd);
        CanvasRows rows = _canvas.Open(target, space, _runs.RunCount, _runs.AllItems.Length, CanvasScissor, out bool opened);
        if (opened) _runs.BreakRun();
        return rows;
    }

    private void FlushCanvas(SpriteBatchCanvas canvas)
    {
        var factory = _gd.Factory;
        var state = (IGpuCommandListNativeRecording)_cl;
        var clip = CanvasScissor;
        var vertices = _runs.AllItems;
        IGpuBuffer? buffer = null;
        // A refused upload has drawn nothing yet, so it keeps the queued work.
        if (!vertices.IsEmpty)
        {
            buffer = AcquireFlushBuffer((uint)vertices.Length * VertexSizeBytes);
            _gd.UpdateBuffer<V>(buffer, 0, vertices);
            _stats.AddSpriteUpload((long)vertices.Length * VertexSizeBytes);
            _stats.Flushes++;
        }

        try
        {
            var runs = _runs.Runs;
            int group = 0;
            for (int run = 0; run <= runs.Count; run++)
            {
                if (group < canvas.Count && canvas.BeforeRun(group) == run)
                    canvas.Submit(group++, _cl, state, clip, CanvasRecorder);
                if (run == runs.Count) break;
                var (key, start, count) = runs[run];
                DrawSpriteRun(factory, buffer!, key, (uint)count, (uint)start);
            }
        }
        finally
        {
            canvas.Reset();
            _runs.Reset();
        }
    }

    private void DrawSpriteRun(IGpuResourceFactory factory, IGpuBuffer buffer, object key, uint count, uint start)
    {
        ResolveKey(key, out IGpuTexture tex, out IGpuPipeline pipeline);
        _texLastUsedFrame[tex] = _frame;
        if (!ReferenceEquals(tex, _lastBoundTex)) { _stats.TextureSwitches++; _lastBoundTex = tex; }
        _cl.SetPipeline(pipeline);
        _stats.DrawCalls++;
        BindAndDraw(factory, key, tex, buffer, count, start);
    }
}
