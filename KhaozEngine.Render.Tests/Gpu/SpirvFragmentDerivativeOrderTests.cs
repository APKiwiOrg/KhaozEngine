using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;
using Xunit.Sdk;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

public sealed class SpirvFragmentDerivativeOrderTests
{
    const string Control = "landing12Readers.derivative-control-";
    const string Negative = "landing12Readers.derivative-negative-";
    const Op Fwidth = (Op)209;
    const Op ImageDrefGather = (Op)97;
    const Op ImageQueryLod = (Op)105;

    static readonly Lazy<GpuShaderBundle> Bundle = new(() =>
        GpuShaderBundle.FromAssembly(typeof(SpirvFragmentDerivativeOrderTests).Assembly));

    [Fact]
    public void ImplicitLodAfterAPixelDependentBranchToTheSharedReturnIsRejected()
    {
        const uint lod = 2;
        var explicitSample = Bundle.Value.Get(Control + "exit", "explicit");
        Assert.Equal(lod, Instruction(explicitSample, Op.ImageSampleExplicitLod)[5]);
        Passes(explicitSample, Op.Switch, Op.BranchConditional, Op.ImageSampleExplicitLod);
        var implicitSample = Bundle.Value.Get(Negative + "exit", "implicit");
        Passes(SpirvDerivativeControlMutations.SampleAfterReconvergence(implicitSample),
            Op.LoopMerge, Op.BranchConditional, Op.ImageSampleImplicitLod, Op.BranchConditional);
        Rejects(implicitSample, Op.Switch, Op.BranchConditional, Op.ImageSampleImplicitLod);
    }

    [Theory]
    [InlineData("gather", "implicit", "offset", "shadow", false)]
    [InlineData("gather-callee", "implicit-callee", "offset-callee", "shadow-callee", true)]
    public void PlainGatherCanFollowAPixelDependentExit(
        string plain, string implicitSample, string offset, string shadow, bool callee)
    {
        var gather = Bundle.Value.Get(Control + "exit", plain);
        var sample = Bundle.Value.Get(Negative + "exit", implicitSample);
        var offsetGather = Bundle.Value.Get(Negative + "exit", offset);
        var shadowGather = Bundle.Value.Get(Negative + "exit", shadow);
        const uint constantOffset = 8;
        Assert.Equal(6, Instruction(gather, Op.ImageGather).Length);
        Assert.Equal(constantOffset, Instruction(offsetGather, Op.ImageGather)[6]);
        foreach (var program in new[] { gather, sample, offsetGather, shadowGather })
            if (callee)
                RequireOrder(program, Op.BranchConditional, Op.FunctionCall);
        Passes(gather, Op.BranchConditional, Op.ImageGather);
        Rejects(sample, Op.BranchConditional, Op.ImageSampleImplicitLod);
        Rejects(offsetGather, Op.BranchConditional, Op.ImageGather);
        Rejects(shadowGather, Op.BranchConditional, ImageDrefGather);
    }

    [Fact]
    public void AHelperInheritsTheEntryDiscardAtTheCallSite()
    {
        var before = Bundle.Value.Get(Control + "kill", "before");
        var after = Bundle.Value.Get(Negative + "kill");
        RequireOrder(before, Op.FunctionCall, Op.Kill);
        RequireOrder(after, Op.Kill, Op.FunctionCall);
        Passes(before, Fwidth);
        Rejects(after, Fwidth);
    }

    [Fact]
    public void SwitchFallthroughRemainsDivergentUntilTheDeclaredMerge()
    {
        var afterMerge = Bundle.Value.Get(Control + "switch", "fallthrough");
        var inside = Bundle.Value.Get(Negative + "switch", "fallthrough");
        RequireSwitchDerivative(afterMerge, afterMerge: true);
        RequireSwitchDerivative(inside, afterMerge: false);
        Passes(afterMerge, Op.Switch, Fwidth);
        Rejects(inside, Op.Switch, Fwidth);
    }

