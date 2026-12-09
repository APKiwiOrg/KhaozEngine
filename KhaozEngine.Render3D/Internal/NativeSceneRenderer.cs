using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal sealed class NativeSceneRenderer : IDisposable
{
    readonly NativeFramePacketWriter _writer = new();
    readonly NativeRendererHandle _renderer;
    internal NativeSceneAssets Assets { get; }
    internal ulong Token => _renderer.Token;

    internal NativeSceneRenderer(IGpuDevice device, GpuOutputDescription targetOutput)
    {
        _renderer = NativeRendererHandle.Create(device, targetOutput);
        try { Assets = new NativeSceneAssets(_renderer); }
        catch { _renderer.Dispose(); throw; }
    }

    (int Width, int Height) _viewport;
    int _preparedSamples = 1;

    internal ulong? LastPacketDigest { get; private set; }
    internal int LastRecordedSampleCount { get; private set; } = 1;

    internal void RegisterPrograms() => _renderer.RegisterPrograms();

    internal void RequireOwnerThread() => _renderer.RequireOwnerThread();

    internal void Prepare(in FrameView view, in NativeFrameViewInputs inputs,
        IReadOnlyList<SceneInstances.Instance> instances, NativeRigidVisibility visibility,
        in NativeFrameSettings settings, NativeFrameFeatures features, ReadOnlySpan<LineRenderer.LineVertex> lines)
    {
        var packet = _writer.Write(in view, in inputs, instances, visibility, in settings, features, lines, out _);
        LastPacketDigest = _renderer.Prepare(packet);
        _viewport = (inputs.ViewportWidth, inputs.ViewportHeight);
        _preparedSamples = (int)settings.Quality.sample_count;
    }

    internal void RequirePreparedViewport(bool prepared, int width, int height)
    {
        if (!prepared || _viewport != (width, height))
            throw _renderer.CreateRefusal(NativeRendererRefusal.FrameNotPrepared,
                "Prepare the native frame at the recording viewport before opening the host command list.");
    }

    internal NativeRenderFailure Record(IGpuCommandList commands, IGpuFramebuffer target)
    {
        var result = _renderer.Record(commands, target);
        if (result.Status == 0) LastRecordedSampleCount = _preparedSamples;
        return result;
    }

    internal int CopyPackedImage(khaoz_render_image_kind kind, Span<byte> destination) =>
        _renderer.CopyPackedImage(kind, destination);

    internal int CopyRecordedDiagnostics(uint kind, Span<byte> destination) =>
        _renderer.CopyRecordedDiagnostics(kind, destination);

    public void Dispose()
    {
        _renderer.Dispose();
        Assets.Clear();
    }
}
