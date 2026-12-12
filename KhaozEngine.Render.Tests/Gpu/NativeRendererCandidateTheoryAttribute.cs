using System;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

sealed class NativeRendererCandidateTheoryAttribute : TheoryAttribute
{
    public NativeRendererCandidateTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("KE_NATIVE_RENDER_TESTS") != "1"
            || Environment.GetEnvironmentVariable("KE_GPU_TESTS") != "1")
            Skip = "Set KE_NATIVE_RENDER_TESTS=1 and KE_GPU_TESTS=1 to run the C++ candidate renderer tests.";
    }
}
