using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeSceneRenderer? _nativeRenderer;
    NativeFramePacketWriter? _managedFramePacket;

    /// <summary>The renderer that last attempted recording, including a native refusal, or null before recording.</summary>
    public RendererKind? LastFrameRenderer { get; private set; }

    internal ulong? LastNativePacketDigest => _nativeRenderer?.LastPacketDigest;
    internal ulong? LastManagedPacketDigest { get; private set; }

    internal void EnableManagedFrameDigestCapture() => _managedFramePacket ??= new();

    internal ReadOnlySpan<byte> LastManagedFramePacket =>
        _managedFramePacket is { } packet ? packet.Packet : default;

    internal int CopyNativePackedImage(khaoz_render_image_kind kind, Span<byte> destination) =>
        (_nativeRenderer ?? throw new InvalidOperationException("Select the native renderer first."))
        .CopyPackedImage(kind, destination);

    NativeFrameViewInputs FramePacketInputs(int width, int height) =>
        new(0, 0, width, height, width, height, ActiveCamera.Eye, _cameraCutRequested, EffectTimeSeconds);

    void CaptureManagedFrameDigest(int width, int height)
    {
        if (_managedFramePacket is not { } packet) return;

        var inputs = FramePacketInputs(width, height);
        var settings = new NativeFrameSettings(Post);
        var features = CaptureNativeFrameFeatures(width, height);
        packet.Write(in _currentFrameView, in inputs, _instances.Items, _slots, PacketRetention(), in settings,
            features, CollectionsMarshal.AsSpan(_lineVerts), out ulong digest);
        LastManagedPacketDigest = digest;
    }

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
        var inputs = FramePacketInputs(width, height);
        var settings = new NativeFrameSettings(Post);
        var features = CaptureNativeFrameFeatures(width, height);
        native.Prepare(in _currentFrameView, in inputs, _instances.Items, _slots, PacketRetention(), in settings,
            features, CollectionsMarshal.AsSpan(_lineVerts));
        _cameraCutRequested = false;
        _framePrepared = true;
    }

    ReadOnlySpan<bool> PacketRetention() => FrustumCulling
        ? CullOptedOutInstances(FrustumPlanes.Extract(_currentFrameView.AbsoluteViewProjection))
        : default;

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
