import khaoz.fullscreen;

struct PointClearFace
{
    float4x4 LightVp;
    float4 LightPosRadius;
    float4 Noise;
};

[[vk::binding(0, 0)]] ConstantBuffer<PointClearFace> U;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    float4 clip = fullscreenTriangle(vertexId).position;
    // Keep the face window live so the clear can share the caster layout.
    clip.xy += (U.LightVp[0][0] + U.LightPosRadius.x + U.Noise.x) * 1e-30;
    clip.z = 1.0;
    return clip;
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return float4(1.0);
}
