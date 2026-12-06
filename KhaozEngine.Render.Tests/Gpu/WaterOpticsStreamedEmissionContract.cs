using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;
using Opcode = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

// Validate the optimized production module's cache operands, rather than only GLSL or loop bounds.
internal static class WaterOpticsStreamedEmissionContract
{
    internal readonly record struct SpirvLoop(uint Bound, uint Header, uint Merge, uint Counter);

    internal static void VerifyBundled(ReadOnlySpan<byte> module, SpirvLoop[] loops)
    {
        var code = Read(module);
        var blocks = IndexBlocks(code);
        var successors = blocks.ToDictionary(block => block.Key, block => Successors(code, block.Value[^1]));
        var constants = code.Where(i => Is(i, Opcode.Constant) && i.Length == 4).ToDictionary(i => i[2], i => i[3]);
        uint uintType = Assert.Single(code, i => Is(i, Opcode.TypeInt) && i[2] == 32 && i[3] == 0)[1];
        var origin = LoopBlocks(successors, Assert.Single(loops, loop => loop.Bound == 2));
        VerifyOrigin(origin.SelectMany(block => blocks[block]).ToArray(), uintType, code);

        var arrays = code.Where(i => Is(i, Opcode.TypeArray)).ToArray();
        Assert.DoesNotContain(arrays, i => constants[i[3]] == 18);
        uint recordType = Assert.Single(code, i => Is(i, Opcode.TypeVector) && i[2] == uintType && i[3] == 4)[1];
        uint[] bank = Assert.Single(arrays, i => constants[i[3]] == 6);
        Assert.Equal(recordType, bank[2]);
        const uint functionStorage = 7;
        uint bankPointer = Assert.Single(code, i => Is(i, Opcode.TypePointer) && i[2] == functionStorage && i[3] == bank[1])[1];
        uint bankId = Assert.Single(code, i => Is(i, Opcode.Variable) && i[1] == bankPointer)[2];

        uint[][] addresses = code.Where(i => !Is(i, Opcode.Variable) && i.Skip(1).Contains(bankId)).ToArray();
        Assert.Equal(2, addresses.Length);
        Assert.All(addresses, address =>
        {
            Assert.True(Is(address, Opcode.AccessChain));
            Assert.Equal(5, address.Length);
            Assert.Equal(bankId, address[3]);
        });
        var write = Assert.Single(code, i => Is(i, Opcode.Store) && addresses.Any(a => a[2] == i[1]));
        var read = Assert.Single(code, i => Is(i, Opcode.Load) && addresses.Any(a => a[2] == i[3]));
        Assert.Equal(recordType, read[1]);
        Assert.Contains(code, i => Is(i, Opcode.CompositeConstruct) && i[1] == recordType && i[2] == write[2]);

        var preprocessing = AccessLoop(write[1]);
        var preprocessingBlocks = LoopBlocks(successors, preprocessing);
        Assert.Contains(write, preprocessingBlocks.SelectMany(block => blocks[block]));
        var contribution = AccessLoop(read[3]);
        var scan = LoopBlocks(successors, Assert.Single(loops, loop => loop.Bound == 18));
        var contributionBlocks = LoopBlocks(successors, contribution);
        Assert.DoesNotContain(write, scan.SelectMany(block => blocks[block]));
        Assert.True(contributionBlocks.IsSubsetOf(scan));
        var visits = contributionBlocks.SelectMany(block => blocks[block]).ToArray();
        Assert.Contains(read, visits);
        Assert.DoesNotContain(code, i => Is(i, Opcode.VectorExtractDynamic) && i[3] == read[2]);
        var scalarLanes = code.Where(i => Is(i, Opcode.CompositeExtract) && i[3] == read[2]).ToArray();
        Assert.Equal(new uint[] { 0, 1, 2, 3 }, scalarLanes.Select(i => i[4]).Order());
        Assert.All(scalarLanes, lane =>
        {
            Assert.Equal(5, lane.Length);
            Assert.Contains(lane, visits);
        });

        const Opcode unsignedLessThan = (Opcode)176;
        var wraps = visits.Where(i => Is(i, unsignedLessThan)).ToArray();
        Assert.Equal(2, wraps.Length);
        foreach (var wrap in wraps)
        {
            var sum = Assert.Single(visits, i => Is(i, Opcode.IAdd) && i[2] == wrap[3]);
            Assert.Equal(uintType, sum[1]);
            Assert.Equal(sum[3], wrap[4]);
            var branch = Assert.Single(visits, i => Is(i, Opcode.BranchConditional) && i[1] == wrap[2]);
            var carry = Assert.Single(visits, i => Is(i, Opcode.Phi) && i.Length == 7 && i[1] == uintType
                && (i[4] == branch[2] && i[6] == branch[3] || i[4] == branch[3] && i[6] == branch[2]));
            bool firstIsTrue = carry[4] == branch[2];
            Assert.Equal(1u, constants[carry[firstIsTrue ? 3 : 5]]);
            Assert.Equal(0u, constants[carry[firstIsTrue ? 5 : 3]]);
            Assert.Contains(visits, i => Is(i, Opcode.IAdd) && i[1] == uintType && i[4] == carry[2]);
        }

        SpirvLoop AccessLoop(uint addressId)
        {
            uint counter = Assert.Single(addresses, a => a[2] == addressId)[4];
            return Assert.Single(loops, loop => loop.Bound == 6 && loop.Counter == counter);
        }
    }

