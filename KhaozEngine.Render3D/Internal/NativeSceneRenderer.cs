using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed class NativeSceneRenderer : IDisposable
{
    readonly NativeFramePacketWriter _writer = new();
    readonly NativeRendererHandle _renderer;
    internal NativeSceneAssets Assets { get; }
    internal NativeRendererHandle Handle => _renderer;

    internal NativeSceneRenderer(IGpuDevice device)
    {
        _renderer = NativeRendererHandle.Create(device);
        try { Assets = new NativeSceneAssets(_renderer); }
        catch { _renderer.Dispose(); throw; }
    }

    (int Width, int Height) _viewport;

    internal ulong? LastPacketDigest { get; private set; }

    internal void RegisterPrograms() => _renderer.RegisterPrograms();

    internal void RequireOwnerThread() => _renderer.RequireOwnerThread();

    internal void Prepare(in FrameView view, in NativeFrameViewInputs inputs,
        IReadOnlyList<SceneInstances.Instance> instances, MeshSlotMap meshes)
    {
        var packet = _writer.Write(in view, in inputs, instances, meshes, out _);
        LastPacketDigest = _renderer.Prepare(packet);
        _viewport = (inputs.ViewportWidth, inputs.ViewportHeight);
    }

    internal void RequirePreparedViewport(bool prepared, int width, int height)
    {
        if (!prepared || _viewport != (width, height))
            throw _renderer.CreateRefusal(NativeRendererRefusal.FrameNotPrepared,
                "Prepare the native frame at the recording viewport before opening the host command list.");
    }

    internal NativeRenderFailure Record(IGpuCommandList commands, IGpuFramebuffer target) =>
        _renderer.Record(commands, target);

    public void Dispose()
    {
        _renderer.Dispose();
        Assets.Clear();
    }
}
