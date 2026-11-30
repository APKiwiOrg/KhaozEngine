using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvFragmentModule
{
    internal readonly List<uint> Entries = [];
    internal readonly Dictionary<uint, Function> Functions = [];
    readonly Dictionary<uint, uint[]> _uniformOperands = [];
    readonly Dictionary<uint, bool> _uniform = [];

    internal static SpirvFragmentModule Read(ReadOnlySpan<byte> code, string label)
    {
        const uint Fragment = 4;
        var module = new SpirvFragmentModule();
        var instructions = new SpirvLocalSize.Instructions(code, label);
        var integerTypes = new Dictionary<uint, uint>();
        var integerValues = new Dictionary<uint, uint>();
        var boolTypes = new HashSet<uint>();
        var boolConstants = new Dictionary<uint, bool>();
        var integerConstants = new Dictionary<uint, uint[]>();
        Function? function = null;
        Block? block = null;
        while (instructions.MoveNext())
        {
            var opcode = (SpirvOp)instructions.Opcode;
            var words = instructions.Current;
            // A declared integer type in operand one identifies a typed value definition in a Vulkan shader.
            if (words.Length >= 3 && integerTypes.TryGetValue(words[1], out uint width))
                integerValues[words[2]] = width;

            switch (opcode)
            {
                case SpirvOp.OpTypeInt:
                    integerTypes.Add(words[1], words[2]);
                    break;
                case SpirvOp.OpTypeBool:
                    boolTypes.Add(words[1]);
                    break;
                case SpirvOp.OpConstantTrue or SpirvOp.OpConstantFalse:
                    boolConstants.Add(words[2], opcode == SpirvOp.OpConstantTrue);
                    break;
                case SpirvOp.OpConstant when integerTypes.ContainsKey(words[1]):
                    integerConstants.Add(words[2], words[3..].ToArray());
                    break;
                case SpirvOp.OpConstantNull when boolTypes.Contains(words[1]):
                    boolConstants.Add(words[2], false);
                    break;
                case SpirvOp.OpConstantNull when integerTypes.ContainsKey(words[1]):
                    integerConstants.Add(words[2], []);
                    break;
                case SpirvOp.OpCopyObject:
                    if (boolConstants.TryGetValue(words[3], out bool condition))
                        boolConstants.Add(words[2], condition);
                    if (integerConstants.TryGetValue(words[3], out var literal))
                        integerConstants.Add(words[2], literal);
                    break;
                case SpirvOp.OpEntryPoint when words[1] == Fragment:
                    module.Entries.Add(words[2]);
                    break;
                case SpirvOp.OpFunction:
                    function = new Function();
                    module.Functions.Add(words[2], function);
                    break;
                case SpirvOp.OpFunctionEnd:
                    function = null;
                    block = null;
                    break;
                case SpirvOp.OpLabel:
                    block = new Block(words[1]);
                    function!.Blocks.Add(block.Id, block);
                    if (function.Entry == 0) function.Entry = block.Id;
                    break;
                case SpirvOp.OpSelectionMerge or SpirvOp.OpLoopMerge:
                    block!.Merge = new Merge(opcode, words[1]);
                    break;
                case SpirvOp.OpBranch:
                    block!.Successors = [words[1]];
                    break;
                case SpirvOp.OpBranchConditional:
                    block!.Condition = words[1];
                    block.Successors = boolConstants.TryGetValue(words[1], out bool value)
                        ? [value ? words[2] : words[3]]
                        : words[2] == words[3] ? [words[2]] : [words[2], words[3]];
                    break;
                case SpirvOp.OpSwitch:
                    block!.Condition = words[1];
                    block.Successors = SwitchTargets(words, integerValues, integerConstants, label);
                    break;
                case SpirvOp.OpReturn or SpirvOp.OpReturnValue:
                    block!.Returns = true;
                    break;
                case SpirvOp.OpFunctionCall:
                    block!.Operations.Add(new Operation(opcode, words[3]));
                    break;
                case SpirvOp.OpKill or SpirvOp.OpTerminateInvocation or SpirvOp.OpDemoteToHelperInvocation:
                case var op when op.UsesDerivatives():
                    block!.Operations.Add(new Operation(opcode));
                    break;
            }

            if (block is not null) block.Terminator = opcode;
            if (UniformOperands(opcode, words) is { } operands)
                module._uniformOperands.Add(words[2], operands);
        }
        return module;
    }

    static uint[] SwitchTargets(ReadOnlySpan<uint> words, Dictionary<uint, uint> integerValues,
        Dictionary<uint, uint[]> integerConstants, string label)
    {
        if (words.Length == 3) return [words[2]];
        Assert.True(integerValues.TryGetValue(words[1], out uint width), $"{label}: OpSwitch selector %{words[1]} has no declared integer type.");
        int literalWords = (int)((width + 31) / 32);
        var targets = new HashSet<uint> { words[2] };
        var known = integerConstants.GetValueOrDefault(words[1]);
        for (int i = 3; i < words.Length; i += literalWords + 1)
        {
            uint target = words[i + literalWords];
            if (known is null) targets.Add(target);
            else if (MatchesLiteral(words.Slice(i, literalWords), known, width)) return [target];
        }
        return targets.ToArray();
    }

    static bool MatchesLiteral(ReadOnlySpan<uint> literal, uint[] known, uint width)
    {
        for (int i = 0; i < literal.Length; i++)
        {
            uint value = i < known.Length ? known[i] : 0;
            uint significant = i == literal.Length - 1 && width % 32 != 0 ? (1u << (int)(width % 32)) - 1 : uint.MaxValue;
            if (((value ^ literal[i]) & significant) != 0) return false;
        }
        return true;
    }

    static uint[]? UniformOperands(SpirvOp opcode, ReadOnlySpan<uint> words) => (uint)opcode switch
    {
        >= 41 and <= 44 or 46 or >= 48 and <= 52 => [],
        59 when words[3] is 0 or 2 or 9 => [], // UniformConstant, Uniform and PushConstant.
        61 or 81 or 83 => [words[3]], // Load, CompositeExtract and CopyObject.
        79 or 82 => [words[3], words[4]], // VectorShuffle and CompositeInsert end in literal indices.
        65 or 66 or 67 or 70 or 77 or 78 or 80 => words[3..].ToArray(),
        >= 109 and <= 119 or 124 or >= 126 and <= 152 or >= 154 and <= 191 or >= 194 and <= 205 => words[3..].ToArray(),
        _ => null,
    };

    internal bool IsUniform(uint value)
    {
        if (_uniform.TryGetValue(value, out bool uniform)) return uniform;
        uniform = _uniformOperands.TryGetValue(value, out var operands) && operands.All(IsUniform);
        _uniform.Add(value, uniform);
        return uniform;
    }

    internal sealed class Function
    {
        internal uint Entry;
        internal readonly Dictionary<uint, Block> Blocks = [];
        internal readonly HashSet<uint> Reachable = [];
        internal Dictionary<uint, string>? Divergence;
    }

    internal sealed class Block(uint id)
    {
        internal uint Id { get; } = id;
        internal uint Condition;
        internal uint[] Successors = [];
        internal Merge? Merge;
        internal uint LoopConditionMerge;
        internal SpirvOp Terminator;
        internal bool Returns;
        internal string? UnprovedLoop;
        internal string? OperationFailure;
        internal string? ProgressFailure => UnprovedLoop ?? OperationFailure;
        internal readonly List<Operation> Operations = [];
    }

    internal readonly record struct Merge(SpirvOp Kind, uint Target);
    internal readonly record struct Operation(SpirvOp Kind, uint Callee = 0);
}
