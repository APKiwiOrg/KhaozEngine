using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal readonly record struct SpirvInstruction(SpirvOpcode Opcode, uint[] Operands);

internal static class SpirvInterfaceUses
{
    internal static HashSet<uint> Read(IReadOnlyList<SpirvInstruction> code)
    {
        var functionEntries = new Dictionary<uint, uint>();
        var blockOffsets = new Dictionary<uint, int>();
        // Each bundled stage has its own single-entry SPIR-V module.
        uint entry = code.Single(instruction => instruction.Opcode == Op.EntryPoint).Operands[1];
        uint function = 0;
        for (int i = 0; i < code.Count; i++)
        {
            var (opcode, words) = code[i];
            switch (opcode)
            {
                case Op.Function:
                    function = words[1];
                    break;
                case Op.Label:
                    functionEntries.TryAdd(function, words[0]);
                    blockOffsets.Add(words[0], i + 1);
                    break;
                case Op.Capability when words[0] is not ((uint)SpirvCapability.Shader or (uint)SpirvCapability.ImageQuery):
                case Op.MemoryModel when words[0] != 0:
                case Op.TypeInt when words[1] != 32:
                case Op.Extension or Op.GroupDecorate or Op.GroupMemberDecorate:
                    throw new NotSupportedException($"Unclassified SPIR-V interface form: Op{opcode} {words[0]}.");
                case Op.ExtInstImport when ExtensionSet(words) != "GLSL.std.450":
                    throw new NotSupportedException($"Unclassified SPIR-V extended instruction set: {ExtensionSet(words)}.");
            }
        }

        var used = new HashSet<uint>();
        var visited = new HashSet<uint>();
        var pending = new Stack<uint>();
        pending.Push(functionEntries[entry]);
        while (pending.TryPop(out uint block))
        {
            if (!visited.Add(block)) continue;
            for (int i = blockOffsets[block]; i < code.Count; i++)
            {
                var (opcode, words) = code[i];
                if (opcode is Op.Label or Op.FunctionEnd) break;
                RecordUses(used, opcode, words);
                switch (opcode)
                {
                    case Op.FunctionCall:
                        pending.Push(functionEntries[words[2]]);
                        break;
                    // Structured targets can belong to the region with no ordinary predecessor.
                    case Op.Branch or Op.SelectionMerge:
                        pending.Push(words[0]);
                        break;
                    case Op.LoopMerge:
                        pending.Push(words[0]);
                        pending.Push(words[1]);
                        break;
                    case Op.BranchConditional:
                        pending.Push(words[1]);
                        pending.Push(words[2]);
                        break;
                    case Op.Switch:
                        pending.Push(words[1]);
                        for (int target = 3; target < words.Length; target += 2)
                            pending.Push(words[target]);
                        break;
                }
            }
        }
        return used;
    }

    static void RecordUses(HashSet<uint> used, SpirvOpcode opcode, uint[] words)
    {
        switch (opcode)
        {
            case Op.Load or Op.AccessChain or Op.InBoundsAccessChain or Op.PtrAccessChain or Op.InBoundsPtrAccessChain
                or Op.CopyObject or Op.ArrayLength or Op.ImageTexelPointer or Op.AtomicLoad or >= Op.AtomicExchange and <= Op.AtomicXor:
                used.Add(words[2]);
                break;
            case Op.Store or Op.AtomicStore or Op.ReturnValue:
                used.Add(words[0]);
                break;
            case Op.CopyMemory or Op.CopyMemorySized:
                used.Add(words[0]);
                used.Add(words[1]);
                break;
            case Op.FunctionCall or Op.Select:
                used.UnionWith(words[3..]);
                break;
            case Op.Phi:
                for (int value = 2; value < words.Length; value += 2)
                    used.Add(words[value]);
                break;
            case Op.ExtInst:
                used.UnionWith(words[4..]);
                break;
        }
    }

    static string ExtensionSet(uint[] words)
        => Encoding.UTF8.GetString(MemoryMarshal.AsBytes(words.AsSpan(1))).TrimEnd('\0');
}
