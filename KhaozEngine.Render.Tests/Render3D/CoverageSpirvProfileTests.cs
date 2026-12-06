using System.Globalization;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using BuiltIn = KhaozEngine.Tests.Gpu.SpirvBuiltIn;
using Capability = KhaozEngine.Tests.Gpu.SpirvCapability;
using Decoration = KhaozEngine.Tests.Gpu.SpirvDecoration;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageSpirvProfileTests
{
    [Theory, MemberData(nameof(CoverageGraphicsProgramTests.Programs), MemberType = typeof(CoverageGraphicsProgramTests))]
    public void Compiled_coverage_vertices_use_the_absolute_hardware_vertex_index(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        bool vertexIndex = false;
        var instructions = new SpirvLocalSize.Instructions(program.Vertex.Spirv.Span, id);
        while (instructions.MoveNext())
        {
            var words = instructions.Current;
            Assert.False(instructions.Opcode == (uint)Op.Capability && words[1] == (uint)Capability.DrawParameters);
            if (instructions.Opcode == (uint)Op.Decorate && words[2] == (uint)Decoration.BuiltIn)
                vertexIndex |= words[3] == (uint)BuiltIn.VertexIndex;
        }
        Assert.True(vertexIndex);
    }

    [Theory]
    [InlineData(48, 1, "landing12Readers.coverage-profile", "extent-48")]
    [InlineData(96, 2, "landing12Readers.coverage-profile", "extent-96")]
    public void Profile_counts_executed_helpers_and_loop_iterations_without_inclusive_double_counting(
        int extent, int groups, string expectedId, string expectedVariant)
    {
        var program = GpuShaderBundle.FromAssembly(typeof(CoverageSpirvProfileTests).Assembly)
            .GetCompute("landing12Readers.coverage-profile", "extent-" + extent.ToString(CultureInfo.InvariantCulture));
        Assert.Equal((expectedId, expectedVariant), (program.Id, program.Variant));
        uint[] result = new uint[extent];
        var executor = new CoverageSpirvExecutor(program.Compute.Spirv.ToArray(), new[] { result });
        executor.RunGroups(groups);
        var profile = executor.InstructionProfile.ToArray();
        Assert.Equal(groups * 64, profile.Single(f => f.Name == program.Compute.EntryPoint).Calls);
        Assert.Equal(0, profile.Single(f => f.Name == program.Compute.EntryPoint).ExactInstructions);
        Assert.Equal(extent, profile.Single(f => f.Name == "covExactWorker").Calls);
        var leaf = profile.Single(f => f.Name == "leaf");
        Assert.Equal(4 * extent, leaf.Calls);
        // OpLabel, OpLoad, OpIAdd, OpReturnValue. Each executes once per call.
        Assert.Equal(4 * 4 * extent, leaf.Instructions);
        Assert.Equal(4 * 3 * extent, leaf.ExactInstructions);
        Assert.Equal(Enumerable.Range(4, extent).Select(i => (uint)i), result);
    }
}
