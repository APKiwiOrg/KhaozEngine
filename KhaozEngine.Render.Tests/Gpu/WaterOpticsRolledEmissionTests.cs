using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using SpirvLoop = KhaozEngine.Tests.Gpu.WaterOpticsStreamedEmissionContract.SpirvLoop;

namespace KhaozEngine.Tests.Gpu;

public sealed class WaterOpticsRolledEmissionTests
{
    [Theory]
    [InlineData("water.triangle")]
    [InlineData("water.clipmap-triangle")]
    public void BundledTriangleKeepsTheIntegerOpticsLoopsRolled(string id)
    {
        var program = GpuShaderBundle.FromAssembly(ShippedShaderBundles.For("KhaozEngine.Render3D")).Get(id);
        uint[] expectedBounds = [2, 3, 4, 6, 6, 6, 18, 23, 27, 32];
        var loops = SpirvRetainedLoops(program.Fragment.Spirv.Span, id);
        Assert.Equal(expectedBounds, loops.Select(loop => loop.Bound).Order());
        WaterOpticsStreamedEmissionContract.VerifyBundled(program.Fragment.Spirv.Span, loops);
        string hlsl = program.Fragment.Hlsl;
        Loop[] retained = HlslLoops(hlsl).Where(loop => loop.Retained).ToArray();
        Assert.Equal(expectedBounds.Select(bound => (int?)bound), retained.Select(loop => loop.Bound).Order());
        AssertBundledOpticsVectorAccess(hlsl);

        Loop interpolation = Assert.Single(retained, loop => loop.Bound == 23);
        Loop quotient = Assert.Single(retained, loop => loop.Bound == 27);
        Assert.Matches(@"\bopticsDiv_\w*\(", hlsl[interpolation.Start..interpolation.End]);
        Assert.Matches(@"\buint\s+opticsDiv_\w*\([^{}]*\)\s*\{[\s\S]*?\[loop\]\s*for\(;;\)\s*\{\s*if\s*\(\w+\s*<\s*27L\)",
            hlsl[..quotient.End]);
        string msl = program.Fragment.Msl;
        AssertBundledOpticsVectorAccess(msl);
        Assert.Matches(@"\buint\s+opticsDiv_\w*\([^{}]*\)\s*\{[\s\S]*?for\(;;\)\s*\{\s*if\s*\(\w+\s*<\s*int\(27\)\)", msl);
        Loop mslInterpolation = Assert.Single(HlslLoops(msl), loop => loop.Bound == 23);
        Assert.Matches(@"\bopticsDiv_\w*\(", msl[mslInterpolation.Start..mslInterpolation.End]);
    }

