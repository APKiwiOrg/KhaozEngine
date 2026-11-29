using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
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
        using var shaders = device.Factory.CreateShaders(program);
        Assert.NotNull(shaders);
        AssertValidated(device);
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
