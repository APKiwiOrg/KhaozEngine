using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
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

        using IGpuDevice device = new MetalBackendProvider().CreateHeadless().Device;
        var metal = Assert.IsType<MetalGpuDevice>(device);
        var program = ComputePreciseMathGpuTests.Program(precise);
        var observed = MetalLibraryCompileObservation.Capture(metal.Handle.Handle, () =>
        {
            using var shader = device.Factory.CreateComputeShader(program);
        });

        Assert.NotEmpty(observed);
        foreach (var options in observed)
        {
            Assert.True(options.Handle != IntPtr.Zero, "Metal received nil options for bundled compute.");
            Assert.Equal(!precise, options.FastMathEnabled);
        }
    }
}
