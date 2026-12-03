using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageCarryKernelTests
{
    internal static readonly string[] ProgramIds =
    [
        "coverage.carry-skin", "coverage.carry-transport", "coverage.carry-basis",
        "coverage.carry-gather", "coverage.carry-publish",
    ];

    [Fact]
    public void Production_carry_requests_the_five_precise_compiled_programs_in_order()
    {
        using var fixture = new CoverageCarryGpuFixture();
        fixture.Device.RejectRawCompute = true;
        fixture.Stage();
        Assert.Equal(ProgramIds, fixture.Device.ComputePrograms.Select(program => program.Id));
        Assert.All(fixture.Device.ComputePrograms, program =>
        {
            Assert.Equal("", program.Variant);
            Assert.True(program.PreciseMath);
            Assert.Equal((64u, 1u, 1u), (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ));
        });
    }

    internal static GpuComputeProgram Program(int stage) => Render3DShaderBundle.GetCompute(ProgramIds[stage]);
    internal static byte[] Module(int stage) => Program(stage).Compute.Spirv.ToArray();

    public static IEnumerable<object[]> Stages() => Enumerable.Range(0, 5).Select(i => new object[] { i });
    [Fact]
    public void Runtime_inventory_contains_only_the_retained_stages_and_atomic_publication()
    {
        Assert.Equal(new[] { "CoverageCarrySkin", "CoverageCarryTransport", "CoverageCarryBasis", "CoverageCarryGather", "CoverageCarryPublish" },
            CoverageCarryShaders.Kernels.Select(k => k.Name));
        var programs = GpuShaderBundle.FromAssembly(typeof(CoverageCarryBatch).Assembly).ComputePrograms
            .Where(program => program.Id.StartsWith("coverage.", StringComparison.Ordinal));
        Assert.Equal(ProgramIds.Order(StringComparer.Ordinal).Select(id => (id, "")),
            programs.Select(program => (program.Id, program.Variant)).OrderBy(key => key.Id, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public void Physical_programs_keep_the_retained_scalar_worker_and_size_caps(int stage)
    {
        var program = Program(stage);
        Assert.True(program.PreciseMath);
        byte[] module = program.Compute.Spirv.ToArray();
        string hlsl = program.Compute.Hlsl;
        string msl = program.Compute.Msl;
        Assert.InRange(Encoding.UTF8.GetByteCount(hlsl), 1, 100_000);
        Assert.InRange(Encoding.UTF8.GetByteCount(msl), 1, 100_000);
        ValidateCallTree(module, stage == 1);
        CoverageSpirvAccessAudit.Validate(module, program.Id, constantPrivateArrays: true);
        Assert.DoesNotContain(program.Bindings, binding => binding.Name.Contains("Previous", StringComparison.Ordinal));
        Assert.DoesNotContain("covPredicateProduct", hlsl);
        Assert.DoesNotContain("covExactProduct", hlsl);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Cancellation_sensitive_direction_arithmetic_has_NoContraction(int stage)
    {
        byte[] module = Module(stage);
        uint[] words = MemoryMarshal.Cast<byte, uint>(module).ToArray();
        var decorated = new HashSet<uint>();
        var arithmetic = new List<uint>();
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            uint opcode = words[at] & 65535;
            if (opcode == 71 && words[at + 2] == 42) decorated.Add(words[at + 1]);
            if (opcode is 129 or 131 or 133 or 142 or 148) arithmetic.Add(words[at + 2]);
        }
        Assert.NotEmpty(arithmetic);
        Assert.All(arithmetic, id => Assert.Contains(id, decorated));
    }

    [Fact]
    public void Publication_tail_lanes_reach_every_barrier()
    {
        byte[] module = Module(4);
        uint[] words = MemoryMarshal.Cast<byte, uint>(module).ToArray();
        uint entry = 0, function = 0;
        var body = new List<uint>();
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            uint opcode = words[at] & 65535;
            if (opcode == 15) entry = words[at + 2];
            if (opcode == 54) function = words[at + 2];
            if (function == entry) body.Add(opcode);
            if (opcode == 56) function = 0;
        }
        Assert.Contains(224u, body);
        Assert.Single(body, opcode => opcode == 253);
        Assert.True(body.IndexOf(253) > body.LastIndexOf(224));
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void Actor_status_is_read_only_after_the_error_producing_dispatch(int stage, bool readsStatus)
    {
        byte[] module = Module(stage);
        uint[] words = MemoryMarshal.Cast<byte, uint>(module).ToArray();
        var pointers = new HashSet<uint>();
        var instructions = new List<uint[]>();
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            int length = (int)(words[at] >> 16);
            uint opcode = words[at] & 65535;
            if (opcode == 71 && words[at + 2] == 33 && words[at + 3] == 3) pointers.Add(words[at + 1]);
            instructions.Add(words.AsSpan(at, length).ToArray());
        }
        Assert.Single(pointers);
        bool read = false;
        foreach (uint[] instruction in instructions)
        {
            uint opcode = instruction[0] & 65535;
            if (opcode is 65 or 66 && pointers.Contains(instruction[3])) pointers.Add(instruction[2]);
            if (opcode == 61 && pointers.Contains(instruction[3])) read = true;
        }
        Assert.Equal(readsStatus, read);
    }

    static void ValidateCallTree(byte[] module, bool scalarWorker)
    {
        uint[] words = MemoryMarshal.Cast<byte, uint>(module).ToArray();
        var names = new Dictionary<uint, string>();
        var functions = new Dictionary<uint, (int Instructions, int Returns, List<uint> Calls)>();
        uint current = 0, entry = 0;
        int globals = 0;
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            int length = (int)(words[at] >> 16), op = (int)(words[at] & 65535);
            if (op == 5) names[words[at + 1]] = Encoding.UTF8.GetString(MemoryMarshal.AsBytes(words.AsSpan(at + 2, length - 2))).TrimEnd('\0');
            if (op == 15) entry = words[at + 2];
            if (op == 54) { current = words[at + 2]; functions.Add(current, (0, 0, [])); }
            if (current == 0) globals++;
            else
            {
                var function = functions[current];
                function.Instructions++;
                if (op is 253 or 254) function.Returns++;
                if (op == 57) function.Calls.Add(words[at + 3]);
                if (op == 246) Assert.NotEqual(0u, words[at + 3] & 2u);
                functions[current] = function;
            }
            if (op == 56) current = 0;
        }
        long Bound(uint id) => functions[id].Instructions + 8L * Math.Max(0, functions[id].Returns - 1) + functions[id].Calls.Sum(Bound);
        int Sites(uint id, string helper) => functions[id].Calls.Sum(c =>
            (names.GetValueOrDefault(c, "").Equals(helper, StringComparison.Ordinal) ? 1 : 0) + Sites(c, helper));
        Assert.InRange(globals + Bound(entry), 1, 30_000);
        foreach (string helper in new[] { "covExactWorker", "covRoundOperation", "covCorrectPositive", "covRoundedAtOrBelow", "covResidualProduct", "covExactMul32" })
            Assert.Equal(scalarWorker ? 1 : 0, Sites(entry, helper));
    }
}