    [Theory]
    [InlineData("inline", false)]
    [InlineData("callee", true)]
    public void AConstantInfiniteLoopCanPreventLanesFromReachingTheDerivative(string variant, bool callee)
    {
        var carrier = Bundle.Value.Get(Negative + "loop", variant);
        var positive = SpirvDerivativeControlMutations.LoopInsteadOfDiscard(carrier, callee, enter: false);
        var negative = SpirvDerivativeControlMutations.LoopInsteadOfDiscard(carrier, callee, enter: true);
        Passes(positive, Fwidth);
        Rejects(negative, Fwidth);
    }

    [Fact]
    public void AnIntegerExtInstSelectorCanBranchAfterTheDerivative()
    {
        const uint findILsb = 73;
        var program = Bundle.Value.Get(Control + "switch", "ext-inst");
        uint[] extended = Instruction(program, Op.ExtInst);
        Assert.Equal(findILsb, extended[4]);
        Assert.Equal(extended[2], Instruction(program, Op.Switch)[1]);
        Passes(program, Fwidth, Op.ExtInst, Op.Switch);
    }

    [Fact]
    public void AnImplicitLodQueryAfterAVaryingDiscardIsRejected()
    {
        Passes(Bundle.Value.Get(Control + "query", "before"), ImageQueryLod, Op.Kill);
        Rejects(Bundle.Value.Get(Negative + "query"), Op.Kill, ImageQueryLod);
    }

    [Fact]
    public void ACallerNeedsASingleReconvergedReturnFromItsHelper()
    {
        var carrier = Bundle.Value.Get(Negative + "return");
        Passes(SpirvDerivativeControlMutations.ReturnInsteadOfDiscard(carrier, early: false), Fwidth);
        Rejects(SpirvDerivativeControlMutations.ReturnInsteadOfDiscard(carrier, early: true), Fwidth);
    }

