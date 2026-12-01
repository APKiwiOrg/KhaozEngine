import khaoz.oceanFft;

[[vk::binding(0, 0)]] ConstantBuffer<OceanParams> Params;
[[vk::binding(1, 0)]] RWByteAddressBuffer H0Buf;
[[vk::binding(2, 0)]] RWByteAddressBuffer WorkBuf;

static const float Gravity = 9.81f;
static const float TanhLimit = 20.0f;

// Each pair packs two Hermitian fields so one inverse transform yields two real channels.
void packedFields(uint c, uint m, uint n, float tile, float t,
                  out float2 f0, out float2 f1, out float2 f2, out float2 f3)
{
    f0 = float2(0.0f);
    f1 = float2(0.0f);
    f2 = float2(0.0f);
    f3 = float2(0.0f);

    float depth = Params.Timing.w;
    float4 h = loadSpectrum(H0Buf, c * Texels + n * N + m);
    float dk = TwoPi / tile;
    float kx = (float(m) - float(N) * 0.5f) * dk;
    float kz = (float(n) - float(N) * 0.5f) * dk;
    float k = sqrt(kx * kx + kz * kz);
    if (k < 1e-6f) return;

    // Clamping prevents the exp-based Metal tanh from overflowing on deep, short waves.
    float omega = sqrt(Gravity * k * (depth <= 0.0f ? 1.0f : tanh(min(k * depth, TanhLimit))));
    // Negative time makes crests travel along k with the positive inverse twiddle.
    float cw = cos(omega * t), sw = -sin(omega * t);
    float2 ht = complexMultiply(h.xy, float2(cw, sw)) + complexMultiply(h.zw, float2(cw, -sw));

    float ik = 1.0f / k;
    float a = ht.x, b = ht.y;
    float cx = kx * ik, cz = kz * ik;
    float exx = kx * kx * ik, ezz = kz * kz * ik, exz = kx * kz * ik;

    f0 = float2(a + cx * a, b + cx * b);
    f1 = float2(cz * b - kx * a, -(cz * a + kx * b));
    f2 = (kz + exx) * float2(-b, a);
    f3 = float2(ezz * a - exz * b, ezz * b + exz * a);
}

[shader("compute")]
[numthreads(KE_OCEAN_N / 2, 1, 1)]
void computeMain(uint3 localId : SV_GroupThreadID, uint3 groupId : SV_GroupID)
{
    uint t = localId.x;
    uint n = groupId.x;
    uint c = groupId.y;
    float tile = Params.Cascade[c].x;
    float time = Params.Timing.x;

    uint lo = reversed(t), hi = reversed(t + Half);
    float2 a0, a1, a2, a3, b0, b1, b2, b3;
    packedFields(c, lo, n, tile, time, a0, a1, a2, a3);
    packedFields(c, hi, n, tile, time, b0, b1, b2, b3);
    Line[t] = a0;
    Line[t + Half] = b0;
    Line[N + t] = a1;
    Line[N + t + Half] = b1;
    Line[2u * N + t] = a2;
    Line[2u * N + t + Half] = b2;
    Line[3u * N + t] = a3;
    Line[3u * N + t + Half] = b3;
    GroupMemoryBarrierWithGroupSync();

    butterflies(t);

    uint rowBase = c * Fields * Texels + n * N;
    for (uint f = 0u; f < Fields; f++)
    {
        storeWork(WorkBuf, f * Texels + rowBase + t, Line[f * N + t]);
        storeWork(WorkBuf, f * Texels + rowBase + t + Half, Line[f * N + t + Half]);
    }
}
