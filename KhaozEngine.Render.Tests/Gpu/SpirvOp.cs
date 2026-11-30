namespace KhaozEngine.Tests.Gpu;

internal enum SpirvOp : uint
{
    OpEntryPoint = 15,
    OpTypeBool = 20,
    OpTypeInt = 21,
    OpConstantTrue = 41,
    OpConstantFalse = 42,
    OpConstant = 43,
    OpConstantNull = 46,
    OpFunction = 54,
    OpFunctionEnd = 56,
    OpFunctionCall = 57,
    OpCopyObject = 83,
    OpImageSampleImplicitLod = 87,
    OpImageSampleDrefImplicitLod = 89,
    OpImageSampleProjImplicitLod = 91,
    OpImageSampleProjDrefImplicitLod = 93,
    OpImageQueryLod = 105,
    OpDPdx = 207,
    OpDPdy = 208,
    OpFwidth = 209,
    OpDPdxFine = 210,
    OpDPdyFine = 211,
    OpFwidthFine = 212,
    OpDPdxCoarse = 213,
    OpDPdyCoarse = 214,
    OpFwidthCoarse = 215,
    OpLoopMerge = 246,
    OpSelectionMerge = 247,
    OpLabel = 248,
    OpBranch = 249,
    OpBranchConditional = 250,
    OpSwitch = 251,
    OpKill = 252,
    OpReturn = 253,
    OpReturnValue = 254,
    OpUnreachable = 255,
    OpImageSparseSampleImplicitLod = 305,
    OpImageSparseSampleDrefImplicitLod = 307,
    OpImageSparseSampleProjImplicitLod = 309,
    OpImageSparseSampleProjDrefImplicitLod = 311,
    OpTerminateInvocation = 4416,
    OpDemoteToHelperInvocation = 5380,
}

internal static class SpirvDerivativeOps
{
    internal static bool UsesDerivatives(this SpirvOp opcode) => opcode is
        >= SpirvOp.OpDPdx and <= SpirvOp.OpFwidthCoarse
        or SpirvOp.OpImageSampleImplicitLod or SpirvOp.OpImageSampleDrefImplicitLod
        or SpirvOp.OpImageSampleProjImplicitLod or SpirvOp.OpImageSampleProjDrefImplicitLod
        or SpirvOp.OpImageSparseSampleImplicitLod or SpirvOp.OpImageSparseSampleDrefImplicitLod
        or SpirvOp.OpImageSparseSampleProjImplicitLod or SpirvOp.OpImageSparseSampleProjDrefImplicitLod
        or SpirvOp.OpImageQueryLod;
}
