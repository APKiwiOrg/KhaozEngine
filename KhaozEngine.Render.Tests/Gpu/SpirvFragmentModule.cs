using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvFragmentModule
{
    internal readonly List<uint> Entries = [];
    internal readonly Dictionary<uint, Function> Functions = [];
    internal readonly SpirvUniformValues Values = new();
    internal readonly SpirvCountedLoops CountedLoops = new();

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
        var imports = new Dictionary<uint, string>();
        Function? function = null;
        Block? block = null;
        while (instructions.MoveNext())
        {
            var opcode = (Op)instructions.Opcode;
            var words = instructions.Current;
            // A declared integer type in operand one identifies a typed value definition in a Vulkan shader.
            if (words.Length >= 3 && integerTypes.TryGetValue(words[1], out uint width))
                integerValues[words[2]] = width;

            switch (opcode)
            {
                case Op.ExtInstImport:
                    imports.Add(words[1], Encoding.UTF8.GetString(MemoryMarshal.AsBytes(words[2..])).TrimEnd('\0'));
                    break;
                case Op.ExtInst:
                    string set = imports[words[3]];
                    uint instruction = words[4];
                    Assert.True(set == "GLSL.std.450" && instruction is >= 1 and <= 81,
                        $"{label}: unsupported OpExtInst {set} instruction {instruction}.");
                    if (instruction is >= 76 and <= 78)
                        block!.Operations.Add(new Operation(opcode, Derivative: true));
                    else if (instruction is not (35 or 51))
                        module.Values.RecordPureExtInst(words);
                    break;
                case Op.GroupDecorate or Op.GroupMemberDecorate:
                    Assert.Fail($"{label}: Op{opcode} has unclassified uniformity decorations.");
                    break;
                case Op.TypeInt:
                    integerTypes.Add(words[1], words[2]);
                    break;
                case Op.TypeBool:
                    boolTypes.Add(words[1]);
                    break;
                case Op.ConstantTrue or Op.ConstantFalse:
                    boolConstants.Add(words[2], opcode == Op.ConstantTrue);
                    break;
                case Op.Constant when integerTypes.ContainsKey(words[1]):
                    integerConstants.Add(words[2], words[3..].ToArray());
                    break;
                case Op.ConstantNull when boolTypes.Contains(words[1]):
                    boolConstants.Add(words[2], false);
                    break;
                case Op.ConstantNull when integerTypes.ContainsKey(words[1]):
                    integerConstants.Add(words[2], []);
                    break;
                case Op.CopyObject:
                    if (boolConstants.TryGetValue(words[3], out bool condition))
                        boolConstants.Add(words[2], condition);
                    if (integerConstants.TryGetValue(words[3], out var literal))
                        integerConstants.Add(words[2], literal);
                    break;
                case Op.EntryPoint when words[1] == Fragment:
                    module.Entries.Add(words[2]);
                    break;
                case Op.Function:
                    function = new Function();
                    module.Functions.Add(words[2], function);
                    break;
                case Op.FunctionEnd:
                    function = null;
                    block = null;
                    break;
                case Op.Label:
                    block = new Block(words[1]);
                    function!.Blocks.Add(block.Id, block);
                    function.LastBlock = block.Id;
                    if (function.Entry == 0) function.Entry = block.Id;
                    break;
                case Op.SelectionMerge or Op.LoopMerge:
                    block!.Merge = new Merge(opcode, words[1], opcode == Op.LoopMerge ? words[2] : 0);
                    break;
                case Op.Branch:
                    block!.Successors = [words[1]];
                    break;
                case Op.BranchConditional:
                    block!.Condition = words[1];
                    block.Successors = boolConstants.TryGetValue(words[1], out bool value)
                        ? [value ? words[2] : words[3]]
                        : words[2] == words[3] ? [words[2]] : [words[2], words[3]];
                    break;
                case Op.Switch:
                    block!.Condition = words[1];
                    block.Successors = SwitchTargets(words, integerValues, integerConstants, label);
                    block.ConstantDefaultSwitch = words.Length == 3 && integerConstants.ContainsKey(words[1]);
                    break;
                case Op.Return or Op.ReturnValue:
                    block!.Returns = true;
                    break;
                case Op.Phi:
                    block!.Phis.Add((words[2], words[3..].ToArray()));
                    break;
                case Op.FunctionCall:
                    block!.Operations.Add(new Operation(opcode, words[3]));
                    break;
                case Op.Kill or Op.TerminateInvocation or Op.DemoteToHelperInvocation:
                    block!.Operations.Add(new Operation(opcode));
                    break;
                default:
                    if (block is not null && SpirvDerivativeOps.RequiresUniformFlow(opcode, words, label))
                        block.Operations.Add(new Operation(opcode, Derivative: true));
                    break;
            }

            if (block is not null) block.Terminator = opcode;
            module.Values.Read(opcode, words);
            module.CountedLoops.Read(opcode, words, words.Length >= 3 && integerTypes.GetValueOrDefault(words[1]) == 32);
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

    internal sealed class Function
    {
        internal uint Entry;
        internal uint LastBlock;
        internal readonly Dictionary<uint, Block> Blocks = [];
        internal readonly HashSet<uint> Reachable = [];
        internal readonly Dictionary<uint, HashSet<uint>> LoopRegions = [];
        internal readonly List<(uint Merge, HashSet<uint> Region)> LocalSelections = [];
        internal Dictionary<uint, string>? Divergence;
    }

    internal sealed class Block(uint id)
    {
        internal uint Id { get; } = id;
        internal readonly List<(uint Result, uint[] Incoming)> Phis = [];
        internal uint Condition;
        internal uint[] Successors = [];
        internal Merge? Merge;
        internal uint LoopConditionMerge;
        internal Op Terminator;
        internal bool Returns;
        internal bool ConstantDefaultSwitch;
        internal string? UnprovedLoop;
        internal string? OperationFailure;
        internal string? ProgressFailure => UnprovedLoop ?? OperationFailure;
        internal readonly List<Operation> Operations = [];
    }

    internal readonly record struct Merge(Op Kind, uint Target, uint BackEdge);
    internal readonly record struct Operation(Op Kind, uint Callee = 0, bool Derivative = false);
}