    [Fact]
    public void ADiscardOnTheContinuingArmIsNotAnEarlyReturnCarrier()
    {
        var carrier = Bundle.Value.Get(Negative + "return");
        byte[] bytes = carrier.Fragment.Spirv.ToArray();
        var reader = new SpirvLocalSize.Instructions(bytes, carrier.Id);
        int branch = 20;
        while (reader.MoveNext() && reader.Opcode != (uint)Op.BranchConditional)
            branch += reader.Current.Length * sizeof(uint);
        Assert.InRange(branch, 20, bytes.Length - 4 * sizeof(uint));
        uint trueTarget = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(branch + 8));
        uint falseTarget = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(branch + 12));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(branch + 8), falseTarget);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(branch + 12), trueTarget);

        var fragment = new GpuShaderStageCode(carrier.Fragment.EntryPoint, bytes, carrier.Fragment.Msl, carrier.Fragment.Hlsl);
        var moved = new GpuShaderProgram(carrier.Id, carrier.Variant, carrier.VertexPreciseMath, carrier.Vertex, fragment, carrier.Bindings);
        Assert.ThrowsAny<XunitException>(() => SpirvDerivativeControlMutations.ReturnInsteadOfDiscard(moved, early: true));
    }

    [Fact]
    public void SwitchValuesSharingOneCaseStillSplitBeforeTheMerge()
    {
        var constantCase = Bundle.Value.Get(Control + "switch", "shared-case");
        RequireSwitchDerivative(constantCase, afterMerge: false, sharedCase: true);
        Passes(constantCase, Op.Switch, Fwidth);
        var sharedCase = Bundle.Value.Get(Negative + "switch", "shared-case");
        RequireSwitchDerivative(sharedCase, afterMerge: false, sharedCase: true);
        Rejects(sharedCase, Op.Switch, Fwidth);
    }

    [Fact]
    public void AFootprintAfterDiscardNeedsExplicitLodOrGrad()
    {
        var explicitLod = Footprint("explicit");
        var implicitLod = Footprint("implicit");
        const uint lod = 2;
        Assert.Equal(lod, Instruction(explicitLod, Op.ImageSampleFootprintNV)[7]);
        Assert.Equal(7, Instruction(implicitLod, Op.ImageSampleFootprintNV).Length);
        Passes(explicitLod, Op.Kill, Op.ImageSampleFootprintNV);
        Rejects(implicitLod, Op.Kill, Op.ImageSampleFootprintNV);
    }

    [Fact]
    public void ImplicitSamplingRequiresADrawUniformBranch()
    {
        Passes(Bundle.Value.Get(Control + "branch"), Op.BranchConditional, Op.ImageSampleImplicitLod);
        Rejects(Bundle.Value.Get(Negative + "branch", "varying"), Op.BranchConditional, Op.ImageSampleImplicitLod);
    }

    [Fact]
    public void DerivativesInACountedLoopRequireADrawUniformExit()
    {
        Passes(Bundle.Value.Get(Control + "counted"), Op.LoopMerge, Op.BranchConditional, Fwidth);
        Rejects(Bundle.Value.Get(Negative + "counted", "varying"), Op.LoopMerge, Op.BranchConditional, Fwidth);
    }

    [Fact]
    public void ALocalExitReconvergesAtTheEnclosingSwitchMerge()
    {
        var afterMerge = Bundle.Value.Get(Control + "switch", "local-exit");
        var inside = Bundle.Value.Get(Negative + "switch", "local-exit");
        RequireSwitchDerivative(afterMerge, afterMerge: true);
        RequireSwitchDerivative(inside, afterMerge: false);
        Passes(afterMerge, Op.Switch, Op.BranchConditional, Fwidth);
        Rejects(inside, Op.Switch, Op.BranchConditional, Fwidth);
    }

    static GpuShaderProgram Footprint(string lod)
    {
        // Metal cannot compile the NV footprint opcode.
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "spirv-footprint", lod + ".spv"));
        var fragment = new GpuShaderStageCode("main", bytes, "", "");
        return new GpuShaderProgram("footprint-" + lod, "", false, fragment, fragment, []);
    }

    static void Passes(GpuShaderProgram program, params Op[] order)
    {
        RequireOrder(program, order);
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(program);
    }

    static void Rejects(GpuShaderProgram program, params Op[] order)
    {
        RequireOrder(program, order);
        SpirvFragmentModule.Read(program.Fragment.Spirv.Span, program.Id);
        Assert.Throws<TrueException>(() => SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(program));
    }

    static uint[] Instruction(GpuShaderProgram program, Op opcode)
    {
        var reader = new SpirvLocalSize.Instructions(program.Fragment.Spirv.Span, program.Id);
        var matching = new List<uint[]>();
        while (reader.MoveNext())
            if (reader.Opcode == (uint)opcode)
                matching.Add(reader.Current.ToArray());
        return Assert.Single(matching);
    }

    static void RequireSwitchDerivative(GpuShaderProgram program, bool afterMerge, bool sharedCase = false)
    {
        var reader = new SpirvLocalSize.Instructions(program.Fragment.Spirv.Span, program.Id);
        var unconditional = new Dictionary<uint, uint>();
        uint selection = 0, merge = 0, block = 0, derivative = 0;
        while (reader.MoveNext())
        {
            var words = reader.Current;
            switch ((Op)reader.Opcode)
            {
                case Op.Label: block = words[1]; break;
                case Op.SelectionMerge: selection = words[1]; break;
                case Op.Switch:
                    merge = selection;
                    if (sharedCase)
                    {
                        Assert.Equal(5, words.Length);
                        Assert.Equal(words[2], words[4]);
                    }
                    break;
                case Fwidth: derivative = block; break;
                case Op.Branch: unconditional.Add(block, words[1]); break;
            }
        }
        Assert.NotEqual(0u, merge);
        Assert.NotEqual(0u, derivative);
        var visited = new HashSet<uint>();
        while (merge != derivative && visited.Add(merge) && unconditional.TryGetValue(merge, out uint next))
            merge = next;
        Assert.Equal(afterMerge, derivative == merge);
    }

    static void RequireOrder(GpuShaderProgram program, params Op[] expected)
    {
        var instructions = Instructions(program);
        int cursor = 0;
        foreach (Op op in expected)
        {
            int found = instructions.IndexOf(op, cursor);
            Assert.True(found >= 0, $"{program.Id}/{program.Variant}: expected SPIR-V opcode {op} after instruction {cursor - 1}.");
            cursor = found + 1;
        }
    }

    static List<Op> Instructions(GpuShaderProgram program)
    {
        var instructions = new SpirvLocalSize.Instructions(program.Fragment.Spirv.Span, program.Id);
        var result = new List<Op>();
        while (instructions.MoveNext())
            result.Add((Op)instructions.Opcode);
        return result;
    }
}
