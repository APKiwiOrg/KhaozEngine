using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    // The library refuses a step rate above one.
    public static TheoryData<GpuPipelineProperty> PipelineProperties { get; }
        = new(Enum.GetValues<GpuPipelineProperty>().Except([GpuPipelineProperty.VertexStepRate]));

    [NativeTheory]
    [MemberData(nameof(PipelineProperties))]
    public void GraphicsPipelineIdentityFollowsItsDescription(GpuPipelineProperty changed)
    {
        using var device = Open();
        // The library applies the scissor to every pipeline, so the flag makes no other pipeline.
        GpuPipelineIdentities.AssertFollows(device, changed, ignored: GpuPipelineProperty.Scissor);
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GraphicsPipelineIdentityHashesItsProgram(bool precise)
    {
        const string source = "khaozengine.bundle-spirv/1", artifact = "spirv.bytes/1";
        using var device = Open();
        GpuPipelineProperty? changed = precise ? GpuPipelineProperty.PreciseVertex : null;
        var program = GpuPipelineIdentities.Program(changed);
        byte[] vertex = program.Vertex.Spirv.ToArray();
        byte[] driverVertex = precise ? SpirvPreciseMath.Declare(vertex) : vertex;
        var fragment = program.Fragment.Spirv.Span;
        var identity = GpuPipelineIdentities.Read(device, changed);

        GpuPipelineStageIdentity[] stages =
        [
            new("vertex", "main", GpuPipelineIdentities.Bytes(vertex, source), null, GpuPipelineIdentities.Bytes(driverVertex, artifact)),
            new("fragment", "main", GpuPipelineIdentities.Bytes(fragment, source), null, GpuPipelineIdentities.Bytes(fragment, artifact)),
        ];
        Assert.Equal(stages, identity.Stages);
        Assert.Equal(precise, identity.Stages[0].SourceSha256.Sha256 != identity.Stages[0].ShaderArtifactSha256.Sha256);
        Assert.Equal(GpuPipelineIdentities.StageSet("source", ("vertex", "main", stages[0].SourceSha256),
            ("fragment", "main", stages[1].SourceSha256)), identity.SourceSha256);
        Assert.Equal(GpuPipelineIdentities.StageSet("artifact", ("vertex", "main", stages[0].ShaderArtifactSha256),
            ("fragment", "main", stages[1].ShaderArtifactSha256)), identity.ShaderArtifactSha256);
        Assert.Equal(GpuPipelineIdentities.CodeGeneration(GpuBackendKind.VulkanNative, ("frontend", "khaozengine.shader-bundle/1")),
            identity.CodeGenerationSha256);
        AssertValidated(device);
    }
}
