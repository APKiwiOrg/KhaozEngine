using System;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class NativeRendererFaultTheoryAttribute : TheoryAttribute
{
    public NativeRendererFaultTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("KE_NATIVE_RENDER_FAULT_TESTS") != "1")
            Skip = "Set KE_NATIVE_RENDER_FAULT_TESTS=1 with the Vulkan fault fixture loader.";
    }
}
