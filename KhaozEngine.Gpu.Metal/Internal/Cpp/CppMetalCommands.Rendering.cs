using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalCommands
{
    ulong _framebuffer;
    GpuAttachmentStoreActions _stores;
    khaoz_gpu_scissor_desc? _scissor;
    bool _scissorEnabled;
    bool _scissorDirty;
    bool _restoreScissorOnFramebufferBind;
    IGpuFramebuffer? _nativeRecordingFramebuffer;

    IGpuFramebuffer? IGpuCommandListNativeRecording.FramebufferForNativeRecording => _nativeRecordingFramebuffer;

    void IGpuCommandListNativeRecording.AfterNativeRecording()
    {
        ResetRenderState();
        // Rebinding the same native framebuffer and store actions preserves its scissor.
        _restoreScissorOnFramebufferBind = true;
    }

    void ResetRenderState()
    {
        _bindings.Reset();
        _framebuffer = 0;
        _nativeRecordingFramebuffer = null;
        _stores = default;
        _scissor = null;
        _scissorEnabled = false;
        _scissorDirty = false;
        _restoreScissorOnFramebufferBind = false;
    }

    public void SetFramebuffer(IGpuFramebuffer fb) => SetFramebufferWithStoreActions(fb, default);

    public void SetFramebufferWithStoreActions(IGpuFramebuffer fb, in GpuAttachmentStoreActions stores)
    {
        const string command = nameof(SetFramebuffer);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ulong id = BoundResource<CppMetalFramebuffer>(fb, nameof(fb), "framebuffer", command);
        var desc = new khaoz_gpu_attachment_store_desc
        {
            size = (uint)sizeof(khaoz_gpu_attachment_store_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            discard_color_mask = stores.DiscardColourMask,
            discard_depth = stores.DiscardDepth ? 1u : 0u,
            discard_stencil = stores.DiscardStencil ? 1u : 0u,
        };
        khaoz_gpu_refusal refusal;
        CheckRender(khaoz_gpu_commands_set_framebuffer(device, list, id, &desc, &refusal), in refusal, command);
        _nativeRecordingFramebuffer = stores == default ? fb : null;
        if (_framebuffer != id || _stores != stores)
        {
            _scissor = null;
            _scissorDirty = _restoreScissorOnFramebufferBind;
            _restoreScissorOnFramebufferBind = false;
            _framebuffer = id;
            _stores = stores;
        }
    }

    public void ClearColorTarget(uint index, Color rgba)
    {
        const string command = nameof(ClearColorTarget);
        var desc = new khaoz_gpu_color_clear_desc
        {
            size = (uint)sizeof(khaoz_gpu_color_clear_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            index = index,
            red = rgba.R, green = rgba.G, blue = rgba.B, alpha = rgba.A,
        };
        khaoz_gpu_refusal refusal;
        CheckRender(khaoz_gpu_commands_clear_color(Owner.RequireHandle(), RequireHandle(command), &desc, &refusal),
            in refusal, command);
    }

    public void ClearDepthStencil(float depth)
    {
        const string command = nameof(ClearDepthStencil);
        khaoz_gpu_refusal refusal;
        CheckRender(khaoz_gpu_commands_clear_depth(Owner.RequireHandle(), RequireHandle(command), depth, &refusal),
            in refusal, command);
    }

    public void SetPipeline(IGpuPipeline p)
    {
        const string command = nameof(SetPipeline);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ulong id = BoundResource<CppMetalPipeline>(p, "pipeline", "graphics pipeline", command);
        if (_bindings.HasPipeline(id)) return;
        khaoz_gpu_refusal refusal;
        CheckRender(khaoz_gpu_commands_set_pipeline(device, list, id, &refusal), in refusal, command);
        _bindings.NotePipeline(id);
        bool scissorEnabled = ((CppMetalPipeline)p).ScissorEnabled;
        _scissorDirty |= _scissorEnabled != scissorEnabled;
        _scissorEnabled = scissorEnabled;
    }

    public void SetScissorRect(uint index, uint x, uint y, uint w, uint h)
    {
        const string command = nameof(SetScissorRect);
        _ = RequireRecording(command, Owner.RequireHandle());
        if (index != 0) throw new ArgumentOutOfRangeException(nameof(index), index, "Metal supports one scissor rectangle.");
        _scissor = new khaoz_gpu_scissor_desc
        {
            size = (uint)sizeof(khaoz_gpu_scissor_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            index = index, x = x, y = y, width = w, height = h,
        };
        _scissorDirty = true;
    }

    public void SetFullScissorRects()
    {
        const string command = nameof(SetFullScissorRects);
        khaoz_gpu_refusal refusal;
        CheckRender(khaoz_gpu_commands_set_full_scissor(Owner.RequireHandle(), RequireHandle(command), &refusal),
            in refusal, command);
        _scissor = null;
        _scissorDirty = false;
    }

    void ApplyScissor(ulong device, ulong list, string command)
    {
        if (!_scissorDirty || _framebuffer == 0) return;
        khaoz_gpu_refusal refusal;
        int status = _scissorEnabled && _scissor is { } scissor
            ? khaoz_gpu_commands_set_scissor(device, list, &scissor, &refusal)
            : khaoz_gpu_commands_set_full_scissor(device, list, &refusal);
        CheckRender(status, in refusal, command);
        _scissorDirty = false;
    }

    ulong Resource<T>(object value, string parameter, string kind, string command) where T : CppMetalResource
        => RequireResource<T>(value, parameter, kind, command).RequireOwner(Owner, command, parameter);

    // A list that is not recording is refused ahead of its resource. The setter does that itself for a live handle.
    ulong BoundResource<T>(object? value, string parameter, string kind, string command, string? recording = null)
        where T : CppMetalResource
    {
        ulong handle = value is T resource ? resource.HandleOn(Owner) : 0;
        if (handle != 0) return handle;
        RequireRecording(recording ?? command, Owner.RequireHandle());
        return Resource<T>(value!, parameter, kind, command);
    }

    ulong RequireRecording(string command, ulong device)
    {
        ulong list = RequireHandle(command);
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_require_recording(device, list, &refusal), in refusal, command, kind: "command list");
        return list;
    }

    void CheckRender(int status, in khaoz_gpu_refusal refusal, string command)
    {
        if (status == 0) return;
        string message = NativeGpuApi.Message(command);
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_FRAMEBUFFER_NOT_BOUND:
                throw new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.FramebufferNotBound, message)
                { Command = command };
            case KHAOZ_GPU_REASON_DEPTH_ATTACHMENT_MISSING:
                throw new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.DepthAttachmentMissing, message)
                { Command = command };
            case KHAOZ_GPU_REASON_COLOR_ATTACHMENT_INDEX:
                throw new ArgumentOutOfRangeException("index", refusal.invalid_value, message);
            case KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER when refusal.binding == uint.MaxValue - 2:
                throw new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.PipelineOutputsIncompatible, message)
                { Command = command };
            case KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER:
                bool count = refusal.binding == uint.MaxValue - 1;
                throw new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.PipelineOutputsIncompatible, message)
                {
                    Command = command,
                    PipelineColourCount = count ? (int)refusal.required_usage : null,
                    FramebufferColourCount = count ? (int)refusal.invalid_value : null,
                    ColourAttachmentIndex = refusal.binding < uint.MaxValue - 1 ? refusal.binding : null,
                    PipelineFormat = count || refusal.required_usage == uint.MaxValue ? null : (GpuPixelFormat)refusal.required_usage,
                    FramebufferFormat = count || refusal.invalid_value == uint.MaxValue ? null : (GpuPixelFormat)refusal.invalid_value,
                };
            case KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED:
                throw new GpuBoundFramebufferException(GpuBoundFramebufferRefusal.AttachmentSampled, message)
                { Command = command, Slot = refusal.binding, Binding = refusal.shader_stage };
        }
        Check(status, in refusal, command);
    }
}