    static void VerifyOrigin(uint[][] body, uint uintType, List<uint[]> code)
    {
        Assert.DoesNotContain(body, i => Is(i, Opcode.VectorExtractDynamic) || Is(i, Opcode.VectorInsertDynamic));
        uint originType = Assert.Single(code, i => Is(i, Opcode.TypeVector) && i[2] == uintType && i[3] == 2)[1];
        var inserts = body.Where(i => Is(i, Opcode.CompositeInsert) && i[1] == originType).ToArray();
        Assert.Equal(new uint[] { 0, 1 }, inserts.Select(i => i[5]).Order());
        var loads = inserts.Select(insert => Assert.Single(body, i => Is(i, Opcode.Load) && i[2] == insert[4])).ToArray();
        uint destination = Assert.Single(loads.Select(load => load[3]).Distinct());
        Assert.DoesNotContain(body, i => (Is(i, Opcode.AccessChain) || Is(i, Opcode.InBoundsAccessChain)) && i[3] == destination);
        Assert.All(inserts, insert =>
            Assert.Single(body, i => Is(i, Opcode.Store) && i[1] == destination && i[2] == insert[2]));
    }

    static Dictionary<uint, List<uint[]>> IndexBlocks(List<uint[]> code)
    {
        var blocks = new Dictionary<uint, List<uint[]>>();
        List<uint[]>? current = null;
        foreach (var instruction in code)
        {
            if (Is(instruction, Opcode.Label)) blocks.Add(instruction[1], current = []);
            else if (Is(instruction, Opcode.FunctionEnd)) current = null;
            current?.Add(instruction);
        }
        return blocks;
    }

    static HashSet<uint> LoopBlocks(Dictionary<uint, uint[]> successors, SpirvLoop loop)
    {
        var visited = new HashSet<uint>();
        var pending = new Stack<uint>();
        pending.Push(loop.Header);
        while (pending.TryPop(out uint id))
        {
            if (id == loop.Merge || !visited.Add(id)) continue;
            foreach (uint target in successors[id]) pending.Push(target);
        }
        return visited;
    }

    static uint[] Successors(List<uint[]> code, uint[] terminator) => (Opcode)Op(terminator) switch
    {
        Opcode.Branch => [terminator[1]],
        Opcode.BranchConditional => [terminator[2], terminator[3]],
        Opcode.Switch when terminator.Length == 3 => [terminator[2]],
        Opcode.Switch => SwitchSuccessors(code, terminator),
        Opcode.Return or Opcode.ReturnValue or Opcode.Kill or Opcode.TerminateInvocation or Opcode.Unreachable => [],
        _ => throw new NotSupportedException($"Unsupported SPIR-V block terminator {(Opcode)Op(terminator)}.")
    };

    static uint[] SwitchSuccessors(List<uint[]> code, uint[] terminator)
    {
        var widths = code.Where(i => Is(i, Opcode.TypeInt)).ToDictionary(i => i[1], i => i[2]);
        uint type = Assert.Single(code, i => i.Length >= 3 && DefinesValue(i) && i[2] == terminator[1] && widths.ContainsKey(i[1]))[1];
        int targetStride = 1 + (int)((widths[type] + 31) / 32);
        Assert.Equal(0, (terminator.Length - 3) % targetStride);
        return [terminator[2], .. terminator.Where((_, index) => index > 2 && (index - 2) % targetStride == 0)];
    }

    // Only value instructions hold a result type and result id in words 1 and 2. Type declarations,
    // names and decorations hold other operands there, such as an integer width equal to some id.
    static bool DefinesValue(uint[] instruction) => Op(instruction) is not
        ((>= (uint)Opcode.TypeVoid and <= TypeForwardPointer) or Name or (uint)Opcode.MemberName
            or (uint)Opcode.Decorate or (uint)Opcode.MemberDecorate);

    const uint Name = 5, TypeForwardPointer = 39;

