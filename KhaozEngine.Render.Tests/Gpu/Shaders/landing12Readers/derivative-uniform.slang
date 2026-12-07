[[vk::binding(0, 0)]] Texture2D<float4> Tex;
[[vk::binding(1, 0)]] SamplerState Samp;

struct Parameters { float mode; };
[[vk::binding(2, 0)]] ConstantBuffer<Parameters> Params;

[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float color = 0.0;
#if defined(DIVERGENT)
    if (position.x > 0.0) color = Tex.Sample(Samp, position.xy).x;
#else
    if (Params.mode > 0.0) color = Tex.Sample(Samp, position.xy).x;
#endif
    return color;
}
