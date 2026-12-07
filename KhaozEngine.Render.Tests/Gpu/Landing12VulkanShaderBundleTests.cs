using System;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class Landing12VulkanShaderBundleTests
{
    static readonly Lazy<GpuShaderBundle> Bundle = new(
        () => GpuShaderBundle.FromAssembly(typeof(Landing12VulkanShaderBundleTests).Assembly));

    [Fact]
    public void TheBundleContainsExactlyTheVulkanFixtureVariants()
    {
        (string Id, string Variant)[] expected =
        [
            ("landing12Vulkan.compute", ""),
            ("landing12Vulkan.compute", "compute-uniform"),
            ("landing12Vulkan.compute", "x8"),
            ("landing12Vulkan.graphics", ""),
            ("landing12Vulkan.graphics", "fragment-texture-sampler"),
            ("landing12Vulkan.graphics", "half-color"),
            ("landing12Vulkan.graphics", "vertex-three-uniforms"),
            ("landing12Vulkan.graphics", "vertex-uniform"),
        ];

        var actual = Bundle.Value.Programs.Select(program => (program.Id, program.Variant))
            .Concat(Bundle.Value.ComputePrograms.Select(program => (program.Id, program.Variant)))
            .Where(key => key.Id.StartsWith("landing12Vulkan.", StringComparison.Ordinal))
            .OrderBy(key => key.Id, StringComparer.Ordinal)
            .ThenBy(key => key.Variant, StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("", 8u, 4u, 2u)]
    [InlineData("compute-uniform", 8u, 4u, 2u)]
    [InlineData("x8", 8u, 1u, 1u)]
    public void ComputeVariantsKeepTheirReflectedWorkgroupSize(string variant, uint x, uint y, uint z)
    {
        var program = Bundle.Value.GetCompute("landing12Vulkan.compute", variant);

        Assert.Equal((x, y, z), (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ));
    }
}
