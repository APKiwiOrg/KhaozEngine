using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.MetalCandidateOperationRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe class CppMetalCommands(CppMetalDevice owner, ulong handle)
    : CppMetalResource(owner, handle, "command list"), IGpuCommandList
{
    public void Begin()
    {
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_begin(Owner.RequireHandle(), RequireHandle(nameof(Begin)), &refusal),
            in refusal, nameof(Begin), kind: "command list");
    }

    public void End()
    {
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_end(Owner.RequireHandle(), RequireHandle(nameof(End)), &refusal),
            in refusal, nameof(End), kind: "command list");
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        => UpdateBuffer(b, offsetBytes, MemoryMarshal.CreateReadOnlySpan(in data, 1));

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
    {
        var target = Require<CppMetalBuffer>(b, nameof(b), "buffer", nameof(UpdateBuffer));
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(nameof(UpdateBuffer));
        ulong buffer = target.RequireOwner(Owner, nameof(UpdateBuffer), nameof(b));
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_require_recording(device, list, &refusal), in refusal, nameof(UpdateBuffer), kind: "command list");
        var bytes = MemoryMarshal.AsBytes(data);
        if (!bytes.IsEmpty)
        {
            target.RequireWindow(offsetBytes, (uint)bytes.Length);
            if (!target.IsUniform)
                MetalCopyAlignment.RequireAlignedOffset(offsetBytes, nameof(offsetBytes), nameof(UpdateBuffer),
                    "destination", (uint)bytes.Length);
        }
        fixed (byte* source = bytes)
            Check(khaoz_gpu_commands_update_buffer(device, list, buffer, offsetBytes, source,
                (uint)bytes.Length, &refusal), in refusal, nameof(UpdateBuffer), nameof(b), "buffer");
    }

    public void CopyBuffer(IGpuBuffer src, uint srcOffsetBytes, IGpuBuffer dst, uint dstOffsetBytes, uint sizeInBytes)
    {
        var source = Require<CppMetalBuffer>(src, nameof(src), "buffer", nameof(CopyBuffer));
        var target = Require<CppMetalBuffer>(dst, nameof(dst), "buffer", nameof(CopyBuffer));
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(nameof(CopyBuffer));
        ulong sourceHandle = source.RequireOwner(Owner, nameof(CopyBuffer), nameof(src));
        ulong targetHandle = target.RequireOwner(Owner, nameof(CopyBuffer), nameof(dst));
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_require_recording(device, list, &refusal), in refusal, nameof(CopyBuffer), kind: "command list");
        source.RequireWindow(srcOffsetBytes, sizeInBytes, "source");
        target.RequireWindow(dstOffsetBytes, sizeInBytes, "destination");
        MetalCopyAlignment.RequireAlignedOffset(srcOffsetBytes, nameof(srcOffsetBytes), nameof(CopyBuffer), "source");
        MetalCopyAlignment.RequireAlignedOffset(dstOffsetBytes, nameof(dstOffsetBytes), nameof(CopyBuffer), "destination");
        int status = khaoz_gpu_commands_copy_buffer(device, list, sourceHandle, srcOffsetBytes, targetHandle,
            dstOffsetBytes, sizeInBytes, &refusal);
        Check(status, in refusal, nameof(CopyBuffer), refusal.subject == targetHandle ? nameof(dst) : nameof(src), "buffer");
    }

    public void SetFramebuffer(IGpuFramebuffer fb) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void ClearColorTarget(uint index, Color rgba) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void ClearDepthStencil(float depth) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetPipeline(IGpuPipeline p) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
        => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetVertexBuffer(uint slot, IGpuBuffer b) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetScissorRect(uint index, uint x, uint y, uint w, uint h) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void SetFullScissorRects() => throw Unsupported(GraphicsResourcesNotImplemented);
    public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart)
        => throw Unsupported(GraphicsResourcesNotImplemented);
    public void Draw(uint vertexCount) => throw Unsupported(GraphicsResourcesNotImplemented);
    public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
        => throw Unsupported(GraphicsResourcesNotImplemented);

    public void CopyTexture(IGpuTexture src, IGpuTexture dst) => throw Unsupported(TextureTransferNotImplemented);
    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
        uint width, uint height) => throw Unsupported(TextureTransferNotImplemented);
    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
        uint dstMipLevel, uint dstArrayLayer, uint width, uint height) => throw Unsupported(TextureTransferNotImplemented);
    public void GenerateMipmaps(IGpuTexture texture) => throw Unsupported(TextureTransferNotImplemented);
    public void ResolveTexture(IGpuTexture src, IGpuTexture dst) => throw Unsupported(TextureTransferNotImplemented);
    public void ResolveTexture(IGpuTexture src, IGpuTexture dst, bool preserveSource)
        => throw Unsupported(TextureTransferNotImplemented);

    public void SetComputePipeline(IGpuComputePipeline p) => throw Unsupported(ComputeNotImplemented);
    public void SetComputeResourceSet(uint slot, IGpuResourceSet set) => throw Unsupported(ComputeNotImplemented);
    public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset) => throw Unsupported(ComputeNotImplemented);
    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ) => throw Unsupported(ComputeNotImplemented);

    public void BeginTimestamps(IGpuTimestampPool pool, uint count) => throw TimestampsUnsupported();
    public void WriteTimestamp(IGpuTimestampPool pool, uint index) => throw TimestampsUnsupported();
    public void EndTimestamps(IGpuTimestampPool pool) => throw TimestampsUnsupported();

    GpuTimestampUnsupportedException TimestampsUnsupported([CallerMemberName] string command = "")
    {
        _ = RequireHandle(command);
        Owner.RequireLive();
        return NativeGpuTimestampRefusal.Unsupported(Owner.Backend, command, "The Metal candidate does not record timestamps.");
    }

    MetalCandidateOperationUnsupportedException Unsupported(MetalCandidateOperationRefusal reason,
        [CallerMemberName] string command = "")
    {
        _ = RequireHandle(command);
        return Owner.Unsupported(reason, command);
    }
}
