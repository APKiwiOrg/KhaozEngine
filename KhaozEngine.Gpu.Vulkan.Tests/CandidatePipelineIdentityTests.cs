using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(GpuPipelineProperty.Layout)]
    [InlineData(GpuPipelineProperty.Topology)]
    [InlineData(GpuPipelineProperty.Cull)]
    [InlineData(GpuPipelineProperty.Fill)]
    [InlineData(GpuPipelineProperty.FrontFace)]
    [InlineData(GpuPipelineProperty.DepthClip)]
    [InlineData(GpuPipelineProperty.DepthTest)]
    [InlineData(GpuPipelineProperty.DepthWrite)]
    [InlineData(GpuPipelineProperty.DepthComparison)]
    [InlineData(GpuPipelineProperty.Blend)]
    [InlineData(GpuPipelineProperty.BlendConstant)]
    [InlineData(GpuPipelineProperty.VertexFormat)]
    [InlineData(GpuPipelineProperty.VertexStep)]
    [InlineData(GpuPipelineProperty.ColorFormat)]
    [InlineData(GpuPipelineProperty.DepthFormat)]
    [InlineData(GpuPipelineProperty.SampleCount)]
    public void GraphicsPipelineIdentityFollowsItsDescription(GpuPipelineProperty changed)
    {
        using var device = Open();
        GpuPipelineIdentities.AssertFollows(device, changed);
        AssertValidated(device);
    }

    [NativeFact]
    public void GraphicsPipelineIdentityHashesItsProgram()
    {
        const string source = "khaozengine.bundle-spirv/1", artifact = "spirv.bytes/1";
        using var device = Open();
        var program = GpuPipelineIdentities.Program;
        var vertex = program.Vertex.Spirv.Span;
        var fragment = program.Fragment.Spirv.Span;
        var identity = GpuPipelineIdentities.Read(device);

        GpuPipelineStageIdentity[] stages =
        [
            new("vertex", "main", GpuPipelineIdentities.Bytes(vertex, source), null, GpuPipelineIdentities.Bytes(vertex, artifact)),
            new("fragment", "main", GpuPipelineIdentities.Bytes(fragment, source), null, GpuPipelineIdentities.Bytes(fragment, artifact)),
        ];
        Assert.Equal(stages, identity.Stages);
        Assert.Equal(GpuPipelineIdentities.StageSet("source", ("vertex", "main", stages[0].SourceSha256),
            ("fragment", "main", stages[1].SourceSha256)), identity.SourceSha256);
        Assert.Equal(GpuPipelineIdentities.StageSet("artifact", ("vertex", "main", stages[0].ShaderArtifactSha256),
            ("fragment", "main", stages[1].ShaderArtifactSha256)), identity.ShaderArtifactSha256);
        Assert.Equal(GpuPipelineIdentities.CodeGeneration(GpuBackendKind.VulkanNative, ("frontend", "khaozengine.shader-bundle/1")),
            identity.CodeGenerationSha256);
        AssertValidated(device);
    }
}
