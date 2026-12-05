using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class PreciseShaderCompileTests
{
    [Fact]
    public void Coverage_precision_is_required_only_for_the_vertex_stage_on_Vulkan()
    {
        var program = Render3DShaderBundle.Get("coverage.model-motion");
        var unsupported = new VulkanResourceFixture();
        var refusal = Assert.Throws<GpuShaderPolicyUnsupportedException>(() => unsupported.Factory.CreateShaders(program));
        Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, refusal.Reason);
        Assert.Equal(GpuShaderStages.Vertex, refusal.Stage);

        var supported = new VulkanResourceFixture(shaderFloatControls: true);
        using var shaderSet = supported.Factory.CreateShaders(program);
        AssertSignedZeroMode(DriverModule(supported, shaderSet, "vertex"));
        Assert.False(SignedZeroDeclaration(DriverModule(supported, shaderSet, "fragment")).Mode);
    }
}
