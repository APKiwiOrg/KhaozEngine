import khaoz.coverageCarryArithmetic;

[[vk::binding(0, 0)]] ByteAddressBuffer InputBuf;
[[vk::binding(1, 0)]] RWByteAddressBuffer ResultBuf;

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID) {
    uint i = threadId.x;
    if (i >= InputBuf.Load((0) * 4u)) return;
    uint s = 1u + i * 25u, d = i * 37u;
    float3 a = float3(asfloat(InputBuf.Load((s) * 4u)), asfloat(InputBuf.Load((s+1u) * 4u)), asfloat(InputBuf.Load((s+2u) * 4u)));
    float3 b = float3(asfloat(InputBuf.Load((s+3u) * 4u)), asfloat(InputBuf.Load((s+4u) * 4u)), asfloat(InputBuf.Load((s+5u) * 4u)));
    float4x4 m = float4x4(
        asfloat(InputBuf.Load((s+6u) * 4u)), asfloat(InputBuf.Load((s+7u) * 4u)), asfloat(InputBuf.Load((s+8u) * 4u)), asfloat(InputBuf.Load((s+9u) * 4u)),
        asfloat(InputBuf.Load((s+10u) * 4u)), asfloat(InputBuf.Load((s+11u) * 4u)), asfloat(InputBuf.Load((s+12u) * 4u)), asfloat(InputBuf.Load((s+13u) * 4u)),
        asfloat(InputBuf.Load((s+14u) * 4u)), asfloat(InputBuf.Load((s+15u) * 4u)), asfloat(InputBuf.Load((s+16u) * 4u)), asfloat(InputBuf.Load((s+17u) * 4u)),
        asfloat(InputBuf.Load((s+18u) * 4u)), asfloat(InputBuf.Load((s+19u) * 4u)), asfloat(InputBuf.Load((s+20u) * 4u)), asfloat(InputBuf.Load((s+21u) * 4u)));
    float lo = asfloat(InputBuf.Load((s+22u) * 4u)), hi = asfloat(InputBuf.Load((s+23u) * 4u));
    float c = asfloat(InputBuf.Load((s+24u) * 4u));
    ResultBuf.Store((d) * 4u, asuint(covF(a.x)));
    ResultBuf.Store((d+1u) * 4u, asuint(covRead(InputBuf.Load((s) * 4u))));
    uint stored;
    covStore(stored, a.x);
    ResultBuf.Store((d+2u) * 4u, stored);
    ResultBuf.Store((d+3u) * 4u, asuint(covAdd(a.x, b.x)));
    ResultBuf.Store((d+4u) * 4u, asuint(covSub(a.x, b.x)));
    ResultBuf.Store((d+5u) * 4u, asuint(covMul(a.x, b.x)));
    ResultBuf.Store((d+6u) * 4u, asuint(covAbs(a.x)));
    ResultBuf.Store((d+7u) * 4u, asuint(covNeg(a.x)));
    ResultBuf.Store((d+8u) * 4u, asuint(covMin(a.x, b.x)));
    ResultBuf.Store((d+9u) * 4u, asuint(covMax(a.x, b.x)));
    ResultBuf.Store((d+10u) * 4u, asuint(covClamp(a.x, lo, hi)));
    ResultBuf.Store((d+11u) * 4u, uint(covFinite(a.x)));
    ResultBuf.Store((d+12u) * 4u, uint(covLess(a.x, b.x)));
    ResultBuf.Store((d+13u) * 4u, uint(covLessOrEqual(a.x, b.x)));
    ResultBuf.Store((d+14u) * 4u, uint(covGreater(a.x, b.x)));
    ResultBuf.Store((d+15u) * 4u, uint(covGreaterOrEqual(a.x, b.x)));
    ResultBuf.Store((d+16u) * 4u, uint(covEqual(a.x, b.x)));
    ResultBuf.Store((d+17u) * 4u, uint(covNotEqual(a.x, b.x)));
    ResultBuf.Store((d+18u) * 4u, asuint(covAdd(covMul(a.x, b.x), c)));
    ResultBuf.Store((d+19u) * 4u, asuint(covDot3(a, b)));
    ResultBuf.Store((d+20u) * 4u, asuint(covDot2(a.xy, b.xy)));
    float3 cross = covCross(a, b), sub = covSub3(a, b), point = covPoint(a, m), linear = covLinear(a, m);
    ResultBuf.Store((d+21u) * 4u, asuint(cross.x));
    ResultBuf.Store((d+22u) * 4u, asuint(cross.y));
    ResultBuf.Store((d+23u) * 4u, asuint(cross.z));
    ResultBuf.Store((d+24u) * 4u, asuint(sub.x));
    ResultBuf.Store((d+25u) * 4u, asuint(sub.y));
    ResultBuf.Store((d+26u) * 4u, asuint(sub.z));
    ResultBuf.Store((d+27u) * 4u, asuint(point.x));
    ResultBuf.Store((d+28u) * 4u, asuint(point.y));
    ResultBuf.Store((d+29u) * 4u, asuint(point.z));
    ResultBuf.Store((d+30u) * 4u, asuint(linear.x));
    ResultBuf.Store((d+31u) * 4u, asuint(linear.y));
    ResultBuf.Store((d+32u) * 4u, asuint(linear.z));
    ResultBuf.Store((d+33u) * 4u, uint(covEqual3(a, b)));
    ResultBuf.Store((d+34u) * 4u, uint(covFinite3(a)));
    ResultBuf.Store((d+35u) * 4u, covLess(a.x, b.x) ? InputBuf.Load((s) * 4u) : InputBuf.Load((s+3u) * 4u));
    covStore(stored, a.x);
    ResultBuf.Store((d+36u) * 4u, stored);
}
