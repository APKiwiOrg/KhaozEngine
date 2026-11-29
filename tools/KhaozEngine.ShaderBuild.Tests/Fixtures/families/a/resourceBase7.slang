import khaoz.resourceProbe;

[[vk::binding(0, 0)]] ConstantBuffer<ProbeValues> Prefix;
[[vk::binding(1, 0)]] Texture2D<float4> RedTex;
[[vk::binding(2, 0)]] SamplerState RedSampler;
[[vk::binding(3, 0)]] Texture2D<float4> GreenTex;
[[vk::binding(4, 0)]] SamplerState GreenSampler;
[[vk::binding(5, 0)]] Texture2D<float4> BlueTex;
[[vk::binding(6, 0)]] SamplerState BlueSampler;
[[vk::binding(7, 0)]] ConstantBuffer<ProbeValues> Tail;
[[vk::binding(8, 0)]] Texture2D<float4> TailTex;
[[vk::binding(9, 0)]] SamplerState TailSampler;

[shader("vertex")]
ProbeVaryings vertexMain([[vk::location(0)]] float2 position : TEXCOORD0)
{
    return probeVertex(position);
}

[shader("fragment")]
float4 fragmentMain(ProbeVaryings input) : SV_Target0
{
    float3 prefix = Prefix.color.rgb + float3(
        RedTex.SampleLevel(RedSampler, input.uv, 0.0).r,
        GreenTex.SampleLevel(GreenSampler, input.uv, 0.0).g,
        BlueTex.SampleLevel(BlueSampler, input.uv, 0.0).b);
    return float4(prefix + probeColor(Tail, TailTex, TailSampler, input.uv), input.position.x * 2.0);
}
