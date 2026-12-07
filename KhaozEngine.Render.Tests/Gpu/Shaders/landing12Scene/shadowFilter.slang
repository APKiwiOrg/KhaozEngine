import khaoz.fullscreen;
import khaoz.shadowvisibility;
import landing12Scene.gatherOracle;

#if !defined(GATHER_QUAD)
struct ShadowCases { float4 items[384]; };
#endif

[[vk::binding(0, 0)]] Texture2D<float4> Source;
[[vk::binding(1, 0)]] SamplerState ShadowSampler;
#if !defined(GATHER_QUAD)
[[vk::binding(2, 0)]] ConstantBuffer<ShadowCases> Cases;
#endif

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

#ifdef GATHER_FILTER
float gatherFilter(int cascade, int count, float2 uv, float depth, float texelStep)
{
    float atlasScaleX = 1.0 / float(count);
    float atlasBiasX = float(cascade) * atlasScaleX;
    float last = 1.0 / texelStep - 1.0;
    float2 texel = uv / texelStep - float2(0.5);
    float2 base = floor(texel);
    float2 f = texel - base;
    float4 wx = float4(1.0 - f.x, 1.0, 1.0, f.x);
    float4 wy = float4(1.0 - f.y, 1.0, 1.0, f.y);
    float2 origin = clamp(base - float2(1.0), float2(0.0), float2(last - 3.0));
    float4 ex = float4(0.0);
    float4 ey = float4(0.0);
    for (int k = 0; k < 4; k++)
    {
        float2 j = clamp(base + float2(float(k - 1)), float2(0.0), float2(last)) - origin;
        ex += wx[k] * float4(float4(j.x) == float4(0.0, 1.0, 2.0, 3.0));
        ey += wy[k] * float4(float4(j.y) == float4(0.0, 1.0, 2.0, 3.0));
    }
    float lit = 0.0;
    for (int gy = 0; gy < 2; gy++)
    {
        for (int gx = 0; gx < 2; gx++)
        {
            float2 luv = (origin + float2(float(2 * gx + 1), float(2 * gy + 1))) * texelStep;
            float2 auv = float2(luv.x * atlasScaleX + atlasBiasX, luv.y);
            float4 lit4 = float4(float4(depth) <= gatherRedAt(Source, ShadowSampler, auv));
            float2 x01 = gx == 0 ? ex.xy : ex.zw;
            float2 y01 = gy == 0 ? ey.xy : ey.zw;
            lit += dot(lit4, float4(x01.x * y01.y, x01.y * y01.y, x01.y * y01.x, x01.x * y01.x));
        }
    }
    return lit / 9.0;
}
#endif

#ifdef GATHER_QUAD
[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return gatherRedAt(Source, ShadowSampler, float2(0.5));
}
#else
float filter(int cascade, int count, float2 uv, float depth, float texelStep)
{
#ifdef GATHER_FILTER
    return gatherFilter(cascade, count, uv, depth, texelStep);
#else
    return pcfCascade(Source, ShadowSampler, cascade, count, uv, depth, texelStep);
#endif
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    int i = int(position.x) * 3;
    float4 lookup = Cases.items[i];
    float4 select = Cases.items[i + 1];
    float4 next = Cases.items[i + 2];
    int cascade = int(select.x + 0.5);
    int count = int(select.y + 0.5);
    float lit = filter(cascade, count, lookup.xy, lookup.z, lookup.w);
    if (select.z > 0.5)
    {
        float lit2 = filter(cascade + 1, count, next.xy, next.z, lookup.w);
        lit = lerp(lit2, lit, select.w);
    }
    uint bits = asuint(lit);
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}
#endif
