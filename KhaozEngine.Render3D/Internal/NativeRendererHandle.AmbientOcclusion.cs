using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal NativeRendererException? ReadRecordedAmbientOcclusionFailure()
    {
        khaoz_render_ambient_occlusion_failure failure = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref failure, 1));
        const uint kind = (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE;
        int size = CopyRecordedDiagnostics(kind, bytes);
        if (size == 0) return null;
        if (size != bytes.Length)
            throw new InvalidOperationException("The native renderer returned an invalid ambient occlusion diagnostic.");
        var refusal = new khaoz_render_refusal
        {
            renderer = Token,
            device = _deviceToken,
            reason = failure.reason,
            descriptor_value = failure.gpu_reason,
        };
        return new NativeRenderFailure(failure.status, refusal, Backend).ToException();
    }
}
