import khaoz.oceanFft;

[[vk::binding(0, 0)]] ConstantBuffer<OceanParams> Params;
[[vk::binding(1, 0)]] RWByteAddressBuffer WorkBuf;
[[vk::binding(2, 0)]] RWByteAddressBuffer FoamBuf;
[[vk::binding(3, 0)]] [[vk::image_format("rgba16f")]] WTexture2DArray<float4> OceanMap;

float emit(uint c, uint cascades, uint px, uint pz, float lambda, float dt, float foamPrev,
           float foamGain, float foamBias, float foamDecay)
{
    float2 f0 = Line[pz];
    float2 f1 = Line[N + pz];
    float2 f2 = Line[2u * N + pz];
    float2 f3 = Line[3u * N + pz];

    // The checkerboard shift moves the centred wave spectrum to the transform's origin.
    float s = (px + pz) % 2u == 0u ? 1.0f : -1.0f;
    float height = f0.x * s;
    float dispX = f0.y * s;
    float dispZ = f1.x * s;
    float slopeX = f1.y * s;
    float slopeZ = f2.x * s;
    float dxdx = f2.y * s;
    float dzdz = f3.x * s;
    float dxdz = f3.y * s;

    float jxx = 1.0f + lambda * dxdx;
    float jzz = 1.0f + lambda * dzdz;
    float jxz = lambda * dxdz;
    float jacobian = jxx * jzz - jxz * jxz;

    float decayed = foamPrev * exp(-max(foamDecay, 0.0f) * dt);
    float inject = max(0.0f, foamBias - jacobian) * max(foamGain, 0.0f);
    float foam = clamp(decayed + inject * dt, 0.0f, 1.0f);

    // One array keeps the displacement and derivative bindings in the same Metal texture slot.
    OceanMap.Store(uint3(px, pz, c), float4(dispX * lambda, height, dispZ * lambda, 1.0f));
    OceanMap.Store(uint3(px, pz, c + cascades), float4(slopeX, slopeZ, foam, jacobian));
    return foam;
}

[shader("compute")]
[numthreads(KE_OCEAN_N / 2, 1, 1)]
void computeMain(uint3 localId : SV_GroupThreadID, uint3 groupId : SV_GroupID)
{
    uint t = localId.x;
    uint px = groupId.x;
    uint c = groupId.y;

    float lambda = Params.Timing.z;
    float dt = max(Params.Timing.y, 0.0f);
    float foamGain = Params.Foaming.x, foamBias = Params.Foaming.y, foamDecay = Params.Foaming.z;
    uint cascades = uint(Params.Foaming.w + 0.5f);

    uint colBase = c * Fields * Texels + px;
    uint lo = reversed(t), hi = reversed(t + Half);
    for (uint f = 0u; f < Fields; f++)
    {
        Line[f * N + t] = loadWork(WorkBuf, f * Texels + colBase + lo * N);
        Line[f * N + t + Half] = loadWork(WorkBuf, f * Texels + colBase + hi * N);
    }
    GroupMemoryBarrierWithGroupSync();

    butterflies(t);

    uint fiLo = c * Texels + t * N + px;
    uint fiHi = c * Texels + (t + Half) * N + px;
    float prevLo = loadFoam(FoamBuf, fiLo), prevHi = loadFoam(FoamBuf, fiHi);
    storeFoam(FoamBuf, fiLo, emit(c, cascades, px, t, lambda, dt, prevLo, foamGain, foamBias, foamDecay));
    storeFoam(FoamBuf, fiHi, emit(c, cascades, px, t + Half, lambda, dt, prevHi, foamGain, foamBias, foamDecay));
}
