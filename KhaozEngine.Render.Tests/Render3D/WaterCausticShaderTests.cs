using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class WaterCausticShaderTests
{
    [Theory]
    [InlineData("water.caustic-field", 1, 1, false)]
    [InlineData("water.caustic-subtract", 1, 0, false)]
    [InlineData("water.caustic-sheet", 3, 0, true)]
    public void BundledCausticStagesMatchTheirPipelineInputs(string id, int vertexBindings, int fragmentBindings, bool instanced)
    {
        GpuShaderProgram program = Render3DShaderBundle.Get(id);
        var vertex = new SpirvStageLayout(program.Vertex.Spirv.Span);
        var fragment = new SpirvStageLayout(program.Fragment.Spirv.Span);
        Assert.Equal(Enumerable.Range(0, vertexBindings).Select(binding => (0u, (uint)binding)), vertex.ActiveBindings());
        Assert.Equal(Enumerable.Range(0, fragmentBindings).Select(binding => (0u, (uint)binding)), fragment.ActiveBindings());
        if (instanced)
            Assert.Equal((0u, 32u, 3u), Assert.Single(vertex.ActiveInputs()));
        else
            Assert.Empty(vertex.ActiveInputs());
    }

    [Theory]
    [InlineData("water.caustic-field")]
    [InlineData("water.caustic-subtract")]
    [InlineData("water.caustic-sheet")]
    public void BundledCausticHlslDeclaresNoStorage(string id)
    {
        GpuShaderProgram program = Render3DShaderBundle.Get(id);
        const string storage = @"\b(?:RW|Append|Consume)?(?:Structured|ByteAddress)Buffer\b";
        Assert.DoesNotMatch(storage, program.Vertex.Hlsl);
        Assert.DoesNotMatch(storage, program.Fragment.Hlsl);
    }
}
