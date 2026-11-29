using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppGpuCommands(CppGpuDevice owner, ulong handle)
    : CppGpuResource(owner, handle, "command list"), IGpuCommandList
{
    public void Begin()
    {
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_begin(Owner.Handle, Handle, &refusal), in refusal, nameof(Begin));
    }

    public void End()
    {
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_end(Owner.Handle, Handle, &refusal), in refusal, nameof(End));
    }

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        => UpdateBuffer(b, offsetBytes, MemoryMarshal.CreateReadOnlySpan(in data, 1));

    public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
    {
        var target = Require<CppGpuBuffer>(b, nameof(b), nameof(UpdateBuffer));
        var bytes = MemoryMarshal.AsBytes(data);
        target.RequireWindow(offsetBytes, (uint)bytes.Length, nameof(data), "destination");
        khaoz_gpu_refusal refusal;
        fixed (byte* source = bytes)
            Check(khaoz_gpu_commands_update_buffer(Owner.Handle, Handle, target.Handle, offsetBytes,
                source, (uint)bytes.Length, &refusal), in refusal, nameof(UpdateBuffer), nameof(b));
    }

    public void CopyBuffer(IGpuBuffer src, uint srcOffsetBytes, IGpuBuffer dst, uint dstOffsetBytes, uint sizeInBytes)
    {
        var source = Require<CppGpuBuffer>(src, nameof(src), nameof(CopyBuffer));
        var target = Require<CppGpuBuffer>(dst, nameof(dst), nameof(CopyBuffer));
        if (sizeInBytes == 0)
            throw new VulkanBufferCopyException(VulkanBufferCopyRefusal.EmptyCopy, nameof(sizeInBytes), sizeInBytes,
                "Buffer copies require a nonempty region.")
            { Side = "source", OffsetBytes = srcOffsetBytes, SizeBytes = sizeInBytes, BufferBytes = source.SizeInBytes };

        source.RequireWindow(srcOffsetBytes, sizeInBytes, nameof(sizeInBytes), "source");
        target.RequireWindow(dstOffsetBytes, sizeInBytes, nameof(sizeInBytes), "destination");
        GpuCopyAlignment.RequireAlignedOffset(srcOffsetBytes, nameof(srcOffsetBytes), nameof(CopyBuffer), "source");
        GpuCopyAlignment.RequireAlignedOffset(dstOffsetBytes, nameof(dstOffsetBytes), nameof(CopyBuffer), "destination");

        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_copy_buffer(Owner.Handle, Handle, source.Handle, srcOffsetBytes,
            target.Handle, dstOffsetBytes, sizeInBytes, &refusal);
        Check(status, in refusal, nameof(CopyBuffer), refusal.subject == target.Handle ? nameof(dst) : nameof(src));
    }

    public void SetFramebuffer(IGpuFramebuffer fb) => throw Unsupported(nameof(SetFramebuffer));
    public void ClearColorTarget(uint index, Color rgba) => throw Unsupported(nameof(ClearColorTarget));
    public void ClearDepthStencil(float depth) => throw Unsupported(nameof(ClearDepthStencil));
    public void SetPipeline(IGpuPipeline p) => throw Unsupported(nameof(SetPipeline));
    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set) => throw Unsupported(nameof(SetGraphicsResourceSet));
    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
        => throw Unsupported(nameof(SetGraphicsResourceSet));

    public void SetVertexBuffer(uint slot, IGpuBuffer b) => throw Unsupported(nameof(SetVertexBuffer));
    public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes) => throw Unsupported(nameof(SetVertexBuffer));
    public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt) => throw Unsupported(nameof(SetIndexBuffer));
    public void SetScissorRect(uint index, uint x, uint y, uint w, uint h) => throw Unsupported(nameof(SetScissorRect));
    public void SetFullScissorRects() => throw Unsupported(nameof(SetFullScissorRects));
    public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart) => throw Unsupported(nameof(Draw));
    public void Draw(uint vertexCount) => throw Unsupported(nameof(Draw));
    public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
        => throw Unsupported(nameof(DrawIndexed));

    public void CopyTexture(IGpuTexture src, IGpuTexture dst) => throw Unsupported(nameof(CopyTexture));
    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst,
        uint width, uint height) => throw Unsupported(nameof(CopyTextureSubresource));

    public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer,
        IGpuTexture dst, uint dstMipLevel, uint dstArrayLayer, uint width, uint height)
        => throw Unsupported(nameof(CopyTextureSubresource));

    public void GenerateMipmaps(IGpuTexture texture) => throw Unsupported(nameof(GenerateMipmaps));
    public void ResolveTexture(IGpuTexture src, IGpuTexture dst) => throw Unsupported(nameof(ResolveTexture));
    public void ResolveTexture(IGpuTexture src, IGpuTexture dst, bool preserveSource) => throw Unsupported(nameof(ResolveTexture));
    public void SetComputePipeline(IGpuComputePipeline p) => throw Unsupported(nameof(SetComputePipeline));
    public void SetComputeResourceSet(uint slot, IGpuResourceSet set) => throw Unsupported(nameof(SetComputeResourceSet));
    public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
        => throw Unsupported(nameof(SetComputeResourceSet));

    public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ) => throw Unsupported(nameof(Dispatch));
}
