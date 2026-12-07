import control_vertex;

[[vk::binding(0, 0)]] Texture2D<float> DepthImage;
[[vk::binding(1, 0)]] SamplerState PointSampler;

[shader("vertex")]
float4 depthReadVertex(uint vertexId : SV_VertexID) : SV_Position
{
    uint index = controlVertexIndex(vertexId);
    float x = float((index << 1u) & 2u) * 2.0f - 1.0f;
    float y = float(index & 2u) * 2.0f - 1.0f;
    return float4(x, y, 0.0f, 1.0f);
}

[shader("fragment")]
float4 controlFragment(float4 position : SV_Position) : SV_Target0
{
    float depth = DepthImage.Load(int3(int2(position.xy), 0));
    return float4(depth, 0.0f, 0.0f, 1.0f);
}
