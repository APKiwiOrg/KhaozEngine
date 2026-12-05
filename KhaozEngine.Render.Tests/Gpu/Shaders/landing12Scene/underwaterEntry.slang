import khaoz.fullscreen;
import khaoz.litpacking;
import khaoz.shadowvisibility;

struct UnderwaterCases { float4 items[384]; };

[[vk::binding(0, 0)]] Texture2D<float4> Source;
[[vk::binding(1, 0)]] SamplerState ShadowSampler;
[[vk::binding(2, 0)]] ConstantBuffer<UnderwaterCases> Cases;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    int i = int(position.x) * 6;
    LitFrame frame = {};
    frame.ShadowMat[0] = transpose(float4x4(Cases.items[i], Cases.items[i + 1], Cases.items[i + 2], Cases.items[i + 3]));
    frame.ShadowParams = float4(1.0, 1.0, 0.0, 0.0);
    frame.ShadowParams2 = Cases.items[i + 5];
    float4 site = Cases.items[i + 4];
    uint bits = asuint(filterKeyShadowWidened(frame, Source, ShadowSampler, site.xy, site.z, 0, site.w, float2(0.0)));
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}
