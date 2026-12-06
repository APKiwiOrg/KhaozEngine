using System;
using System.Collections.Generic;
using System.Linq;
using Block = KhaozEngine.Tests.Gpu.SpirvFragmentModule.Block;
using Function = KhaozEngine.Tests.Gpu.SpirvFragmentModule.Function;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal sealed class SpirvCountedLoops
{
    readonly Dictionary<uint, int> _literals = [];
    readonly Dictionary<uint, (uint Left, uint Right)> _increments = [];
    readonly Dictionary<uint, (uint Left, uint Right)> _signedLimits = [];

    internal void Read(Op opcode, ReadOnlySpan<uint> words, bool integer32)
    {
        switch (opcode)
        {
            case Op.Constant when integer32:
                _literals.Add(words[2], unchecked((int)words[3]));
                break;
            case Op.ConstantNull when integer32:
                _literals.Add(words[2], 0);
                break;
            case Op.IAdd when integer32:
                _increments.Add(words[2], (words[3], words[4]));
                break;
            case Op.SLessThan:
                _signedLimits.Add(words[2], (words[3], words[4]));
                break;
        }
    }

    internal Loop? Find(Function function, Block header, uint merge, uint backEdge, HashSet<uint> region)
    {
        var guard = FindGuard(function, header, merge);
        if (guard is null || !_signedLimits.TryGetValue(guard.Condition, out var limit) ||
            !_literals.TryGetValue(limit.Right, out int bound) || bound <= 0 ||
            function.Blocks[backEdge].Successors is not [uint repeat] || repeat != header.Id)
            return null;

        foreach (var phi in header.Phis)
        {
            if (phi.Result != limit.Left || phi.Incoming is not [_, _, _, _]) continue;
            uint[] incoming = phi.Incoming;
            int step = incoming[1] == backEdge ? 0 : 2;
            int initial = 2 - step;
            if (incoming[step + 1] != backEdge || region.Contains(incoming[initial + 1]) ||
                !IsLiteral(incoming[initial], 0) || !_increments.TryGetValue(incoming[step], out var increment) ||
                !(increment.Left == phi.Result && IsLiteral(increment.Right, 1) ||
                  increment.Right == phi.Result && IsLiteral(increment.Left, 1)))
                continue;

            uint[] edges = region.Where(id => id == backEdge || function.Blocks[id].Successors.Contains(merge)).ToArray();
            return new Loop(phi.Result, region, edges);
        }

        return null;
    }

    bool IsLiteral(uint id, int value) => _literals.TryGetValue(id, out int literal) && literal == value;

    static Block? FindGuard(Function function, Block header, uint merge)
    {
        var seen = new HashSet<uint> { header.Id, merge };
        var block = header;
        while (block.Successors is [uint next] && seen.Add(next))
            block = function.Blocks[next];

        if (block.Terminator != Op.BranchConditional || block.Successors is not [uint body, uint exit] ||
            seen.Contains(body) || seen.Contains(exit) && exit != merge)
            return null;
        return exit == merge || function.Blocks[exit].Successors is [uint target] && target == merge ? block : null;
    }

    internal sealed record Loop(uint Counter, HashSet<uint> Region, uint[] Edges);
}
