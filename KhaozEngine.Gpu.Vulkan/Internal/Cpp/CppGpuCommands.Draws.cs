using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuCommands
{
    public void SetPipeline(IGpuPipeline p)
    {
        ulong commands = Handle;
        ulong owner = Owner.Handle;
        const string context = "Binding a graphics pipeline";
        ulong handle = (p as CppGpuPipeline)?.HandleOrNone ?? 0;
        if (handle == 0)
        {
            RequireRecording(owner, commands, nameof(SetPipeline), context);
            ArgumentNullException.ThrowIfNull(p);
            handle = Require<CppGpuPipeline>(p, "pipeline", "a native Vulkan graphics pipeline bind", "graphics pipeline").HandleForBinding;
        }
        if (_bindings.HasPipeline(handle)) return;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_pipeline(owner, commands, handle, &refusal);
        CheckRendering(status, in refusal, nameof(SetPipeline), context, "pipeline");
        _bindings.NotePipeline(handle);
    }

    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set) => SetGraphicsResourceSet(slot, set, 0);

    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
    {
        ulong commands = Handle;
        ulong owner = Owner.Handle;
        ulong resource = set is null ? 0 : Require<CppGpuResourceSet>(set, nameof(set), "a native Vulkan bind", "resource set").Handle;
        if (_bindings.HasSet(slot, resource, dynamicOffset)) return;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_graphics_resource_set(owner, commands, resource, slot, dynamicOffset, &refusal);
        Check(status, in refusal, nameof(SetGraphicsResourceSet), nameof(set));
        _bindings.NoteSet(slot, resource, dynamicOffset);
    }

    public void SetScissorRect(uint index, uint x, uint y, uint w, uint h)
    {
        var desc = new khaoz_gpu_scissor_desc
        {
            size = (uint)sizeof(khaoz_gpu_scissor_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            index = index,
            x = x,
            y = y,
            width = w,
            height = h,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_scissor(Owner.Handle, Handle, &desc, &refusal);
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_SCISSOR_INDEX)
            throw new ArgumentOutOfRangeException(nameof(index), refusal.invalid_value, Message(nameof(SetScissorRect)));
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_SCISSOR_COORDINATE)
            throw new OverflowException(Message(nameof(SetScissorRect)));
        CheckRendering(status, in refusal, nameof(SetScissorRect), "Setting a scissor rect");
    }

    public void SetFullScissorRects()
    {
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_full_scissor(Owner.Handle, Handle, &refusal);
        CheckRendering(status, in refusal, nameof(SetFullScissorRects), "Resetting the scissor rects");
    }

    public void Draw(uint vertexCount) => Draw(vertexCount, 1, 0, 0);

    public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart)
    {
        var desc = new khaoz_gpu_draw_desc
        {
            size = (uint)sizeof(khaoz_gpu_draw_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            vertex_count = vertexCount,
            instance_count = instanceCount,
            first_vertex = vertexStart,
            first_instance = instanceStart,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_draw(Owner.Handle, Handle, &desc, &refusal);
        CheckDraw(in refusal, nameof(Draw));
        CheckRendering(status, in refusal, nameof(Draw), "Drawing");
    }

    static void CheckDraw(in khaoz_gpu_refusal refusal, string command)
    {
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND:
                throw new GpuRecordingStateException(GpuRecordingStateRefusal.GraphicsPipelineNotBound, Message(command))
                { Backend = GpuBackendKind.VulkanNative, Command = command };
            case KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND:
                throw new GpuRecordingStateException(GpuRecordingStateRefusal.VertexBufferNotBound, Message(command))
                { Backend = GpuBackendKind.VulkanNative, Command = command, Slot = refusal.binding };
            case KHAOZ_GPU_REASON_DRAW_INDEX_NOT_BOUND:
                throw new GpuRecordingStateException(GpuRecordingStateRefusal.IndexBufferNotBound, Message(command))
                { Backend = GpuBackendKind.VulkanNative, Command = command };
            case KHAOZ_GPU_REASON_VERTEX_FETCH_RANGE:
                throw new GpuRecordingStateException(GpuRecordingStateRefusal.VertexFetchOutOfRange, Message(command))
                { Backend = GpuBackendKind.VulkanNative, Command = command, Slot = refusal.binding };
            case KHAOZ_GPU_REASON_DRAW_INDEX_RANGE:
                throw new ArgumentOutOfRangeException("indexCount", refusal.invalid_value, Message(command));
            case KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER:
                throw IncompatibleOutputs(in refusal, command);
            case KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED:
                throw new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.AttachmentSampled, Message(command))
                { Command = command, Slot = refusal.binding, Binding = refusal.shader_stage };
        }
    }

    static GpuBoundFramebufferException IncompatibleOutputs(in khaoz_gpu_refusal refusal, string command)
    {
        bool countMismatch = refusal.binding == uint.MaxValue - 1;
        return new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.PipelineOutputsIncompatible, Message(command))
        {
            Command = command,
            PipelineColourCount = countMismatch ? (int)refusal.required_usage : null,
            FramebufferColourCount = countMismatch ? (int)refusal.invalid_value : null,
            ColourAttachmentIndex = refusal.binding < uint.MaxValue - 1 ? refusal.binding : null,
            PipelineFormat = countMismatch || refusal.required_usage == uint.MaxValue ? null : (GpuPixelFormat)refusal.required_usage,
            FramebufferFormat = countMismatch || refusal.invalid_value == uint.MaxValue ? null : (GpuPixelFormat)refusal.invalid_value,
        };
    }
}
