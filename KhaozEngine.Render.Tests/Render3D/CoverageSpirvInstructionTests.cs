using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Decoration = KhaozEngine.Tests.Gpu.SpirvDecoration;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageSpirvInstructionTests
{
    [Theory, MemberData(nameof(CoverageGraphicsProgramTests.Programs), MemberType = typeof(CoverageGraphicsProgramTests))]
    public void Pulled_projection_keeps_ordered_uncontracted_multiply_and_add(string id, string variant)
    {
        var program = Render3DShaderBundle.Get(id, variant);
        Assert.True(new CoverageSpirvProjection(program.Vertex.Spirv.Span, id).HasOrderedOutputs(), $"{id}/{variant} SPIR-V");
    }

    [Fact]
    public void Pulled_projection_check_refuses_reordering_and_lost_no_contraction()
    {
        const string id = "coverage.cascade";
        var program = Render3DShaderBundle.Get(id);
        var projection = new CoverageSpirvProjection(program.Vertex.Spirv.Span, id);
        byte[] reordered = projection.SwapDotLanes(program.Vertex.Spirv.Span);
        byte[] relaxed = program.Vertex.Spirv.ToArray();
        Span<uint> decorations = MemoryMarshal.Cast<byte, uint>(relaxed.AsSpan());
        for (int at = 5; at < decorations.Length; at += (int)(decorations[at] >> 16))
            if ((Op)(decorations[at] & 0xffff) == Op.Decorate && decorations[at + 2] == (uint)Decoration.NoContraction)
                decorations[at + 2] = (uint)Decoration.RelaxedPrecision;
        Assert.True(projection.HasOrderedOutputs());
        Assert.False(new CoverageSpirvProjection(reordered, id).HasOrderedOutputs());
        Assert.False(new CoverageSpirvProjection(relaxed, id).HasOrderedOutputs());
    }

    [Fact]
    public void Pulled_projection_check_refuses_a_projected_depth_with_an_unprojected_position()
    {
        const string id = "coverage.cascade";
        var spirv = Render3DShaderBundle.Get(id).Vertex.Spirv.Span;
        var projection = new CoverageSpirvProjection(spirv, id);
        byte[] bypass = projection.BypassCascadePosition(spirv);
        Assert.False(new CoverageSpirvProjection(bypass, id).HasOrderedOutputs());
    }

    [Theory, MemberData(nameof(CoverageGraphicsProgramTests.Programs), MemberType = typeof(CoverageGraphicsProgramTests))]
    public void Pulled_projection_keeps_order_in_the_emitted_native_targets(string id, string variant)
    {
        var vertex = Render3DShaderBundle.Get(id, variant).Vertex;
        Assert.True(CoverageEmittedProjection.HasOrderedOutputs(vertex.Hlsl, vertex.EntryPoint, id, metal: false), $"{id}/{variant} HLSL");
        Assert.True(CoverageEmittedProjection.HasOrderedOutputs(vertex.Msl, vertex.EntryPoint, id, metal: true), $"{id}/{variant} MSL");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_projection_check_refuses_contraction_reordered_lanes_and_position_bypass(bool metal)
    {
        const string id = "coverage.cascade";
        var vertex = Render3DShaderBundle.Get(id).Vertex;
        string source = metal ? vertex.Msl : vertex.Hlsl;
        string relaxed = metal
            ? Regex.Replace(source, @"return fma\((\w+),\s*(\w+),\s*-0\.0f\);", "return $1 * $2;")
            : Regex.Replace(source, @"precise (float \w+ = \w+ \* \w+;)", "$1");
        string reordered = Regex.Replace(source, @"(\w+\(\w+\.)[xy](,\s*\w+\.)([xy])\)", match =>
        {
            char other = match.Groups[3].Value[0] == 'x' ? 'y' : 'x';
            return $"{match.Groups[1].Value}{other}{match.Groups[2].Value}{other})";
        });
        string bypass = Regex.Replace(source, @"(position_\d+\s*=\s*)_S\d+;", "${1}float4(0.0f);");
        Assert.True(CoverageEmittedProjection.HasOrderedOutputs(source, vertex.EntryPoint, id, metal));
        Assert.NotEqual(source, relaxed);
        Assert.NotEqual(source, reordered);
        Assert.NotEqual(source, bypass);
        Assert.False(CoverageEmittedProjection.HasOrderedOutputs(relaxed, vertex.EntryPoint, id, metal));
        Assert.False(CoverageEmittedProjection.HasOrderedOutputs(reordered, vertex.EntryPoint, id, metal));
        Assert.False(CoverageEmittedProjection.HasOrderedOutputs(bypass, vertex.EntryPoint, id, metal));
        if (!metal)
        {
            string relaxedSum = Regex.Replace(source, @"precise (float \w+ = \w+ \+ \w+;)", "$1");
            Assert.NotEqual(source, relaxedSum);
            Assert.False(CoverageEmittedProjection.HasOrderedOutputs(relaxedSum, vertex.EntryPoint, id, metal));
        }
    }

    [Theory]
    [InlineData("coverage.model-motion", "currentClip", "[2L] = 0.25f", false)]
    [InlineData("coverage.model-motion", "currentClip", ".z = 0.25f", true)]
    [InlineData("coverage.model", "position", ".zw = float2(0.25f, 0.5f)", false)]
    [InlineData("coverage.model", "position", "[int(2)] = 0.25f", true)]
    [InlineData("coverage.model-motion", "currentClip", "[2] += 0.25f", false)]
    [InlineData("coverage.model-motion", "currentClip", " += float4(0.25f)", true)]
    public void Native_projection_check_refuses_a_write_over_an_ordered_projection(
        string id, string field, string overwrite, bool metal)
    {
        var vertex = Render3DShaderBundle.Get(id).Vertex;
        string source = metal ? vertex.Msl : vertex.Hlsl;
        var projection = Regex.Match(source,
            $@"(?<target>(?:\(&\w+\)->|\w+\.){field}_\d+) = coverageTransform_\d+\([^;]+;");
        Assert.True(projection.Success);
        string mutant = source.Insert(projection.Index + projection.Length,
            $" {projection.Groups["target"].Value}{overwrite};");
        Assert.True(CoverageEmittedProjection.HasOrderedOutputs(source, vertex.EntryPoint, id, metal));
        Assert.False(CoverageEmittedProjection.HasOrderedOutputs(mutant, vertex.EntryPoint, id, metal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_projection_check_refuses_an_unknown_call_on_a_traced_field(bool metal)
    {
        const string id = "coverage.model-motion";
        var vertex = Render3DShaderBundle.Get(id).Vertex;
        string source = metal ? vertex.Msl : vertex.Hlsl;
        var assignment = Regex.Match(source, @"(?<target>(?:\(&\w+\)->|\w+\.)currentClip_\d+) = coverageTransform_\d+\([^;]+;");
        Assert.True(assignment.Success);
        string field = assignment.Groups["target"].Value;
        string argument = metal ? $"&({field})" : field;
        string mutant = source.Insert(assignment.Index + assignment.Length, $" applyDepth({argument});");
        Assert.True(CoverageEmittedProjection.HasOrderedOutputs(source, vertex.EntryPoint, id, metal));
        Assert.False(CoverageEmittedProjection.HasOrderedOutputs(mutant, vertex.EntryPoint, id, metal));
    }

    [Theory]
    [InlineData(182u, 0x7fc00000u, 0x3f800000u, 0u, "landing12Readers.coverage-instructions", "float")]
    [InlineData(183u, 0x7fc00000u, 0x3f800000u, 1u, "landing12Readers.coverage-instructions", "float")]
    [InlineData(182u, 0x3f800000u, 0x40000000u, 1u, "landing12Readers.coverage-instructions", "float")]
    [InlineData(183u, 0x3f800000u, 0x3f800000u, 0u, "landing12Readers.coverage-instructions", "float")]
    public void Floating_not_equal_respects_ordered_and_unordered_NaN(
        uint opcode, uint a, uint b, uint expected, string expectedId, string expectedVariant)
        => Assert.Equal(expected, Execute(opcode, a, b, floating: true, expectedId, expectedVariant));

    [Theory]
    [InlineData(138u, -5, 3, -2, "landing12Readers.coverage-instructions", "integer")]
    [InlineData(139u, -5, 3, 1, "landing12Readers.coverage-instructions", "integer")]
    [InlineData(138u, 5, -3, 2, "landing12Readers.coverage-instructions", "integer")]
    [InlineData(139u, 5, -3, -1, "landing12Readers.coverage-instructions", "integer")]
    [InlineData(139u, -5, -3, -2, "landing12Readers.coverage-instructions", "integer")]
    public void Signed_remainder_and_modulo_keep_their_distinct_sign_rules(
        uint opcode, int a, int b, int expected, string expectedId, string expectedVariant)
        => Assert.Equal(unchecked((uint)expected),
            Execute(opcode, unchecked((uint)a), unchecked((uint)b), floating: false, expectedId, expectedVariant));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_vector_instructions_execute_and_unknown_extended_instructions_refuse(bool unsupported)
    {
        byte[] module = InstructionFixture("vector").Compute.Spirv.ToArray();
        Span<uint> words = MemoryMarshal.Cast<byte, uint>(module.AsSpan());
        int crosses = 0;
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
            if ((words[at] & 65535) == 12 && words[at + 4] == 68)
            { crosses++; if (unsupported) words[at + 4] = uint.MaxValue; }
        Assert.Equal(1, crosses);
        uint[] input = [0x3f800000, 0x40000000, 0x40400000, 0x40800000, 0x40a00000, 0x40c00000];
        uint[] result = new uint[7];
        var executor = new CoverageSpirvExecutor(module, new[] { input, result });
        if (unsupported) Assert.Throws<NotSupportedException>(() => executor.Run(1));
        else
        {
            executor.Run(1);
            Assert.Equal(new uint[] { 0x42000000, 0xc0400000, 0x40c00000, 0xc0400000,
                0x40000000, 0x40800000, 0x40c00000 }, result);
        }
    }

    static uint Execute(uint opcode, uint a, uint b, bool floating, string expectedId, string expectedVariant)
    {
        var program = InstructionFixture(floating ? "float" : "integer");
        Assert.Equal((expectedId, expectedVariant), (program.Id, program.Variant));
        byte[] module = program.Compute.Spirv.ToArray();
        Span<uint> words = MemoryMarshal.Cast<byte, uint>(module.AsSpan());
        int changed = 0;
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            uint op = words[at] & 65535;
            if (floating ? op is 182 or 183 : op is 138 or 139)
            { words[at] = (words[at] & 0xffff0000u) | opcode; changed++; }
        }
        Assert.Equal(1, changed);
        uint[] result = [0xdeadbeef];
        new CoverageSpirvExecutor(module, new uint[][] { [a, b], result }).Run(1);
        return result[0];
    }

    static GpuComputeProgram InstructionFixture(string variant)
        => GpuShaderBundle.FromAssembly(typeof(CoverageSpirvInstructionTests).Assembly)
            .GetCompute("landing12Readers.coverage-instructions", variant);
}
