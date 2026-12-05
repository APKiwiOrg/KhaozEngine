using System;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PreciseComputeRefusesMissingFloatControlsBeforeCreatingAModule()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DisableFloatControls);
        using var device = Open();
        Assert.True(device.Capabilities.SupportsCompute);
        Assert.False(device.Capabilities.SupportsShaderFloatControls);
        var program = EmptyComputeProgram("compute-float-controls");
        fixture.Invoke(CandidateFixture.Command.ObserveShaderModes);

        var refusal = Assert.Throws<GpuShaderPolicyUnsupportedException>(
            () => device.Factory.CreateComputeShader(WithPrecision(program)));
        Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, refusal.Reason);
        Assert.Equal(GpuShaderStages.Compute, refusal.Stage);
        Assert.Empty(fixture.ComputeModule());

        using var shader = device.Factory.CreateComputeShader(program);
        Assert.Equal(program.Compute.Spirv.ToArray(), fixture.ComputeModule());
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ComputePrecisionUsesSeparateDriverModulesAndReportsTheirBytes()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        Assert.True(device.Capabilities.SupportsShaderFloatControls);
        var program = EmptyComputeProgram("compute-precision-identity");
        var factory = device.Factory;

        fixture.Invoke(CandidateFixture.Command.ObserveShaderModes);
        using var ordinaryShader = factory.CreateComputeShader(program);
        using var ordinaryPipeline = factory.CreateComputePipeline(new(ordinaryShader));
        var ordinary = AssertComputeIdentity(ordinaryPipeline, program, fixture, precise: false);

        fixture.Invoke(CandidateFixture.Command.ObserveShaderModes);
        using var preciseShader = factory.CreateComputeShader(WithPrecision(program));
        using var precisePipeline = factory.CreateComputePipeline(new(preciseShader));
        var precise = AssertComputeIdentity(precisePipeline, program, fixture, precise: true);

        Assert.Equal(ordinary.SourceSha256, precise.SourceSha256);
        Assert.NotEqual(ordinary.ShaderArtifactSha256, precise.ShaderArtifactSha256);
        Assert.NotEqual(ordinary.CodeGenerationSha256, precise.CodeGenerationSha256);
        Assert.NotEqual(ordinary.PipelineSha256, precise.PipelineSha256);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ComputeModuleCacheSeparatesPoliciesEvenWithIdenticalEffectiveBytes()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        Assert.True(device.Capabilities.SupportsShaderFloatControls);
        var program = EmptyComputeProgram("compute-predeclared-float-controls");
        var declared = SpirvPreciseMath.Declare(program.Compute.Spirv.ToArray());
        var stage = new GpuShaderStageCode(program.Compute.EntryPoint, declared, "", "");
        var ordinary = new GpuComputeProgram(program.Id, program.Variant, stage, program.Bindings,
            program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);

        using var ordinaryShader = device.Factory.CreateComputeShader(ordinary);
        fixture.Invoke(CandidateFixture.Command.ObserveShaderModes);
        using var preciseShader = device.Factory.CreateComputeShader(WithPrecision(ordinary));

        Assert.Equal(declared, fixture.ComputeModule());
        AssertValidated(device);
    }

    static GpuPipelineConstructionIdentity AssertComputeIdentity(IGpuComputePipeline pipeline, GpuComputeProgram program,
        CandidateFixture fixture, bool precise)
    {
        var identity = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
        var stage = Assert.Single(identity.Stages);
        Assert.Equal("compute", stage.Stage);
        Assert.Equal("main", stage.EntryPoint);
        Assert.Equal((program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ),
            (identity.LocalSizeX, identity.LocalSizeY, identity.LocalSizeZ));
        Assert.Equal("khaozengine.bundle-spirv/1", stage.SourceSha256.Source);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(program.Compute.Spirv.Span)), stage.SourceSha256.Sha256);
        byte[] driverBytes = fixture.ComputeModule();
        Assert.NotEmpty(driverBytes);
        Assert.Equal("spirv.bytes/1", stage.ShaderArtifactSha256.Source);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(driverBytes)), stage.ShaderArtifactSha256.Sha256);
        Assert.Equal((GpuShaderStages.Compute, precise ? GpuShaderStages.Compute : GpuShaderStages.None),
            fixture.ShaderModes());
        if (!precise)
            Assert.Equal(program.Compute.Spirv.ToArray(), driverBytes);
        return identity;
    }

    static GpuComputeProgram WithPrecision(GpuComputeProgram program)
        => new(program.Id, program.Variant, program.Compute, program.Bindings,
            program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ, preciseMath: true);
}
