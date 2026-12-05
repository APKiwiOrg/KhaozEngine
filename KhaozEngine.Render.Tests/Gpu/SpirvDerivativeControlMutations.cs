using System;
using System.Buffers.Binary;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvDerivativeControlMutations
{
    const int HeaderBytes = 20;
    const int BoundOffset = 12;

    internal static GpuShaderProgram InfiniteLoopInsteadOfDiscard(GpuShaderProgram carrier)
    {
        // Slang removes a loop with an empty body, including one with a constant true condition.
        uint condition = Bound(carrier);
        uint header = condition + 1, body = condition + 2, next = condition + 3, merge = condition + 4;
        return ReplaceDiscard(carrier, nextBound: merge + 1,
            [Word(Op.ConstantTrue, 3), TypeId(carrier, Op.TypeBool), condition],
            [
                Word(Op.Branch, 2), header,
                Word(Op.Label, 2), header,
                Word(Op.LoopMerge, 4), merge, next, 0,
                Word(Op.BranchConditional, 4), condition, body, merge,
                Word(Op.Label, 2), body,
                Word(Op.Branch, 2), next,
                Word(Op.Label, 2), next,
                Word(Op.Branch, 2), header,
                Word(Op.Label, 2), merge,
                Word(Op.Unreachable, 1),
            ]);
    }

    internal static GpuShaderProgram EarlyReturnInsteadOfDiscard(GpuShaderProgram carrier)
    {
        // Slang funnels early returns through one return block when emitting SPIR-V.
        uint zero = Bound(carrier);
        return ReplaceDiscard(carrier, nextBound: zero + 1,
            [Word(Op.Constant, 4), TypeId(carrier, Op.TypeFloat), zero, 0],
            [Word(Op.ReturnValue, 2), zero]);
    }

    static GpuShaderProgram ReplaceDiscard(
        GpuShaderProgram carrier, uint nextBound, uint[] constant, uint[] terminator)
    {
        var source = carrier.Fragment.Spirv.Span;
        var reader = new SpirvLocalSize.Instructions(source, carrier.Id);
        int function = -1, kill = -1;
        for (int offset = HeaderBytes; reader.MoveNext(); offset += reader.Current.Length * sizeof(uint))
        {
            if (function < 0 && reader.Opcode == (uint)Op.Function)
                function = offset;
            if (reader.Opcode == (uint)Op.Kill)
            {
                Assert.Equal(-1, kill);
                kill = offset;
            }
        }
        Assert.InRange(function, HeaderBytes, source.Length - sizeof(uint));
        Assert.InRange(kill, function, source.Length - sizeof(uint));

        byte[] bytes = new byte[source.Length + (constant.Length + terminator.Length - 1) * sizeof(uint)];
        source[..function].CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(BoundOffset), nextBound);
        WriteWords(bytes, function, constant);
        int constantsBytes = constant.Length * sizeof(uint);
        source[function..kill].CopyTo(bytes.AsSpan(function + constantsBytes));
        WriteWords(bytes, kill + constantsBytes, terminator);
        source[(kill + sizeof(uint))..].CopyTo(bytes.AsSpan(kill + constantsBytes + terminator.Length * sizeof(uint)));

        var fragment = new GpuShaderStageCode(carrier.Fragment.EntryPoint, bytes, carrier.Fragment.Msl, carrier.Fragment.Hlsl);
        return new GpuShaderProgram(carrier.Id, carrier.Variant, carrier.VertexPreciseMath, carrier.Vertex, fragment, carrier.Bindings);
    }

    static uint TypeId(GpuShaderProgram carrier, Op opcode)
    {
        var reader = new SpirvLocalSize.Instructions(carrier.Fragment.Spirv.Span, carrier.Id);
        while (reader.MoveNext())
            if (reader.Opcode == (uint)opcode)
                return reader.Current[1];
        throw new Xunit.Sdk.XunitException($"{carrier.Id}: missing SPIR-V type opcode {opcode}.");
    }

    static uint Bound(GpuShaderProgram carrier) =>
        BinaryPrimitives.ReadUInt32LittleEndian(carrier.Fragment.Spirv.Span[BoundOffset..]);

    static uint Word(Op opcode, uint count) => (count << 16) | (uint)opcode;

    static void WriteWords(byte[] bytes, int offset, uint[] words)
    {
        foreach (uint word in words)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), word);
            offset += sizeof(uint);
        }
    }
}
