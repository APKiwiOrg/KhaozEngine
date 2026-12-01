module "khaoz.oceanFft";

public struct OceanParams
{
    public float4 Cascade[3];
    public float4 Timing;
    public float4 Foaming;
}

public static const uint N = KE_OCEAN_N;
public static const uint Half = N / 2u;
public static const uint Texels = N * N;
public static const uint Fields = 4u;
public static const float TwoPi = 6.28318530717958648f;

public groupshared float2 Line[4 * KE_OCEAN_N];

static const uint SpectrumElementBytes = 16u;
static const uint WorkElementBytes = 8u;
static const uint FoamElementBytes = 4u;

public float4 loadSpectrum(RWByteAddressBuffer spectrum, uint index)
{
    return asfloat(spectrum.Load4(index * SpectrumElementBytes));
}

public float2 loadWork(RWByteAddressBuffer work, uint index)
{
    return asfloat(work.Load2(index * WorkElementBytes));
}

public void storeWork(RWByteAddressBuffer work, uint index, float2 value)
{
    work.Store2(index * WorkElementBytes, asuint(value));
}

public float loadFoam(RWByteAddressBuffer foam, uint index)
{
    return asfloat(foam.Load(index * FoamElementBytes));
}

public void storeFoam(RWByteAddressBuffer foam, uint index, float value)
{
    foam.Store(index * FoamElementBytes, asuint(value));
}

public float2 complexMultiply(float2 a, float2 b)
{
    return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);
}

public uint reversed(uint i)
{
    return reversebits(i) >> (32u - uint(firstbithigh(uint(N))));
}

public void butterflies(uint t)
{
    // Complete every lane's reads before writing each in-place butterfly stage.
    int stages = int(firstbithigh(uint(N)));
    for (int stage = 0; stage < stages; stage++)
    {
        uint mh = 1u << uint(stage);
        uint k = t / mh;
        uint j = t - k * mh;
        uint i0 = k * 2u * mh + j;
        uint i1 = i0 + mh;

        // The inverse transform uses a positive twiddle and no normalization.
        float angle = TwoPi * 0.5f * float(j) / float(mh);
        float2 w = float2(cos(angle), sin(angle));
        float2 a0 = Line[i0], b0 = Line[i1];
        float2 a1 = Line[N + i0], b1 = Line[N + i1];
        float2 a2 = Line[2u * N + i0], b2 = Line[2u * N + i1];
        float2 a3 = Line[3u * N + i0], b3 = Line[3u * N + i1];
        GroupMemoryBarrierWithGroupSync();

        float2 w0 = complexMultiply(w, b0), w1 = complexMultiply(w, b1);
        float2 w2 = complexMultiply(w, b2), w3 = complexMultiply(w, b3);
        Line[i0] = a0 + w0;
        Line[i1] = a0 - w0;
        Line[N + i0] = a1 + w1;
        Line[N + i1] = a1 - w1;
        Line[2u * N + i0] = a2 + w2;
        Line[2u * N + i1] = a2 - w2;
        Line[3u * N + i0] = a3 + w3;
        Line[3u * N + i1] = a3 - w3;
        GroupMemoryBarrierWithGroupSync();
    }
}
