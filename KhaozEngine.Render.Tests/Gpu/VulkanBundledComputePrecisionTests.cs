using System;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class VulkanBundledComputePrecisionTests
{
    [Fact]
    public void Module_cache_uses_declared_bytes_and_evidence_retains_original_payload()
    {
        var fixture = new VulkanResourceFixture(shaderFloatControls: true);
        GpuComputeProgram precise = ComputePreciseMathGpuTests.Program(precise: true);
        GpuComputeProgram ordinary = new(precise.Id, precise.Variant, precise.Compute, precise.Bindings,
            precise.ThreadGroupSizeX, precise.ThreadGroupSizeY, precise.ThreadGroupSizeZ);
        var factory = fixture.Factory;
        using var layout = factory.CreateResourceLayout(ComputePreciseMathGpuTests.Layout);
        using var defaultShader = factory.CreateComputeShader(ordinary);
        using var preciseShader = factory.CreateComputeShader(precise);
        using var defaultPipeline = factory.CreateComputePipeline(new(defaultShader, layout));
        using var precisePipeline = factory.CreateComputePipeline(new(preciseShader, layout));
        var defaultIdentity = ((IGpuPipelineConstructionDiagnostics)defaultPipeline).ConstructionIdentity;
        var preciseIdentity = ((IGpuPipelineConstructionDiagnostics)precisePipeline).ConstructionIdentity;
        var defaultStage = Assert.Single(defaultIdentity.Stages);
        var preciseStage = Assert.Single(preciseIdentity.Stages);

        byte[] ordinaryModule = DriverBytes(fixture, defaultStage);
        byte[] preciseModule = DriverBytes(fixture, preciseStage);
        Assert.Equal(precise.Compute.Spirv.ToArray(), ordinaryModule);
        Assert.False(PreservesFloat32(ordinaryModule));
        Assert.True(PreservesFloat32(preciseModule));
        Assert.Equal(Hash(ordinaryModule), preciseStage.SourceSha256.Sha256);
        Assert.Equal(defaultStage.SourceSha256, preciseStage.SourceSha256);
        Assert.NotEqual(defaultIdentity.CodeGenerationSha256, preciseIdentity.CodeGenerationSha256);
        Assert.Equal((8u, 1u, 1u), (preciseIdentity.LocalSizeX, preciseIdentity.LocalSizeY, preciseIdentity.LocalSizeZ));
    }

    [Fact]
    public void Missing_float_controls_refuses_compute_before_creating_a_module()
    {
        var fixture = new VulkanResourceFixture();
        var refusal = Assert.Throws<GpuShaderPolicyUnsupportedException>(
            () => fixture.Factory.CreateComputeShader(ComputePreciseMathGpuTests.Program(precise: true)));
        Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, refusal.Reason);
        Assert.Equal(GpuShaderStages.Compute, refusal.Stage);
        Assert.Empty(fixture.ShaderApi.Created);
    }

    [Fact]
    public void Cpp_adapter_refuses_precise_compute_before_accessing_the_native_device()
    {
        var factory = new CppGpuFactory(null!);
        var refusal = Assert.Throws<GpuShaderPolicyUnsupportedException>(
            () => factory.CreateComputeShader(ComputePreciseMathGpuTests.Program(precise: true)));
        Assert.Equal(GpuShaderPolicyRefusal.PreciseMathUnavailable, refusal.Reason);
        Assert.Equal(GpuShaderStages.Compute, refusal.Stage);
    }

    static byte[] DriverBytes(VulkanResourceFixture fixture, GpuPipelineStageIdentity stage)
        => Assert.Single(fixture.ShaderApi.Created, bytes => Hash(bytes) == stage.ShaderArtifactSha256.Sha256);

    static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    static bool PreservesFloat32(ReadOnlySpan<byte> module)
    {
        uint entry = 0;
        var instructions = new SpirvLocalSize.Instructions(module, "compute precision");
        while (instructions.MoveNext())
        {
            var words = instructions.Current;
            if (instructions.Opcode == 15u) entry = words[2];
            if (instructions.Opcode == 16u && words.Length == 4
                && words[1] == entry && words[2] == 4461u && words[3] == 32u)
                return true;
        }
        return false;
    }
}
