using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const string CompiledProgramId = "scaledCopy";

    [NativeFact]
    public void CompiledGraphicsProgramCreatesShaderSet()
    {
        using var device = Open();
        var program = LoadCompiledProgram();
        GpuShaderRequest request = ObserveShaderRequest(() =>
        {
            using var shaders = device.Factory.CreateShaders(program);
            Assert.NotNull(shaders);
        });
        Assert.Equal(GpuBackendKind.VulkanNative, request.Backend);
        Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
        Assert.Equal(program.Id, request.ProgramId);
        Assert.Equal(program.Variant, request.Variant);
        Assert.Collection(request.Stages,
            vertex => Assert.Equal(GpuShaderRequestObservation.BundleStage(
                request.Backend, GpuShaderStages.Vertex, program.Vertex), vertex),
            fragment => Assert.Equal(GpuShaderRequestObservation.BundleStage(
                request.Backend, GpuShaderStages.Fragment, program.Fragment), fragment));
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusedLegacyShaderRequestsRemainObservable(bool compute)
    {
        using var device = Open();
        var options = new GpuShaderCompileOptions(true);
        GpuShaderRequest request = ObserveShaderRequest(() =>
        {
            var error = Assert.Throws<VulkanFeatureException>(() =>
            {
                if (compute)
                    device.Factory.CreateComputeShaderFromSpirv("compute source", options);
                else
                    device.Factory.CreateShadersFromSpirv("vertex source", "fragment source", options);
            });
            Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, error.Reason);
            Assert.Equal(compute ? nameof(IGpuResourceFactory.CreateComputeShaderFromSpirv)
                : nameof(IGpuResourceFactory.CreateShadersFromSpirv), error.FeatureName);
        });
        Assert.Equal(GpuBackendKind.VulkanNative, request.Backend);
        Assert.Equal(GpuShaderRequestRoute.LegacyGlsl, request.Route);
        Assert.Equal(options, request.Options);
        Assert.Equal(compute ? new[] { GpuShaderStages.Compute } : new[] { GpuShaderStages.Vertex, GpuShaderStages.Fragment },
            request.Stages.Select(stage => stage.Stage));
        AssertValidated(device);
    }

    [NativeFact]
    public void RefusedCompiledComputeRequestRemainsObservable()
    {
        using var device = Open();
        GpuShaderBinding[] bindings =
        [
            new("first", 0, 0, GpuResourceKind.UniformBuffer, 3, 0),
            new("second", 0, 1, GpuResourceKind.UniformBuffer, 3, 1),
        ];
        var program = new GpuComputeProgram("observed-compute", "default", LoadCompiledProgram().Fragment, bindings, 1, 1, 1);
        GpuShaderRequest request = ObserveShaderRequest(() =>
        {
            var error = Assert.Throws<GpuCompiledShaderUnsupportedException>(() => device.Factory.CreateComputeShader(program));
            Assert.Equal(GpuCompiledShaderRefusal.CompiledProgramsUnavailable, error.Reason);
            Assert.Equal(program.Id, error.ProgramId);
            Assert.Equal(program.Variant, error.Variant);
            Assert.Equal(typeof(CppGpuFactory), error.FactoryType);
        });
        Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
        Assert.Equal(program.Id, request.ProgramId);
        Assert.Equal(program.Variant, request.Variant);
        Assert.Equal(GpuShaderRequestObservation.BundleStage(GpuBackendKind.VulkanNative, GpuShaderStages.Compute, program.Compute),
            Assert.Single(request.Stages));
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(4)]
    [InlineData(21)]
    public void CompiledComputeReportsMalformedSpirvBeforeCapabilityRefusal(int length)
    {
        using var device = Open();
        var stage = new GpuShaderStageCode("compute", new byte[length], "", "");
        var program = new GpuComputeProgram("malformed-compute", "", stage, [], 1, 1, 1);

        var error = Assert.Throws<ShaderValidationArgumentException>(() => device.Factory.CreateComputeShader(program));

        Assert.Equal(ShaderValidationRefusal.SpirvLengthInvalid, error.Reason);
        Assert.Equal(length, error.ByteLength);
        Assert.Equal(sizeof(uint), error.WordBytes);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(8u, 0u, 2u, 1u, 0u)]
    [InlineData(65536u, 65535u, 2u, 2u, 2u)]
    public void CompiledComputeReportsInvalidWorkgroupAxis(uint x, uint y, uint z, uint axis, uint value)
    {
        using var device = Open();
        var program = new GpuComputeProgram("invalid-workgroup", "", LoadCompiledProgram().Fragment, [], x, y, z);

        var failure = Assert.Throws<ShaderValidationArgumentException>(() => device.Factory.CreateComputeShader(program));
        Assert.Equal(ShaderValidationRefusal.WorkgroupDimensionInvalid, failure.Reason);
        Assert.Equal("program", failure.ParamName);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.Equal(axis, failure.WorkgroupAxis);
        Assert.Equal(value, failure.RejectedValue);
        AssertValidated(device);
    }

    [NativeFact]
    public void CompiledComputeReportsDuplicateLogicalBinding()
    {
        using var device = Open();
        GpuShaderBinding[] bindings =
        [
            new("first", 2, 4, GpuResourceKind.UniformBuffer, 3, 0),
            new("second", 2, 4, GpuResourceKind.StructuredBufferReadWrite, 4, 1),
        ];
        var program = new GpuComputeProgram("invalid-binding", "", LoadCompiledProgram().Fragment, bindings, 1, 1, 1);

        var failure = Assert.Throws<ShaderValidationArgumentException>(() => device.Factory.CreateComputeShader(program));
        Assert.Equal(ShaderValidationRefusal.ShaderBindingSlotDuplicate, failure.Reason);
        Assert.Equal("program", failure.ParamName);
        Assert.Equal(GpuShaderStages.Compute, failure.Stage);
        Assert.Equal(2u, failure.Set);
        Assert.Equal(4u, failure.Binding);
        Assert.Equal(GpuResourceKind.StructuredBufferReadWrite, failure.ResourceKind);
        AssertValidated(device);
    }

    static GpuShaderRequest ObserveShaderRequest(Action create)
    {
        var requests = new List<GpuShaderRequest>();
        var previous = GpuShaderRequestObservation.Observer;
        GpuShaderRequestObservation.Observer = requests.Add;
        try { create(); }
        finally { GpuShaderRequestObservation.Observer = previous; }
        return Assert.Single(requests);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PreciseVertexProgramRefusesMissingFloatControls()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DisableFloatControls);
        using var device = Open();
        Assert.False(device.Capabilities.SupportsShaderFloatControls);
        var program = LoadCompiledProgram(precise: true);
        var failure = Assert.Throws<GpuShaderPolicyUnsupportedException>(() => device.Factory.CreateShaders(program));
        Assert.Equal(GpuShaderPolicyRefusal.FloatControlsUnavailable, failure.Reason);
        Assert.Equal(GpuShaderStages.Vertex, failure.Stage);

        using var control = device.Factory.CreateShaders(LoadCompiledProgram());
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task ShaderCompilationDoesNotBlockFencePolling()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var staging = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        RecordTransfer(device, staging, commands);
        device.Submit(commands, fence);
        device.WaitForIdle();

        var program = LoadCompiledProgram();
        fixture.Invoke(CandidateFixture.Command.HoldShaderCreation);
        Task entered = Task.Run(() => fixture.Invoke(CandidateFixture.Command.AwaitShaderCreation));
        Task<IGpuShaderSet> creating = Task.Run(() => device.Factory.CreateShaders(program));
        try
        {
            Assert.Same(entered, await Task.WhenAny(entered, creating));
            Assert.True(fence.Signaled);
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseShaderCreation);
            await entered;
            using var shaders = await creating;
        }
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(4, "vertex")]
    [InlineData(21, "fragment")]
    public void CompiledGraphicsRejectsMalformedStage(int length, string stage)
    {
        using var device = Open();
        var program = LoadCompiledProgram(invalidLength: length, invalidStage: stage);
        var failure = Assert.Throws<ShaderValidationArgumentException>(() => device.Factory.CreateShaders(program));
        Assert.Equal(ShaderValidationRefusal.SpirvLengthInvalid, failure.Reason);
        Assert.Equal("spirv", failure.ParamName);
        Assert.Equal(length, failure.ByteLength);
        Assert.Equal(4, failure.WordBytes);

        using var control = device.Factory.CreateShaders(LoadCompiledProgram());
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PreciseGraphicsProgramDeclaresModeOnlyInVertexModule()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        Assert.True(device.Capabilities.SupportsShaderFloatControls);
        fixture.Invoke(CandidateFixture.Command.ObserveShaderModes);

        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram(precise: true));
        var modes = fixture.ShaderModes();
        Assert.Equal(GpuShaderStages.Vertex | GpuShaderStages.Fragment, modes.Observed);
        Assert.Equal(GpuShaderStages.Vertex, modes.Precise);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void ModuleCreationFailureReportsDriverResultAndAllowsRetry()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        var program = LoadCompiledProgram();
        fixture.Invoke(CandidateFixture.Command.FailNextShaderCreation);
        var failure = Assert.Throws<VulkanResultException>(() => device.Factory.CreateShaders(program));
        Assert.Equal(VulkanResultRefusal.NativeCallFailed, failure.Reason);
        Assert.Equal("vkCreateShaderModule", failure.Call);
        Assert.Equal(-1, failure.ResultCode);
        Assert.Equal("VK_ERROR_OUT_OF_HOST_MEMORY", failure.ResultToken);

        fixture.Invoke(CandidateFixture.Command.ObserveShaderModes);
        using (device.Factory.CreateShaders(program))
            Assert.Equal(GpuShaderStages.Vertex | GpuShaderStages.Fragment, fixture.ShaderModes().Observed);
        device.Dispose();
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public async Task LatchedDeviceLossWinsOverModuleCreationFailure()
    {
        using var fixture = new CandidateFixture();
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.End();

        var program = LoadCompiledProgram();
        fixture.Invoke(CandidateFixture.Command.FailNextShaderCreation);
        fixture.Invoke(CandidateFixture.Command.HoldShaderCreation);
        Task entered = Task.Run(() => fixture.Invoke(CandidateFixture.Command.AwaitShaderCreation));
        Task<VulkanResultException> creation = Assert.ThrowsAsync<VulkanResultException>(async () =>
        {
            using var shader = await Task.Run(() => device.Factory.CreateShaders(program));
        });
        VulkanResultException failure;
        try
        {
            Assert.Same(entered, await Task.WhenAny(entered, creation));
            fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
            var loss = Assert.Throws<VulkanResultException>(() => device.Submit(commands));
            Assert.Equal(VulkanResultRefusal.CandidateDeviceLost, loss.Reason);
        }
        finally
        {
            fixture.Invoke(CandidateFixture.Command.ReleaseShaderCreation);
            await entered;
            failure = await creation;
        }

        Assert.Equal(VulkanResultRefusal.CandidateDeviceLost, failure.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateShaders), failure.Call);
        Assert.Equal(-4, failure.ResultCode);
        AssertValidated(device);
    }

    static GpuShaderProgram LoadCompiledProgram(bool precise = false, int? invalidLength = null, string invalidStage = "vertex")
    {
        var assembly = typeof(GpuShaderProgram).Assembly;
        if (!precise && invalidLength is null)
            return GpuShaderBundle.FromAssembly(assembly).Get(CompiledProgramId);

        string resource = assembly.GetName().Name + ".khaoz.shaders.json";
        using var source = assembly.GetManifestResourceStream(resource)!;
        var bundle = JsonNode.Parse(source)!;
        var entry = bundle["programs"]!.AsArray().OfType<JsonObject>().Single(node =>
            node["id"]!.GetValue<string>() == CompiledProgramId && node["variant"]!.GetValue<string>() == "");
        entry["vertexPreciseMath"] = precise;
        if (invalidLength is int length)
            entry[invalidStage]!["spirv"] = Convert.ToBase64String(new byte[length]);
        using var bytes = new MemoryStream();
        System.Text.Json.JsonSerializer.Serialize(bytes, bundle);
        bytes.Position = 0;
        return GpuShaderBundle.Load(bytes, resource).Get(CompiledProgramId);
    }
}
