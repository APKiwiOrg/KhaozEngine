using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu;

public sealed partial class GpuDeviceContext
{
    static bool IsDirect3D11Redirect(GpuBackendSelection selection, Exception error)
        => selection.Backend == GpuBackendKind.VulkanNative
            && selection.RequestedBackend?.IsDirect3D11() == true
            && error is IGpuDriverStartupRefusal { CanReportRedirect: true };

    static void ReportDirect3D11Redirect(GpuBackendSelection selection, Exception error)
    {
        ((IGpuDriverStartupRefusal)error).ReportRedirect(selection.RequestedBackend!.Value);
        log.Warn(error.Message);
    }
}
