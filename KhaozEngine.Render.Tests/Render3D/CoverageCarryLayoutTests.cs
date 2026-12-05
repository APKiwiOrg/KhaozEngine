using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageCarryLayoutTests
{
    [Fact]
    public void Source_and_uncovered_source_rows_alias_before_refinement()
    {
        using var fixture = new CoverageCarryGpuFixture();
        uint[] header = CoverageCarryLayout.WorkHeader(fixture.Actor.Topology);
        // Skin validates this one source row. Transport consumes it through the uncovered alias.
        Assert.Equal(header[0], header[2]);
        Assert.Equal(header[1], header[3]);
        Assert.NotEqual(header[0], header[4]);
    }

    public static IEnumerable<object[]> Stages() => Enumerable.Range(0, 5).Select(i => new object[] { i });
    [Theory]
    [MemberData(nameof(Stages))]
    public void Packed_bindings_include_the_immutable_table(int stage)
    {
        using var f = new CoverageCarryGpuFixture();
        f.Stage();
        var program = CoverageCarryKernelTests.Program(stage);
        GpuResourceKind ro = GpuResourceKind.StructuredBufferReadOnly;
        GpuResourceKind rw = GpuResourceKind.StructuredBufferReadWrite;
        GpuShaderBinding[] common =
        [
            new("CovStaticBuf", 0, 0, ro, 0, 0), new("CovFrameBuf", 0, 1, ro, 1, 1),
            new("CovWorkBuf", 0, 2, rw, 2, 0), new("CovResultsBuf", 0, 3, rw, 3, 1),
        ];
        GpuShaderBinding[] expected = stage switch
        {
            1 => [.. common, new("CarryTableBuf", 0, 4, ro, 4, 2)],
            4 => [.. common, new("CovCurrentBuf", 0, 4, rw, 4, 2)],
            _ => common,
        };
        Assert.Equal(expected, program.Bindings);
        var live = program.Bindings.Where(binding => IsActive(stage, binding.Binding)).ToArray();
        Assert.Equal(live.Select(b => (b.Name, b.Set, b.Binding, b.Kind == ro)), SpirvBindings(program.Compute.Spirv.Span));
        CheckMetal(program.Compute.Msl, live);
        var hlsl = Regex.Matches(program.Compute.Hlsl, @"(?m)^\s*(?<type>\w+)\s+(?<name>\w+?)_\d+\s*:\s*register\((?<file>[a-z])(?<index>\d+)\)\s*;")
            .Select(m => (Name: m.Groups["name"].Value, Type: m.Groups["type"].Value,
                File: m.Groups["file"].Value, Index: int.Parse(m.Groups["index"].Value)))
            .OrderBy(b => b.Name, StringComparer.Ordinal);
        Assert.Equal(live.Select(b => (b.Name, b.Kind == ro ? "ByteAddressBuffer" : "RWByteAddressBuffer",
            b.Kind == ro ? "t" : "u", b.HlslRegister)).OrderBy(b => b.Name, StringComparer.Ordinal), hlsl);
        var pipeline = f.Device.Pipelines[stage];
        var declared = Assert.IsType<CoverageCarryTestDevice.Layout>(Assert.Single(pipeline.Description.ResourceLayouts));
        GpuShaderBindingCheck.RequireMatches(program, [declared.Description]);
        string layout = stage == 1 ? "Coverage.carryTransport" : stage == 4 ? "Coverage.carryPublish" : "Coverage.carry";
        Assert.Equal(declared.Description.Elements, VulkanDescriptorLimitTests.ShippedLayouts[layout].Elements);
    }

    [Fact]
    public void Metal_argument_in_the_wrong_buffer_slot_is_detected()
    {
        var transport = CoverageCarryKernelTests.Program(1);
        var live = transport.Bindings.Where(binding => IsActive(1, binding.Binding)).ToArray();
        string mutant = transport.Compute.Msl.Replace("[[buffer(4)]]", "[[buffer(5)]]", StringComparison.Ordinal);
        Assert.NotEqual(transport.Compute.Msl, mutant);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => CheckMetal(mutant, live));
    }

    static bool IsActive(int stage, int binding)
        => stage == 4 ? binding != 0 : stage == 3 || binding != 3;

    static void CheckMetal(string msl, GpuShaderBinding[] live)
    {
        var found = Regex.Matches(msl, @"(?<const>const )?uint32_t device\*\s+(?<name>\w+?)_\d+\s+\[\[buffer\((?<index>\d+)\)\]\]")
            .Select(m => (Name: m.Groups["name"].Value, Index: int.Parse(m.Groups["index"].Value), ReadOnly: m.Groups["const"].Success))
            .OrderBy(b => b.Index);
        Assert.Equal(live.Select(b => (b.Name, b.MetalIndex, b.Kind == GpuResourceKind.StructuredBufferReadOnly)), found);
        Assert.Equal(live.Length, Regex.Matches(msl, @"\[\[buffer\(").Count);
    }

    static (string Name, int Set, int Binding, bool ReadOnly)[] SpirvBindings(ReadOnlySpan<byte> module)
    {
        var names = new Dictionary<uint, string>();
        var sets = new Dictionary<uint, int>();
        var bindings = new Dictionary<uint, int>();
        var readOnly = new HashSet<uint>();
        var words = MemoryMarshal.Cast<byte, uint>(module);
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            int length = (int)(words[at] >> 16);
            if ((words[at] & 65535) == 5)
                names[words[at + 1]] = Encoding.UTF8.GetString(MemoryMarshal.AsBytes(words.Slice(at + 2, length - 2))).TrimEnd('\0');
            if ((words[at] & 65535) != 71) continue;
            uint id = words[at + 1];
            switch (words[at + 2])
            {
                case 24: readOnly.Add(id); break;
                case 33: bindings.Add(id, (int)words[at + 3]); break;
                case 34: sets.Add(id, (int)words[at + 3]); break;
            }
        }
        return bindings.Select(pair => (Name: names[pair.Key], Set: sets[pair.Key], Binding: pair.Value, ReadOnly: readOnly.Contains(pair.Key)))
            .OrderBy(b => b.Binding).ToArray();
    }
}
