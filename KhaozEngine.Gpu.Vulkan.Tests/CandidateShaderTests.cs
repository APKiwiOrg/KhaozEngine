using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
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

    static GpuShaderProgram LoadCompiledProgram(bool precise = false)
    {
        var assembly = typeof(GpuShaderProgram).Assembly;
        if (!precise)
            return GpuShaderBundle.FromAssembly(assembly).Get(CompiledProgramId);

        string resource = assembly.GetName().Name + ".khaoz.shaders.json";
        using var source = assembly.GetManifestResourceStream(resource)!;
        var bundle = JsonNode.Parse(source)!;
        var entry = bundle["programs"]!.AsArray().OfType<JsonObject>().Single(node =>
            node["id"]!.GetValue<string>() == CompiledProgramId && node["variant"]!.GetValue<string>() == "");
        entry["vertexPreciseMath"] = true;
        using var bytes = new MemoryStream();
        System.Text.Json.JsonSerializer.Serialize(bytes, bundle);
        bytes.Position = 0;
        return GpuShaderBundle.Load(bytes, resource).Get(CompiledProgramId);
    }
}
