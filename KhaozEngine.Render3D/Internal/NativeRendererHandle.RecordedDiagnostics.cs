using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    /// <summary>Reads an optional diagnostic of the last recorded view, or returns false when that view has none.</summary>
    internal bool TryReadRecorded<T>(khaoz_render_diagnostic_kind kind, out T value) where T : unmanaged
    {
        value = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1));
        int size = CopyRecordedDiagnostics((uint)kind, bytes);
        if (size == 0) return false;
        if (size != bytes.Length)
            throw new InvalidOperationException($"The native renderer returned an invalid {kind} diagnostic.");
        return true;
    }

    internal NativeRendererException? ReadRecordedAmbientOcclusionFailure() =>
        TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE,
            out khaoz_render_ambient_occlusion_failure failure)
            ? RecordedRefusal(failure.status, failure.reason, failure.gpu_reason) : null;

    internal NativeRendererException? ReadRecordedHistoryDetailFailure() =>
        TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_HISTORY_DETAIL_FAILURE,
            out khaoz_render_history_detail_failure failure)
            ? RecordedRefusal(failure.status, failure.reason, failure.gpu_reason) : null;

    NativeRendererException RecordedRefusal(int status, uint reason, uint gpuReason)
    {
        var refusal = new khaoz_render_refusal
        {
            renderer = Token,
            device = _deviceToken,
            reason = reason,
            descriptor_value = gpuReason,
        };
        return new NativeRenderFailure(status, refusal, Backend).ToException();
    }
}
