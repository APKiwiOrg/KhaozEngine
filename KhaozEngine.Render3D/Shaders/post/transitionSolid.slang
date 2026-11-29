import khaoz.fullscreen;

struct SolidParams
{
    float4 ColorAlpha;
};

[[vk::binding(0, 0)]] ConstantBuffer<SolidParams> Fill;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain() : SV_Target0 { return Fill.ColorAlpha; }
