module "khaoz.temporalPrecision";

#ifndef KHAOZ_TEMPORAL_HALF
#define KHAOZ_TEMPORAL_HALF 0
#endif

#if KHAOZ_TEMPORAL_HALF
public typedef half TemporalAccumulationScalar;
public typedef half3 TemporalAccumulationVector;
public typedef half4 TemporalAccumulationColour;
public static const float TemporalRangeLimit = 65504.0;
#else
public typedef float TemporalAccumulationScalar;
public typedef float3 TemporalAccumulationVector;
public typedef float4 TemporalAccumulationColour;
public static const float TemporalRangeLimit = 1.0e30;
#endif

public float temporalHalf(float value)
{
    // Integer rounding keeps fused and split results equal where Vulkan half packing rounds differently.
    uint bits = asuint(value);
    uint rounded = (bits + 0xfffu + ((bits >> 13u) & 1u)) & 0xffffe000u;
    uint small = uint(asint((bits & 0x7fffffffu) - 0x38800000u) >> 31);
    return asfloat(rounded & (~small | 0x80000000u));
}

public float4 temporalPrepared(float3 ycc, float reactiveDifference)
{
    return float4(temporalHalf(ycc.x), temporalHalf(ycc.y), temporalHalf(ycc.z), temporalHalf(reactiveDifference));
}
