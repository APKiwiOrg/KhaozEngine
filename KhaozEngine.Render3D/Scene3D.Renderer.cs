using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeSceneRenderer? _nativeRenderer;

    /// <summary>The renderer that last attempted recording, including a native refusal, or null before recording.</summary>
    public RendererKind? LastFrameRenderer { get; private set; }

    internal ulong? LastNativePacketDigest => _nativeRenderer?.LastPacketDigest;

    internal void RenderInternal(IGpuCommandList commands, int width, int height, IGpuFramebuffer target)
    {
        if (_nativeRenderer is null)
        {
            LastFrameRenderer = RendererKind.Managed;
            RecordManagedFrame(commands, width, height, target);
            _profiling?.ThrowIfFailed();
            return;
        }

        if (!TryRecordNativeFrame(commands, width, height, target, out var failure))
            throw failure.ToException();
    }

    void PrepareNativeFrame(NativeSceneRenderer native, int width, int height)
    {
        native.RequireOwnerThread();
        if (_framePrepared)
        {
            native.RequirePreparedViewport(_framePrepared, width, height);
            return;
        }

        RequireClosedForPreparation();
        var (internalWidth, internalHeight) = ComputeTargetSize(Post, width, height);
        Camera.AspectRatio = (float)width / height;
        LatchFrameViewAtSize(width, height, internalWidth, internalHeight);
        var inputs = new NativeFrameViewInputs(0, 0, width, height, width, height,
            ActiveCamera.Eye, _cameraCutRequested, EffectTimeSeconds);
        native.Prepare(in _currentFrameView, in inputs, _instances.Items, _slots);
        _cameraCutRequested = false;
        _framePrepared = true;
    }

    internal bool TryRecordNativeFrame(IGpuCommandList commands, int width, int height, IGpuFramebuffer target,
        out NativeRenderFailure failure)
    {
        NativeSceneRenderer native = _nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first.");
        native.RequireOwnerThread();
        native.RequirePreparedViewport(_framePrepared, width, height);
        failure = native.Record(commands, target);
        LastFrameRenderer = RendererKind.Native;
        return failure.Status == 0;
    }
}