    static void AssertBundledOpticsVectorAccess(string source)
    {
        string text = Regex.Replace(source, @"\bint\((\d+)\)|(\d+)[LUlu]+\b", "$1$2");
        Assert.DoesNotMatch(@"\buint\s+\w+\s*\[\s*(16|18)\s*\]|\barray\s*<\s*uint\s*,\s*(16|18)\s*>", text);

        Loop[] loops = HlslLoops(text);
        var origin = Assert.Single(loops, loop => loop.Bound == 2 &&
            text[loop.Start..loop.End].Contains("opticsAdd_", StringComparison.Ordinal));
        string body = text[origin.Start..origin.End];
        Assert.DoesNotMatch(@"\b\w+\s*\[\s*(?!\s*[01]\s*\])", body);
        Match writes = Assert.Single(Regex.Matches(body, """
            (?x)if\s*\(\s*(?<axisZero>\w+)\s*\)\s*\{\s*
                (?<origin>localBits_\w+)(?:\[0\]|\.x)\s*=\s*(?<result>\w+)\s*;\s*
            \}\s*else\s*\{\s*\k<origin>(?:\[1\]|\.y)\s*=\s*\k<result>\s*;\s*\}
            """));
        string axis = Assert.Single(Regex.Matches(body, @"\bif\s*\(\s*(\w+)\s*<\s*2\s*\)")).Groups[1].Value;
        Assert.Matches($@"\bbool\s+{Regex.Escape(writes.Groups["axisZero"].Value)}\s*=\s*{Regex.Escape(axis)}\s*==\s*0;", body);
        Assert.Matches(@"\bwaterRelative_\w+\.x\b[\s\S]*\bwaterRelative_\w+\.z\b", body);
        Assert.Matches(@"\brectangle_\w+\.x\b[\s\S]*\brectangle_\w+\.y\b", body);

        Match bank = Assert.Single(Regex.Matches(text,
            @"\b(?:uint4\s+(?<name>\w+)\s*\[6\]|array\s*<\s*uint4\s*,\s*6\s*>\s+(?<name>\w+))\s*;"));
        string productBank = Regex.Escape(bank.Groups["name"].Value);
        var scan = Assert.Single(loops, loop => loop.Bound == 18);
        Match store = Assert.Single(Regex.Matches(text, $@"\b{productBank}\s*\[\w+\]\s*=\s*uint4\("));
        Assert.Single(loops, loop => loop.Bound == 6 && loop.Start <= store.Index &&
            store.Index + store.Length <= loop.End && loop.End <= scan.Start);

        var contribution = Assert.Single(loops, loop => loop.Bound == 6 && loop.Start > scan.Start && loop.End < scan.End);
        string visits = text[contribution.Start..contribution.End];
        Match record = Assert.Single(Regex.Matches(visits,
            $@"\buint4\s+(?<name>\w+)\s*=\s*{productBank}\[(?<term>\w+)\];"));
        string term = Regex.Escape(record.Groups["term"].Value);
        Assert.Single(Regex.Matches(visits, $@"\buint\s+\w+\s*=\s*{productBank}\[{term}\]\.w\s*;"));
        string product = Regex.Escape(record.Groups["name"].Value);
        Assert.Equal(new[] { "x", "y", "z" }, Regex.Matches(visits, $@"=\s*{product}\.([xyz])\s*;")
            .Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.Equal(4, Regex.Matches(visits, $@"\b{product}\b").Count);
        Assert.Equal(4, Regex.Matches(text, $@"\b{productBank}\b").Count);
    }

    static SpirvLoop[] SpirvRetainedLoops(ReadOnlySpan<byte> code, string label)
    {
        const uint DontUnroll = 2;
        const SpirvOpcode unsignedLessThan = (SpirvOpcode)176;
        var constants = new Dictionary<uint, uint>();
        var comparisons = new Dictionary<uint, (uint Counter, uint Bound)>();
        var branches = new Dictionary<uint, uint>();
        var conditions = new Dictionary<uint, (uint Test, uint Exit)>();
        var loops = new Dictionary<uint, uint>();
        uint block = 0;
        int entries = 0;
        var instructions = new SpirvLocalSize.Instructions(code, label);
        while (instructions.MoveNext())
        {
            var words = instructions.Current;
            switch ((SpirvOpcode)instructions.Opcode)
            {
                case SpirvOpcode.Function:
                    entries++;
                    break;
                case SpirvOpcode.FunctionCall:
                    Assert.Fail("The triangle SPIR-V must inline its optics calls.");
                    break;
                case SpirvOpcode.Constant when words.Length == 4:
                    constants.Add(words[2], words[3]);
                    break;
                case unsignedLessThan or SpirvOpcode.SLessThan:
                    comparisons.Add(words[2], (words[3], words[4]));
                    break;
                case SpirvOpcode.Label:
                    block = words[1];
                    break;
                case SpirvOpcode.LoopMerge when words[3] == DontUnroll:
                    loops.Add(block, words[1]);
                    break;
                case SpirvOpcode.Branch:
                    branches.Add(block, words[1]);
                    break;
                case SpirvOpcode.Switch when words.Length == 3:
                    branches.Add(block, words[2]);
                    break;
                case SpirvOpcode.BranchConditional:
                    conditions.Add(block, (words[1], words[3]));
                    break;
            }
        }
        Assert.Equal(1, entries);
        return loops.Select(loop =>
        {
            var guard = conditions[FollowBranches(loop.Key)];
            Assert.Equal(loop.Value, FollowBranches(guard.Exit, loop.Value));
            var (counter, bound) = comparisons[guard.Test];
            return new SpirvLoop(constants[bound], loop.Key, loop.Value, counter);
        }).ToArray();

        uint FollowBranches(uint blockId, uint stop = 0)
        {
            var visited = new HashSet<uint>();
            while (blockId != stop && branches.TryGetValue(blockId, out var next))
            {
                Assert.True(visited.Add(blockId));
                blockId = next;
            }
            return blockId;
        }
    }

    static Loop[] HlslLoops(string hlsl)
    {
        var loops = new List<Loop>();
        foreach (Match match in Regex.Matches(hlsl, @"(?:(\[loop\])\s*)?for\s*\(([^)]*)\)\s*\{"))
        {
            int depth = 1, end = match.Index + match.Length;
            while (depth > 0 && end < hlsl.Length)
            {
                if (hlsl[end] == '{') depth++;
                if (hlsl[end] == '}') depth--;
                end++;
            }
            Assert.Equal(0, depth);
            Match bound = Regex.Match(match.Groups[2].Value, @"<\s*(\d+)(?:u)?\s*;");
            // Early-exit loops are emitted as for (;;) with their bound as the first body condition.
            if (!bound.Success)
                bound = Regex.Match(hlsl[(match.Index + match.Length)..end], @"^\s*if\s*\(\w+\s*<\s*(\d+)[LUlu]*\)");
            loops.Add(new(match.Index, end, match.Groups[2].Value, match.Groups[1].Success,
                bound.Success ? int.Parse(bound.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null));
        }
        return loops.ToArray();
    }

    static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    sealed record Loop(int Start, int End, string Header, bool Retained, int? Bound);
}
