struct FftParams
{
    uint N;
    uint Mh;
    uint Stride;
    uint LineStride;
    float Sign;
    float Scale;
};

[[vk::binding(0, 0)]] ConstantBuffer<FftParams> Params;
[[vk::binding(1, 0)]] RWByteAddressBuffer SrcBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer DstBuf;

float2 complexMultiply(float2 a, float2 b)
{
    return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);
}

[shader("compute")]
[numthreads(64, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint halfN = Params.N >> 1u;
    uint line = threadId.x / halfN;
    uint butterfly = threadId.x - line * halfN;
    if (line >= Params.N)
        return;

    uint block = butterfly / Params.Mh;
    uint j = butterfly - block * Params.Mh;
    uint lineStart = line * Params.LineStride;
    float2 a = asfloat(SrcBuf.Load2((lineStart + butterfly * Params.Stride) * 8u));
    float2 b = asfloat(SrcBuf.Load2((lineStart + (butterfly + halfN) * Params.Stride) * 8u));

    float angle = Params.Sign * 6.283185307179586 * float(j) / float(2u * Params.Mh);
    float2 twiddled = complexMultiply(float2(cos(angle), sin(angle)), b);

    uint lo = block * 2u * Params.Mh + j;
    DstBuf.Store2((lineStart + lo * Params.Stride) * 8u, asuint((a + twiddled) * Params.Scale));
    DstBuf.Store2((lineStart + (lo + Params.Mh) * Params.Stride) * 8u, asuint((a - twiddled) * Params.Scale));
}
