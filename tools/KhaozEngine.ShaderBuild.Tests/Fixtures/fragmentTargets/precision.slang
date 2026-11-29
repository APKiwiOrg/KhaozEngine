#ifndef TARGET_GAIN
#define TARGET_GAIN 1.0
#endif

struct Parameters
{
    float4 gain;
#ifdef EXPAND_CONSTANTS
    float4 offset;
#endif
};

[[vk::binding(0, 0)]] Texture2D<float4> sourceTexture;
[[vk::binding(1, 0)]] SamplerState sourceSampler;
[[vk::binding(0, 1)]] ConstantBuffer<Parameters> parameters;

struct VertexOutput
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    float4 position : SV_Position;
};

struct FragmentInput
{
#ifdef WIDEN_INPUT
    [[vk::location(0)]] float3 uv : TEXCOORD0;
#else
    [[vk::location(0)]] float2 uv : TEXCOORD0;
#endif
};

[shader("vertex")]
VertexOutput vertexMain([[vk::location(0)]] float2 position : TEXCOORD0)
{
    VertexOutput output;
    output.uv = position;
    float4 sampleValue = sourceTexture.SampleLevel(sourceSampler, position, 0.0);
    output.position = float4(position * parameters.gain.xy * TARGET_GAIN + sampleValue.xy, 0.0, 1.0);
    return output;
}

[shader("fragment")]
#ifdef MOVE_OUTPUT
float4 fragmentMain(FragmentInput input) : SV_Target1
#else
float4 fragmentMain(FragmentInput input) : SV_Target0
#endif
{
    float4 sampleValue = sourceTexture.Sample(sourceSampler, input.uv.xy);
    float4 gain = parameters.gain;
#ifdef EXPAND_CONSTANTS
    gain += parameters.offset;
#endif
#ifdef USE_HALF
    half4 color = half4(sampleValue) * half4(gain);
    return float4(color * half(SHARED_GAIN * TARGET_GAIN));
#else
    return sampleValue * gain * float(SHARED_GAIN * TARGET_GAIN);
#endif
}
