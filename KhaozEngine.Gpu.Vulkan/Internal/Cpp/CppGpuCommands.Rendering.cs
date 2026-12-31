using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuCommands
{
    public void SetFramebuffer(IGpuFramebuffer fb) => SetFramebufferWithStoreActions(fb, default);

    public void SetFramebufferWithStoreActions(IGpuFramebuffer fb, in GpuAttachmentStoreActions stores)
    {
        ulong commands = Handle;
        ulong owner = Owner.Handle;
        const string context = "Binding a framebuffer";
        ulong targetHandle = CppGpuFramebuffer.HandleOrNone(fb);
        if (targetHandle == 0)
        {
            RequireRecording(owner, commands, nameof(SetFramebuffer), context);
            targetHandle = CppGpuFramebuffer.RequireHandle(fb);
        }
        var desc = new khaoz_gpu_attachment_store_desc
        {
            size = (uint)sizeof(khaoz_gpu_attachment_store_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            discard_color_mask = stores.DiscardColourMask,
            discard_depth = stores.DiscardDepth ? 1u : 0u,
            discard_stencil = stores.DiscardStencil ? 1u : 0u,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_framebuffer(owner, commands, targetHandle, &desc, &refusal);
        CheckRendering(status, in refusal, nameof(SetFramebuffer), context, "framebuffer");
        _nativeRecordingFramebuffer = stores == default ? fb : null;
    }

    public void ClearColorTarget(uint index, Color rgba)
    {
        var desc = new khaoz_gpu_color_clear_desc
        {
            size = (uint)sizeof(khaoz_gpu_color_clear_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            index = index,
            red = rgba.R,
            green = rgba.G,
            blue = rgba.B,
            alpha = rgba.A,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_clear_color(Owner.Handle, Handle, &desc, &refusal);
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX)
            throw new ArgumentOutOfRangeException(nameof(index), refusal.invalid_value, Message(nameof(ClearColorTarget)));
        CheckRendering(status, in refusal, nameof(ClearColorTarget), "Clearing a colour target");
    }

    public void ClearDepthStencil(float depth)
    {
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_clear_depth(Owner.Handle, Handle, depth, &refusal);
        if (refusal.reason == (uint)KHAOZ_GPU_REASON_RANGE)
            throw new ArgumentOutOfRangeException(nameof(depth), depth, Message(nameof(ClearDepthStencil)));
        CheckRendering(status, in refusal, nameof(ClearDepthStencil), "Clearing the depth attachment");
    }

    // A list that is not recording is refused ahead of its resource. The setter does that itself for a live handle.
    void RequireRecording(ulong owner, ulong commands, string command, string context)
    {
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_require_recording(owner, commands, &refusal);
        CheckRendering(status, in refusal, command, context);
    }

    void CheckRendering(int status, in khaoz_gpu_refusal refusal, string command, string recordingContext,
        string? parameter = null, string kind = "buffer")
    {
        var reason = (khaoz_gpu_reason)refusal.reason;
        if (reason is KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND or KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING)
            throw new GpuBoundFramebufferException(reason == KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND
                ? GpuBoundFramebufferRefusal.FramebufferNotBound : GpuBoundFramebufferRefusal.DepthAttachmentMissing,
                Message(command))
            { Command = command };

        Check(status, in refusal, reason == KHAOZ_GPU_REASON_NOT_RECORDING ? recordingContext : command, parameter, kind);
    }
}
