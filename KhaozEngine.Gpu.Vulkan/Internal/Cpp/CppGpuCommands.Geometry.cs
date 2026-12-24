using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_index_format;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuCommands
{
    public void SetVertexBuffer(uint slot, IGpuBuffer b) => SetVertexBuffer(slot, b, 0);

    public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes)
    {
        const string context = "a native Vulkan vertex buffer bind";
        var resource = RequireGeometryBuffer(b, context);
        ulong owner = Owner.Handle, commands = Handle, buffer = resource.Handle;
        if (_bindings.HasVertices(slot, buffer, offsetBytes)) return;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_vertex_buffer(owner, commands, buffer, slot, offsetBytes, &refusal);
        CheckGeometryBind(status, in refusal, nameof(SetVertexBuffer), context);
        _bindings.NoteVertices(slot, buffer, offsetBytes);
    }

    public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt)
    {
        const string context = "a native Vulkan index buffer bind";
        var resource = RequireGeometryBuffer(b, context);
        ulong owner = Owner.Handle, commands = Handle, buffer = resource.Handle;
        if (_bindings.HasIndices(buffer, fmt)) return;
        var format = fmt == GpuIndexFormat.UInt16 ? KHAOZ_GPU_INDEX_UINT16 : KHAOZ_GPU_INDEX_UINT32;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_index_buffer(owner, commands, buffer, (uint)format, 0, &refusal);
        CheckGeometryBind(status, in refusal, nameof(SetIndexBuffer), context);
        _bindings.NoteIndices(buffer, fmt);
    }

    public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
    {
        var desc = new khaoz_gpu_draw_indexed_desc
        {
            size = (uint)sizeof(khaoz_gpu_draw_indexed_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            index_count = indexCount,
            instance_count = instanceCount,
            first_index = indexStart,
            vertex_offset = vertexOffset,
            first_instance = instanceStart,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_draw_indexed(Owner.Handle, Handle, &desc, &refusal);
        CheckDraw(in refusal, nameof(DrawIndexed));
        CheckRendering(status, in refusal, nameof(DrawIndexed), "Drawing indexed");
    }

    static CppGpuBuffer RequireGeometryBuffer(IGpuBuffer? buffer, string context)
        => buffer as CppGpuBuffer ?? throw new GpuResourceOwnershipArgumentException(
            buffer is null ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
            "The geometry buffer must belong to the native Vulkan candidate.", nameof(buffer))
        {
            ExpectedBackend = GpuBackendKind.VulkanNative,
            ActualType = buffer?.GetType(),
            ExpectedType = typeof(CppGpuBuffer),
            ResourceKind = "buffer",
            Context = context,
        };

    void CheckGeometryBind(int status, in khaoz_gpu_refusal refusal, string command, string context)
    {
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_GEOMETRY_BUFFER_USAGE:
                throw new VulkanBufferBindingException(VulkanBufferBindingRefusal.RequiredUsageMissing,
                    Message(command), "buffer")
                {
                    Usage = (GpuBufferUsage)refusal.invalid_value,
                    RequiredUsage = (GpuBufferUsage)refusal.required_usage,
                    Context = context,
                };
            case KHAOZ_GPU_REASON_VERTEX_SLOT:
                throw new ArgumentOutOfRangeException("slot", refusal.invalid_value, Message(command));
            case KHAOZ_GPU_REASON_GEOMETRY_OFFSET:
                throw new ArgumentOutOfRangeException("offsetBytes", refusal.invalid_value, Message(command));
        }
        Check(status, in refusal, command, "buffer");
    }
}
