using System.Linq;
using System.Text;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class MetalPipelineIdentityGpuTests
{
    [MetalCandidateTheory]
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
        using var device = MetalTestProvider.CreateHeadless();
        GpuPipelineIdentities.AssertFollows(device, changed);
    }

    [MetalCandidateFact]
    public void GraphicsPipelineIdentityHashesItsProgram()
    {
        const string source = "khaozengine.bundle-msl/1", emitted = "msl.utf8/1";
        using var device = MetalTestProvider.CreateHeadless();
        var program = GpuPipelineIdentities.Program;
        byte[] vertex = Encoding.UTF8.GetBytes(program.Vertex.Msl), fragment = Encoding.UTF8.GetBytes(program.Fragment.Msl);
        var identity = GpuPipelineIdentities.Read(device);

        (string, string, GpuDiagnosticDigest, GpuDiagnosticDigest?)[] stages =
        [
            ("vertex", program.Vertex.EntryPoint, GpuPipelineIdentities.Bytes(vertex, source), GpuPipelineIdentities.Bytes(vertex, emitted)),
            ("fragment", program.Fragment.EntryPoint, GpuPipelineIdentities.Bytes(fragment, source), GpuPipelineIdentities.Bytes(fragment, emitted)),
        ];
        Assert.Equal(stages, identity.Stages.Select(stage => (stage.Stage, stage.EntryPoint, stage.SourceSha256, stage.EmittedSourceSha256)));
        Assert.Equal(GpuPipelineIdentities.StageSet("source",
            ("vertex", program.Vertex.EntryPoint, GpuPipelineIdentities.Bytes(vertex, source)),
            ("fragment", program.Fragment.EntryPoint, GpuPipelineIdentities.Bytes(fragment, source))), identity.SourceSha256);
        // Metal compiles the source on the device and gives no compiled bytes back.
        Assert.All(identity.Stages.Select(stage => stage.ShaderArtifactSha256).Append(identity.ShaderArtifactSha256),
            digest => Assert.Equal(((string?)null, GpuDiagnosticStatus.Unsupported), (digest.Sha256, digest.Status)));
        Assert.Equal(GpuPipelineIdentities.CodeGeneration(GpuBackendKind.MetalNative, ("frontend", "khaozengine.shader-bundle/1"),
            ("msl.compile", "metal/compile;languageVersion=3.2;fastMath=1;preserveInvariance=0")), identity.CodeGenerationSha256);
    }
}
