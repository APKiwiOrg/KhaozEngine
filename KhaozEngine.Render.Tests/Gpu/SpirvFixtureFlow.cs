using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvFixtureFlow
{
    internal const int HeaderBytes = 20;
    internal const Op Fwidth = (Op)209;
    const Op FOrdLessThan = (Op)184;
    const uint Fragment = 4, BuiltIn = 11, FragCoord = 15;
    readonly List<Instruction> _code = [];

    internal SpirvFixtureFlow(GpuShaderProgram program)
    {
        var reader = new SpirvLocalSize.Instructions(program.Fragment.Spirv.Span, program.Id);
        uint function = 0, block = 0;
        for (int offset = HeaderBytes; reader.MoveNext(); offset += reader.Current.Length * sizeof(uint))
        {
            var op = (Op)reader.Opcode;
            var words = reader.Current;
            if (op == Op.Function) function = words[2];
            if (op == Op.Label) block = words[1];
            if (op == Op.FunctionEnd) block = 0;
            _code.Add(new Instruction(op, offset, function, block, words.ToArray()));
            if (op == Op.FunctionEnd) function = 0;
        }
        Entry = Assert.Single(_code, instruction =>
            instruction.Op == Op.EntryPoint && instruction.Words[1] == Fragment).Words[2];
    }

    internal uint Entry { get; }

    internal Instruction FirstFunction => _code.First(instruction => instruction.Op == Op.Function);

    internal IEnumerable<Instruction> DebugNames(uint id) =>
        _code.Where(instruction => instruction.Op == Op.Name && instruction.Words[1] == id);

    internal IEnumerable<Instruction> InFunction(uint function, Op opcode) =>
        _code.Where(instruction => instruction.Function == function && instruction.Op == opcode);

    internal IEnumerable<Instruction> InBlock(uint function, uint block) =>
        _code.Where(instruction => instruction.Function == function && instruction.Block == block);

    internal Instruction One(uint function, Op opcode) => Assert.Single(InFunction(function, opcode));

    internal Instruction Terminator(uint function, uint block) => InBlock(function, block).Last();

    internal Selection VaryingSelection(uint function)
    {
        var branch = Assert.Single(InFunction(function, Op.BranchConditional), instruction =>
            InBlock(function, instruction.Block).Any(member => member.Op == Op.SelectionMerge));
        var comparison = Assert.Single(InBlock(function, branch.Block), instruction => instruction.Op == FOrdLessThan);
        var merge = Assert.Single(InBlock(function, branch.Block), instruction => instruction.Op == Op.SelectionMerge).Words[1];
        Assert.Equal(comparison.Words[2], branch.Words[1]);
        Assert.Equal(merge, branch.Words[3]);
        Assert.NotEqual(merge, branch.Words[2]);
        return new Selection(branch.Block, branch.Words[2], merge, comparison.Words[3], comparison.Words[4], comparison.Words[1]);
    }

    internal void RequireFragmentX(uint value)
    {
        var extract = RequireXComponent(value);
        RequireFragmentPosition(extract.Words[3]);
    }

    internal void RequireFragmentUv(uint value)
    {
        var scale = Definition(Op.FMul, value);
        var xy = Definition(Op.VectorShuffle, scale.Words[3]);
        Assert.Equal(0u, xy.Words[5]);
        Assert.Equal(1u, xy.Words[6]);
        RequireFragmentPosition(xy.Words[3]);
    }

    private void RequireFragmentPosition(uint value)
    {
        var load = Definition(Op.Load, value);
        Assert.Contains(_code, instruction => instruction.Op == Op.Decorate &&
            instruction.Words[1] == load.Words[3] && instruction.Words[2] == BuiltIn && instruction.Words[3] == FragCoord);
    }

    internal Instruction RequireXComponent(uint value)
    {
        var extract = Definition(Op.CompositeExtract, value);
        Assert.Equal(5, extract.Words.Length);
        Assert.Equal(0u, extract.Words[4]);
        return extract;
    }

    internal void RequireFloat(uint constant, float value)
    {
        var definition = Definition(Op.Constant, constant);
        RequireFloatType(definition.Words[1]);
        Assert.Equal(BitConverter.SingleToUInt32Bits(value), definition.Words[3]);
    }

    internal uint ReturnType(uint function)
    {
        uint type = One(function, Op.Function).Words[1];
        RequireFloatType(type);
        return type;
    }

    internal void RequireAfter(uint function, uint start, uint target)
    {
        var visited = new HashSet<uint>();
        while (start != target && visited.Add(start))
        {
            var edge = Terminator(function, start);
            Assert.Equal(Op.Branch, edge.Op);
            start = edge.Words[1];
        }
        Assert.Equal(target, start);
    }

    private void RequireFloatType(uint id)
    {
        var type = Assert.Single(_code, instruction => instruction.Op == Op.TypeFloat && instruction.Words[1] == id);
        Assert.Equal(32u, type.Words[2]);
    }

    private Instruction Definition(Op op, uint id) =>
        Assert.Single(_code, instruction => instruction.Op == op && instruction.Words[2] == id);

    internal sealed record Instruction(Op Op, int Offset, uint Function, uint Block, uint[] Words);
    internal sealed record Selection(uint Header, uint TrueArm, uint Merge, uint Left, uint Right, uint ConditionType);
}
