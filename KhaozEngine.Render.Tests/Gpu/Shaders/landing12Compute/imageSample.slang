import khaoz.fullscreen;

struct SizeParams { uint Size; uint Pad0; uint Pad1; uint Pad2; };

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<SizeParams> Params;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    return Src.Sample(Samp, position.xy / float(Params.Size));
}