    static uint Op(uint[] instruction) => instruction[0] & 65535u;
    static bool Is(uint[] instruction, Opcode opcode) => Op(instruction) == (uint)opcode;

    static List<uint[]> Read(ReadOnlySpan<byte> module)
    {
        uint[] words = MemoryMarshal.Cast<byte, uint>(module).ToArray();
        var code = new List<uint[]>();
        for (int i = 5; i < words.Length;)
        {
            int size = checked((int)(words[i] >> 16));
            Assert.InRange(size, 1, words.Length - i);
            code.Add(words[i..(i + size)]);
            i += size;
        }
        return code;
    }

    internal static void Verify(byte[] module)
    {
        var code = Read(module);
        var constants = code.Where(i => Op(i) == 43 && i.Length == 4).ToDictionary(i => i[2], i => i[3]);
        uint uintType = Assert.Single(code, i => Op(i) == 21 && i[2] == 32 && i[3] == 0)[1];
        uint recordType = Assert.Single(code, i => Op(i) == 23 && i[2] == uintType && i[3] == 4)[1];
        uint[][] arrays = code.Where(i => Op(i) == 28).ToArray();
        Assert.DoesNotContain(arrays, i => constants[i[3]] == 18);
        uint bankType = Assert.Single(arrays, i => constants[i[3]] == 6 && i[2] == recordType)[1];
        Assert.Single(arrays, i => constants[i[3]] == 6);
        uint bankPointer = Assert.Single(code, i => Op(i) == 32 && i[2] == 7 && i[3] == bankType)[1];
        uint bank = Assert.Single(code, i => Op(i) == 59 && i[1] == bankPointer)[2];
        // The bank is never loaded, stored, copied, selected or passed whole. Only two element addresses exist.
        uint[][] uses = code.Where(i => Op(i) != 59 && i.Skip(1).Contains(bank)).ToArray();
        Assert.Equal(2, uses.Length);
        Assert.All(uses, i => { Assert.Equal(65u, Op(i)); Assert.Equal(5, i.Length); Assert.Equal(bank, i[3]); });
        uint[] write = Assert.Single(code, i => Op(i) == 62 && uses.Any(a => a[2] == i[1]));
        uint[] read = Assert.Single(code, i => Op(i) == 61 && uses.Any(a => a[2] == i[3]));
        Assert.Equal(recordType, read[1]);
        Assert.Contains(code, i => Op(i) == 80 && i[1] == recordType && i[2] == write[2]);
        Assert.Equal(uses[0][2], write[1]);
        Assert.Equal(uses[1][2], read[3]);
        Assert.All(uses, address => Assert.Contains(code, i => Op(i) == 177 && i[3] == address[4]
            && constants.GetValueOrDefault(i[4]) == 6));
        uint[][] extracts = code.Where(i => Op(i) == 81 && i[3] == read[2]).ToArray();
        Assert.Equal(new uint[] { 0, 1, 2, 3 }, extracts.Select(i => i[4]).Order().ToArray());
        Assert.All(extracts, i => Assert.Equal(5, i.Length));
        Assert.DoesNotContain(code, i => Op(i) == 77 && i[3] == read[2]); // No dynamic record component.
        // Trace the two scalar normalized additions into unsigned overflow tests and scalar counters.
        // Stop at this cache contribution loop's merge, before later unsigned loop comparisons.
        uint[] visitBound = Assert.Single(code, i => Op(i) == 177 && i[3] == uses[1][4]
            && constants.GetValueOrDefault(i[4]) == 6);
        uint[] visitLoop = code.Skip(code.IndexOf(visitBound)).First(i => Op(i) == 246);
        int readAt = code.IndexOf(read);
        int visitEnd = code.FindIndex(readAt, i => Op(i) == 248 && i[1] == visitLoop[1]);
        Assert.True(code.IndexOf(visitLoop) < readAt && visitEnd > readAt);
        uint[][] wraps = code.Skip(readAt).Take(visitEnd - readAt).Where(i => Op(i) == 176).ToArray();
        Assert.Equal(2, wraps.Length);
        foreach (uint[] wrap in wraps)
        {
            uint[] addition = Assert.Single(code, i => Op(i) == 128 && i[2] == wrap[3]);
            Assert.Equal(uintType, addition[1]);
            Assert.Equal(addition[3], wrap[4]);
            uint[] bit = Assert.Single(code, i => Op(i) == 169 && i[3] == wrap[2]);
            Assert.Equal(1u, constants[bit[4]]);
            Assert.Equal(0u, constants[bit[5]]);
            Assert.Contains(code, i => Op(i) == 128 && i[1] == uintType && i[4] == bit[2]);
        }
    }
}
