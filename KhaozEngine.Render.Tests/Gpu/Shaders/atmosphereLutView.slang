import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float4> Lut;
[[vk::binding(1, 0)]] SamplerState Clamp;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    uint width, height;
    Lut.GetDimensions(width, height);
    float4 value = Lut.SampleLevel(Clamp, position.xy / float2(width, height), 0.0);
#ifdef COMPRESS_RADIANCE
    value.rgb /= 1.0 + value.rgb;
#endif
    return value;
}
