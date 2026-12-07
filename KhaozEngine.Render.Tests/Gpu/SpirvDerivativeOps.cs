using System;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvDerivativeOps
{
    internal static bool IsPureArithmetic(this Op op) => op is
        >= Op.ConvertFToU and <= Op.QuantizeToF16 or Op.SatConvertSToU or Op.SatConvertUToS or Op.Bitcast
        or >= Op.SNegate and <= Op.UMulExtended or >= Op.Any and <= Op.FUnordGreaterThanEqual
        or >= Op.ShiftRightLogical and <= Op.BitCount;

    internal static bool RequiresUniformFlow(Op op, ReadOnlySpan<uint> words, string label)
    {
        switch (op)
        {
            case Op.ImageGather when words.Length == 6:
            case Op.ImageSampleExplicitLod or Op.ImageSampleDrefExplicitLod:
            case Op.ImageSampleProjExplicitLod or Op.ImageSampleProjDrefExplicitLod:
            case Op.ImageSparseSampleExplicitLod or Op.ImageSparseSampleDrefExplicitLod:
            case Op.ImageSparseSampleProjExplicitLod or Op.ImageSparseSampleProjDrefExplicitLod:
            case Op.ImageFetch or Op.ImageSparseFetch or Op.ImageRead or Op.ImageSparseRead or Op.ImageWrite:
            case Op.ImageQuerySize or Op.ImageQuerySizeLod or Op.ImageQueryLevels or Op.ImageQuerySamples:
            case Op.ImageQueryFormat or Op.ImageQueryOrder or Op.ImageSparseTexelsResident:
            case Op.Image or Op.SampledImage or Op.ImageTexelPointer:
                return false;
            case Op.ImageSampleFootprintNV:
                const uint explicitLod = 2, grad = 4;
                return words.Length <= 7 || (words[7] & (explicitLod | grad)) == 0;
            case >= Op.ImageSampleImplicitLod and <= Op.ImageQuerySamples:
            case >= Op.ImageSparseSampleImplicitLod and <= Op.ImageSparseTexelsResident:
            case >= Op.DPdx and <= Op.FwidthCoarse:
                return true;
            case Op.Nop or Op.Line or Op.NoLine or Op.Variable or Op.Load or Op.Store or Op.Undef:
            case Op.AccessChain or Op.InBoundsAccessChain or Op.PtrAccessChain or Op.InBoundsPtrAccessChain:
            case >= Op.VectorExtractDynamic and <= Op.Transpose:
            case Op.Unreachable:
            case var pure when pure.IsPureArithmetic():
                return false;
            default:
                Assert.Fail($"{label}: unsupported SPIR-V instruction Op{op} ({(uint)op}).");
                return false;
        }
    }
}
