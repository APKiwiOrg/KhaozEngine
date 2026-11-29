import khaoz.fullscreen;

struct PaletteParams
{
    float4 Colors[64];
    float4 Info;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<PaletteParams> Pal;

static const float bayer[16] = {
     0.0,  8.0,  2.0, 10.0,
    12.0,  4.0, 14.0,  6.0,
     3.0, 11.0,  1.0,  9.0,
    15.0,  7.0, 13.0,  5.0,
};

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float4 src = Src.Sample(Samp, input.uv);
    float3 color = src.rgb;
    if (Pal.Info.y > 0.5)
    {
        uint2 px = uint2(input.position.xy);
        float threshold = bayer[(px.y & 3u) * 4u + (px.x & 3u)] / 16.0 - 0.5;
        color += threshold * (1.0 / 8.0);
    }
    int count = int(Pal.Info.x);
    float best = 1e9;
    float3 bestColor = color;
    for (int i = 0; i < count; i++)
    {
        float3 candidate = Pal.Colors[i].rgb;
        float distanceSquared = dot(color - candidate, color - candidate);
        if (distanceSquared < best)
        {
            best = distanceSquared;
            bestColor = candidate;
        }
    }
    return float4(bestColor, src.a);
}
