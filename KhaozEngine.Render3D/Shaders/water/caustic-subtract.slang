import khaoz.fullscreen;
import khaoz.watercaustics;

[[vk::binding(0, 0)]] ConstantBuffer<CausticBodyParameters> CausticBody;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    float2 position = lerp(CausticBody.CausticRect.xy, CausticBody.CausticRect.zw,
        causticQuadCorner(proceduralVertexIndex(vertexId)));
    return causticClip((position - CausticBody.CausticWindow.xy) * CausticBody.CausticWindow.z, CausticBody.CausticAtlas);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return float4(-1.0);
}
