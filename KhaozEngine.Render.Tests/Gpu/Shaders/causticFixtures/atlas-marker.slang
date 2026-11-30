import khaoz.fullscreen;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return float4(3.0);
}
