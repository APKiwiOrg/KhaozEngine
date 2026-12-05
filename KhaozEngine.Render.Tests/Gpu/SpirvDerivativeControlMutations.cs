using System;
using System.Buffers.Binary;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvDerivativeControlMutations
{
    const int BoundOffset = 12;

    internal static GpuShaderProgram SampleAfterReconvergence(GpuShaderProgram carrier)
    {
        var flow = new SpirvFixtureFlow(carrier);
        var selection = flow.VaryingSelection(flow.Entry);
        var sample = flow.One(flow.Entry, Op.ImageSampleImplicitLod);
        flow.RequireAfter(flow.Entry, selection.Merge, sample.Block);
        var coordinate = flow.RequireXComponent(selection.Left);
        Assert.Equal(sample.Words[4], coordinate.Words[3]);
        flow.RequireFragmentUv(sample.Words[4]);
        flow.RequireFloat(selection.Right, 0.5f);

        var earlyExit = flow.Terminator(flow.Entry, selection.TrueArm);
        Assert.Equal(Op.Branch, earlyExit.Op);
        uint outerMerge = earlyExit.Words[1];
        var color = Assert.Single(flow.InBlock(flow.Entry, outerMerge), instruction => instruction.Op == Op.Phi);
        Assert.Equal(7, color.Words.Length);
        int early = color.Words[4] == selection.TrueArm ? 3 : 5;
        int live = early == 3 ? 5 : 3;
        Assert.Equal(selection.TrueArm, color.Words[early + 1]);
        flow.RequireFloat(color.Words[early], 0);
        flow.RequireAfter(flow.Entry, sample.Block, color.Words[live + 1]);
        var fallthrough = flow.Terminator(flow.Entry, color.Words[live + 1]);
        Assert.Equal(Op.Branch, fallthrough.Op);
        Assert.Equal(outerMerge, fallthrough.Words[1]);

        // Redirect the break to the inner merge and remove its obsolete incoming edge at the outer merge.
        var result = Rewrite(carrier, Bound(carrier),
            Replace(earlyExit, [Word(Op.Branch, 2), selection.Merge]),
            Replace(color, [Word(Op.CopyObject, 4), color.Words[1], color.Words[2], color.Words[live]]));
        var graded = new SpirvFixtureFlow(result);
        var branch = graded.VaryingSelection(flow.Entry);
        var gradedSample = graded.One(flow.Entry, Op.ImageSampleImplicitLod);
        graded.RequireAfter(flow.Entry, branch.TrueArm, branch.Merge);
        graded.RequireAfter(flow.Entry, branch.Merge, gradedSample.Block);
        return result;
    }

    internal static GpuShaderProgram LoopInsteadOfDiscard(GpuShaderProgram carrier, bool callee, bool enter)
    {
        var (flow, function, selection, kill) = RequireDiscardCarrier(carrier, callee);
        uint condition = Bound(carrier);
        uint header = condition + 1, body = condition + 2, next = condition + 3, merge = condition + 4;
        var literal = enter ? Op.ConstantTrue : Op.ConstantFalse;
        var result = Rewrite(carrier, merge + 1,
            Insert(flow.FirstFunction.Offset, [Word(literal, 3), selection.ConditionType, condition]),
            Replace(kill,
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
                Word(Op.Branch, 2), selection.Merge,
            ]));

        var graded = new SpirvFixtureFlow(result);
        var loop = graded.One(function, Op.LoopMerge);
        graded.RequireAfter(function, selection.TrueArm, loop.Block);
        var check = graded.Terminator(function, loop.Block);
        Assert.Equal(Op.BranchConditional, check.Op);
        Assert.Equal(graded.One(0, literal).Words[2], check.Words[1]);
        var emptyBody = Assert.Single(graded.InBlock(function, check.Words[2]), instruction => instruction.Op != Op.Label);
        Assert.Equal(Op.Branch, emptyBody.Op);
        Assert.Equal(loop.Words[2], emptyBody.Words[1]);
        graded.RequireAfter(function, loop.Words[2], loop.Block);
        graded.RequireAfter(function, loop.Words[1], selection.Merge);
        return result;
    }

    internal static GpuShaderProgram ReturnInsteadOfDiscard(GpuShaderProgram carrier, bool early)
    {
        var (flow, function, selection, kill) = RequireDiscardCarrier(carrier, callee: true);
        var finalReturn = flow.One(function, Op.ReturnValue);
        flow.RequireAfter(function, selection.Merge, finalReturn.Block);
        flow.RequireFloat(finalReturn.Words[1], 1);

        uint zero = Bound(carrier);
        var result = early
            ? Rewrite(carrier, zero + 1,
                Insert(flow.FirstFunction.Offset, [Word(Op.Constant, 4), flow.ReturnType(function), zero, 0]),
                Replace(kill, [Word(Op.ReturnValue, 2), zero]))
            : Rewrite(carrier, zero, Replace(kill, [Word(Op.Branch, 2), selection.Merge]));

        var graded = new SpirvFixtureFlow(result);
        if (early)
        {
            var returned = graded.Terminator(function, selection.TrueArm);
            Assert.Equal(Op.ReturnValue, returned.Op);
            graded.RequireFloat(returned.Words[1], 0);
        }
        else
        {
            var returned = graded.One(function, Op.ReturnValue);
            graded.RequireAfter(function, selection.TrueArm, selection.Merge);
            graded.RequireAfter(function, selection.Merge, returned.Block);
        }
        return result;
    }

    private static (SpirvFixtureFlow Flow, uint Function, SpirvFixtureFlow.Selection Selection, SpirvFixtureFlow.Instruction Kill)
        RequireDiscardCarrier(GpuShaderProgram carrier, bool callee)
    {
        var flow = new SpirvFixtureFlow(carrier);
        var derivative = flow.One(flow.Entry, SpirvFixtureFlow.Fwidth);
        flow.RequireFragmentX(derivative.Words[3]);

        uint function = flow.Entry;
        uint x = derivative.Words[3];
        if (callee)
        {
            var call = flow.One(flow.Entry, Op.FunctionCall);
            Assert.Equal(derivative.Block, call.Block);
            Assert.True(call.Offset < derivative.Offset);
            flow.RequireFragmentX(call.Words[4]);
            function = call.Words[3];
            x = flow.One(function, Op.FunctionParameter).Words[2];
        }

        var selection = flow.VaryingSelection(function);
        Assert.Equal(x, selection.Left);
        flow.RequireFloat(selection.Right, 4);
        var kill = flow.One(function, Op.Kill);
        Assert.Equal(selection.TrueArm, kill.Block);
        Assert.Equal(kill, flow.Terminator(function, selection.TrueArm));
        if (!callee)
            flow.RequireAfter(function, selection.Merge, derivative.Block);
        return (flow, function, selection, kill);
    }

    private static GpuShaderProgram Rewrite(GpuShaderProgram carrier, uint nextBound, params Edit[] edits)
    {
        var source = carrier.Fragment.Spirv.Span;
        byte[] bytes = new byte[source.Length + edits.Sum(edit => edit.Words.Length * sizeof(uint) - edit.RemovedBytes)];
        int consumed = 0, written = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Offset))
        {
            var prefix = source[consumed..edit.Offset];
            prefix.CopyTo(bytes.AsSpan(written));
            written += prefix.Length;
            foreach (uint word in edit.Words)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(written), word);
                written += sizeof(uint);
            }
            consumed = edit.Offset + edit.RemovedBytes;
        }
        source[consumed..].CopyTo(bytes.AsSpan(written));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(BoundOffset), nextBound);

        var fragment = new GpuShaderStageCode(carrier.Fragment.EntryPoint, bytes, carrier.Fragment.Msl, carrier.Fragment.Hlsl);
        return new GpuShaderProgram(carrier.Id, carrier.Variant, carrier.VertexPreciseMath, carrier.Vertex, fragment, carrier.Bindings);
    }

    private static uint Bound(GpuShaderProgram carrier) =>
        BinaryPrimitives.ReadUInt32LittleEndian(carrier.Fragment.Spirv.Span[BoundOffset..]);

    private static uint Word(Op opcode, uint count) => (count << 16) | (uint)opcode;
    private static Edit Insert(int offset, uint[] words) => new(offset, 0, words);
    private static Edit Replace(SpirvFixtureFlow.Instruction instruction, uint[] words) =>
        new(instruction.Offset, instruction.Words.Length * sizeof(uint), words);

    private sealed record Edit(int Offset, int RemovedBytes, uint[] Words);
}
