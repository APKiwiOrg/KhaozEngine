using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

internal static class CoverageAdapterRefusal
{
    internal static bool CanFallback(Exception error) => error is NotSupportedException
        or ShaderValidationException { Reason: ShaderValidationRefusal.D3D11FxcOutputEmpty
            or ShaderValidationRefusal.MetalComputePipelineRejected
            or ShaderValidationRefusal.MetalGraphicsPipelineRejected };
}
