import khaoz.fullscreen;
import khaoz.wateropticsorientation;

[[vk::binding(0, 0)]] ByteAddressBuffer Inputs;

[shader("vertex")]
float4 probeVertex(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 predicateFragment(float4 position : SV_Position) : SV_Target0
{
    uint pixel = uint(position.x);
    uint offset = (pixel / 4u) * 32u;
    uint4 edge = Inputs.Load4(offset);
    uint2 p = Inputs.Load2(offset + 16u);
    int baseShift = opticsOrientBaseShift(edge.xy, edge.zw, p);
    int result;
    switch (pixel % 4u)
    {
        case 0u: result = opticsOrient(edge.xy, edge.zw, p); break;
        case 1u: result = baseShift; break;
        case 2u: result = baseShift >= 0 ? opticsOrientNarrow(edge.xy, edge.zw, p, baseShift) : 0; break;
        default: result = opticsOrientWide(edge.xy, edge.zw, p); break;
    }
    uint bits = asuint(result);
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}
