import khaoz.fullscreen;

struct Inputs
{
    float4 testValues;
    float4 dimensions;
};

[[vk::binding(0, 0)]] ConstantBuffer<Inputs> Probe;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    half moment = half(Probe.testValues.x) * half(Probe.testValues.y);
    return float4(0.0, 0.0, float(moment), 1.0);
}
