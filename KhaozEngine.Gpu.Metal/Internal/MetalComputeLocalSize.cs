using System;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal;

internal static class MetalComputeLocalSize
{
    internal static void RequireAxes(IGpuComputeShader shader, MTLSize limits)
    {
        RequireAxis(0, shader.ThreadGroupSizeX, limits.Width);
        RequireAxis(1, shader.ThreadGroupSizeY, limits.Height);
        RequireAxis(2, shader.ThreadGroupSizeZ, limits.Depth);
    }

    internal static void RequireTotal(IGpuComputeShader shader, nuint maximum)
    {
        uint x = shader.ThreadGroupSizeX;
        uint y = shader.ThreadGroupSizeY;
        RequireAxis(0, x, maximum);
        RequireAxis(1, y, maximum / x);
        RequireAxis(2, shader.ThreadGroupSizeZ, maximum / x / y);
    }

    static void RequireAxis(uint axis, uint size, nuint maximum)
    {
        if (size != 0 && size <= maximum) return;

        throw new ShaderValidationArgumentException(ShaderValidationRefusal.WorkgroupDimensionInvalid,
            "The Metal kernel local size exceeds its limit.", "description")
        {
            Stage = GpuShaderStages.Compute,
            WorkgroupAxis = axis,
            RejectedValue = size,
        };
    }
}
