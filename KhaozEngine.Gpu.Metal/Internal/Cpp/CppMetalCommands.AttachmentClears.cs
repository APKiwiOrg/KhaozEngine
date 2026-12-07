using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalCommands : IMetalAttachmentClearDiagnostics
{
    MetalAttachmentClearObservation IMetalAttachmentClearDiagnostics.ReadAttachmentClears(uint? colour)
    {
        const string command = nameof(IMetalAttachmentClearDiagnostics.ReadAttachmentClears);
        var state = new khaoz_gpu_attachment_clear_state
        {
            size = (uint)sizeof(khaoz_gpu_attachment_clear_state),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_read_attachment_clear_state(Owner.RequireHandle(), RequireHandle(command), &state, &refusal),
            in refusal, command, kind: "command list");
        bool depthPending = state.pending_depth_stencil != 0;
        bool pending = colour is { } index ? (state.pending_color_mask & (1ul << (int)index)) != 0 : depthPending;
        return new(state.consumed_batches, colour is { } attachment ? (int)attachment : -1, pending,
            depthPending || state.pending_color_mask != 0);
    }
}
