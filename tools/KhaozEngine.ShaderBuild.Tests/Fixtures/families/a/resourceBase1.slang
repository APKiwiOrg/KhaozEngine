import khaoz.resourceProbe;

[[vk::binding(0, 0)]] ConstantBuffer<ProbeValues> Prefix;
[[vk::binding(1, 0)]] ConstantBuffer<ProbeValues> Tail;
[[vk::binding(2, 0)]] Texture2D<float4> TailTex;
[[vk::binding(3, 0)]] SamplerState TailSampler;

[shader("vertex")]
ProbeVaryings vertexMain([[vk::location(0)]] float2 position : TEXCOORD0)
{
    return probeVertex(position);
}

[shader("fragment")]
float4 fragmentMain(ProbeVaryings input) : SV_Target0
{
    return float4(Prefix.color.rgb + probeColor(Tail, TailTex, TailSampler, input.uv), input.position.x * 2.0);
}
