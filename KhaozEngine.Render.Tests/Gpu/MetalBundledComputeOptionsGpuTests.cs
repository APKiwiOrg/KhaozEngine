using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class MetalBundledComputeOptionsGpuTests(ITestOutputHelper output)
{
    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bundled_compute_forwards_its_fast_math_policy_to_the_native_library_compile(bool precise)
    {
        if (!MetalDormancy.NativeDeviceAvailable(output)) return;

        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var program = ComputePreciseMathGpuTests.Program(precise);
        Assert.Equal(precise, program.PreciseMath);
        IReadOnlyList<MetalLibraryCompileObservation.Options> observed = device is MetalGpuDevice metal
            ? MetalLibraryCompileObservation.Capture(metal.Handle.Handle, Compile)
            : ObserveCandidate(device, Compile);

        void Compile()
        {
            using var shader = device.Factory.CreateComputeShader(program);
        }

        Assert.NotEmpty(observed);
        foreach (var options in observed)
        {
            Assert.True(options.Handle != IntPtr.Zero, "Metal received nil options for bundled compute.");
            Assert.Equal(!precise, options.FastMathEnabled);
        }
    }

    [SupportedOSPlatform("macos")]
    static IReadOnlyList<MetalLibraryCompileObservation.Options> ObserveCandidate(IGpuDevice device, Action compile)
    {
        Assert.IsType<CppMetalDevice>(device);
        var representative = new MTLDevice(MTLDevice.CreateSystemDefault());
        Assert.False(representative.IsNull);
        try
        {
            return MetalLibraryCompileObservation.CaptureForAdapterClass(representative.Handle, compile);
        }
        finally
        {
            representative.Release();
        }
    }
}
