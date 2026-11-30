using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvFragmentDerivativeOrder
{
    const uint OpEntryPoint = 15, OpTypeInt = 21, OpFunction = 54, OpFunctionEnd = 56;
    const uint OpFunctionCall = 57, OpVariable = 59, OpLoad = 61;
    const uint OpLabel = 248, OpBranch = 249, OpBranchConditional = 250, OpSwitch = 251;
    const uint OpKill = 252, OpTerminateInvocation = 4416, OpDemoteToHelperInvocation = 5380;

    /// <summary>Checks reachable fragment derivatives and implicit samples for divergent branches and discarded lanes.</summary>
    internal static void RequireBeforeDiscardOrReturn(GpuShaderProgram program)
    {
        string label = program.Variant.Length == 0 ? program.Id : $"{program.Id}/{program.Variant}";
        new Analysis(label).Require(program.Fragment.Spirv.Span);
    }

    static bool UsesDerivatives(uint opcode) => opcode is >= 207 and <= 215 or 87 or 89 or 91 or 93 or 305 or 307 or 309 or 311;

    sealed class Analysis(string label)
    {
        const uint FragmentExecutionModel = 4;
        readonly Dictionary<uint, Function> _functions = [];
        readonly Dictionary<uint, uint[]> _uniformOperands = [];
        readonly Dictionary<uint, bool> _uniform = [];
        readonly Dictionary<(uint Function, bool MissingLanes), bool> _functionDiscards = [];

        internal void Require(ReadOnlySpan<byte> code)
        {
            var entries = ReadFunctions(code);
            Assert.NotEmpty(entries);
            foreach (uint entry in entries)
                VisitFunction(entry, missingLanes: false);
        }

        List<uint> ReadFunctions(ReadOnlySpan<byte> code)
        {
            var instructions = new SpirvLocalSize.Instructions(code, label);
            var entries = new List<uint>();
            var integerTypes = new Dictionary<uint, uint>();
            var integerValues = new Dictionary<uint, uint>();
            Function? function = null;
            Block? block = null;
            while (instructions.MoveNext())
            {
                uint opcode = instructions.Opcode;
                var words = instructions.Current;
                switch (opcode)
                {
                    case OpTypeInt:
                        integerTypes.Add(words[1], words[2]);
                        break;
                    case OpEntryPoint when words[1] == FragmentExecutionModel:
                        entries.Add(words[2]);
                        break;
                    case OpFunction:
                        function = new Function();
                        _functions.Add(words[2], function);
                        break;
                    case OpFunctionEnd:
                        function = null;
                        block = null;
                        break;
                    case OpLabel:
                        block = new Block();
                        function!.Blocks.Add(words[1], block);
                        if (function.Entry == 0) function.Entry = words[1];
                        break;
                    case OpBranch:
                        block!.Successors = [words[1]];
                        break;
                    case OpBranchConditional:
                        block!.Condition = words[1];
                        block.Successors = words[2] == words[3] ? [words[2]] : [words[2], words[3]];
                        break;
                    case OpSwitch:
                        block!.Condition = words[1];
                        block.Successors = SwitchTargets(words, integerValues);
                        break;
                    case OpFunctionCall:
                        block!.Operations.Add((opcode, words[3]));
                        break;
                    case OpKill or OpTerminateInvocation or OpDemoteToHelperInvocation:
                    case var op when UsesDerivatives(op):
                        block!.Operations.Add((opcode, 0));
                        break;
                }

                var operands = UniformOperands(opcode, words);
                if (operands is not null)
                    _uniformOperands.Add(words[2], operands);
                if ((operands is not null || opcode is 45 or 55 or OpFunctionCall or OpLoad or 245)
                    && integerTypes.TryGetValue(words[1], out uint width))
                    integerValues.Add(words[2], width);
            }
            return entries;
        }

        uint[] SwitchTargets(ReadOnlySpan<uint> words, Dictionary<uint, uint> integerValues)
        {
            if (words.Length == 3) return [words[2]];
            Assert.True(integerValues.TryGetValue(words[1], out uint width), $"{label}: unknown OpSwitch selector width.");
            int literalWords = (int)((width + 31) / 32);
            var targets = new HashSet<uint> { words[2] };
            for (int i = 3 + literalWords; i < words.Length; i += literalWords + 1)
                targets.Add(words[i]);
            return targets.ToArray();
        }

        static uint[]? UniformOperands(uint opcode, ReadOnlySpan<uint> words) => opcode switch
        {
            >= 41 and <= 44 or 46 or >= 48 and <= 52 => [],
            OpVariable when words[3] is 0 or 2 or 9 => [], // UniformConstant, Uniform and PushConstant.
            OpLoad or 81 or 83 => [words[3]], // CompositeExtract and CopyObject have one value operand.
            79 or 82 => [words[3], words[4]], // VectorShuffle and CompositeInsert end in literal indices.
            65 or 66 or 67 or 70 or 77 or 78 or 80 => words[3..].ToArray(),
            >= 109 and <= 119 or 124 or >= 126 and <= 152 or >= 154 and <= 191 or >= 194 and <= 205 => words[3..].ToArray(),
            _ => null,
        };

        bool IsUniform(uint value)
        {
            if (_uniform.TryGetValue(value, out bool uniform)) return uniform;
            uniform = _uniformOperands.TryGetValue(value, out var operands) && operands.All(IsUniform);
            _uniform.Add(value, uniform);
            return uniform;
        }

        bool VisitFunction(uint id, bool missingLanes)
        {
            var call = (id, missingLanes);
            if (_functionDiscards.TryGetValue(call, out bool mayDiscard)) return mayDiscard;

            var function = _functions[id];
            var divergent = function.DivergentBlocks ??= FindDivergentBlocks(function);
            var pending = new Queue<(uint Label, bool MissingLanes)>();
            var visited = new HashSet<(uint Label, bool MissingLanes)>();
            pending.Enqueue((function.Entry, missingLanes));
            while (pending.TryDequeue(out var path))
            {
                if (!visited.Add(path)) continue;
                var block = function.Blocks[path.Label];
                bool discardedOnPath = path.MissingLanes;
                foreach (var (opcode, callee) in block.Operations)
                {
                    bool divergentHere = discardedOnPath || divergent.Contains(path.Label);
                    if (UsesDerivatives(opcode))
                        Assert.False(divergentHere,
                            $"{label}: fragment function %{id}, block %{path.Label} uses derivative opcode {opcode} under divergent control flow.");
                    else if (opcode != OpFunctionCall || VisitFunction(callee, divergentHere))
                    {
                        discardedOnPath = true;
                        mayDiscard = true;
                    }
                }
                foreach (uint target in block.Successors)
                    pending.Enqueue((target, discardedOnPath));
            }

            _functionDiscards.Add(call, mayDiscard);
            return mayDiscard;
        }

        HashSet<uint> FindDivergentBlocks(Function function)
        {
            var divergentBranches = function.Blocks
                .Where(pair => pair.Value.Successors.Length > 1 && !IsUniform(pair.Value.Condition)).ToArray();
            var divergent = new HashSet<uint>();
            if (divergentBranches.Length == 0) return divergent;

            var joins = SpirvPostdominators.Find(function.Blocks.ToDictionary(pair => pair.Key, pair => pair.Value.Successors));
            foreach (var (id, block) in divergentBranches)
            {
                uint join = joins[id];
                var visited = new HashSet<uint>();
                var pending = new Queue<uint>(block.Successors);
                while (pending.TryDequeue(out uint target))
                {
                    if (target == join || !visited.Add(target)) continue;
                    divergent.Add(target);
                    foreach (uint next in function.Blocks[target].Successors)
                        pending.Enqueue(next);
                }
            }
            return divergent;
        }
    }

    sealed class Function
    {
        internal uint Entry;
        internal readonly Dictionary<uint, Block> Blocks = [];
        internal HashSet<uint>? DivergentBlocks;
    }

    sealed class Block
    {
        internal uint Condition;
        internal uint[] Successors = [];
        internal readonly List<(uint Opcode, uint Callee)> Operations = [];
    }
}
