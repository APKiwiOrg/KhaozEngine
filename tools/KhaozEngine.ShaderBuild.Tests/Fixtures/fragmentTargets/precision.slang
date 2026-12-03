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

#ifdef INTEGER_SCALAR_INPUT
#define UV_TYPE uint
#elif defined(INTEGER_INPUT)
#define UV_TYPE uint2
#else
#define UV_TYPE float2
#endif

struct VertexOutput
{
#ifdef INTEGER_ARRAY_INPUT
    [[vk::location(0)]] uint2 uv[2] : TEXCOORD0;
#else
    [[vk::location(0)]] UV_TYPE uv : TEXCOORD0;
#endif
    float4 position : SV_Position;
};

struct FragmentInput
{
#ifdef INTEGER_ARRAY_INPUT
    [[vk::location(0)]] uint2 uv[2] : TEXCOORD0;
#elif defined(WIDEN_INPUT)
    [[vk::location(0)]] float3 uv : TEXCOORD0;
#elif defined(FLAT_INPUT)
    [[vk::location(0)]] nointerpolation float2 uv : TEXCOORD0;
#elif defined(NOPERSPECTIVE_INPUT)
    [[vk::location(0)]] noperspective float2 uv : TEXCOORD0;
#elif defined(CENTROID_INPUT)
    [[vk::location(0)]] noperspective centroid float2 uv : TEXCOORD0;
#elif defined(SAMPLE_INPUT)
    [[vk::location(0)]] sample float2 uv : TEXCOORD0;
#else
    [[vk::location(0)]] UV_TYPE uv : TEXCOORD0;
#endif
};

[shader("vertex")]
VertexOutput vertexMain([[vk::location(0)]] float2 position : TEXCOORD0)
{
    VertexOutput output;
#ifdef INTEGER_ARRAY_INPUT
    output.uv[0] = uint2(position);
    output.uv[1] = output.uv[0] + 1u;
#elif defined(INTEGER_SCALAR_INPUT)
    output.uv = uint(position.x);
#else
    output.uv = UV_TYPE(position);
#endif
    float4 sampleValue = sourceTexture.SampleLevel(sourceSampler, position, 0.0);
    output.position = float4(position * parameters.gain.xy * TARGET_GAIN + sampleValue.xy, 0.0, 1.0);
    return output;
}

#ifdef HLSL_ENTRY_COMMENT
__target_intrinsic(hlsl, "/*\nfloat4 fragmentMain() : SV_Target7 { return 0; }\n*/ ($0)")
float4 commentIntrinsic(float4 value) { return value; }

[noinline]
float4 commentFixture(float4 value) { return commentIntrinsic(value); }
#endif

float4 shadeFixture(FragmentInput input)
{
#ifdef INTEGER_ARRAY_INPUT
    float2 uv = float2(input.uv[0] + input.uv[1]);
#elif defined(INTEGER_SCALAR_INPUT)
    float2 uv = float2(input.uv);
#else
    float2 uv = float2(input.uv.xy);
#endif
    float4 sampleValue = sourceTexture.Sample(sourceSampler, uv);
    float4 gain = parameters.gain;
#ifdef EXPAND_CONSTANTS
    gain += parameters.offset;
#endif
#ifdef USE_HALF
    half4 color = half4(sampleValue) * half4(gain);
    return float4(color * half(SHARED_GAIN * TARGET_GAIN));
#elif defined(HLSL_ENTRY_COMMENT)
    return commentFixture(sampleValue * gain * float(SHARED_GAIN * TARGET_GAIN));
#else
    return sampleValue * gain * float(SHARED_GAIN * TARGET_GAIN);
#endif
}

#ifdef MOVE_VULKAN_OUTPUT
struct MovedOutput
{
    [[vk::location(1)]] float4 color : SV_Target0;
};

[shader("fragment")]
MovedOutput fragmentMain(FragmentInput input)
{
    return { shadeFixture(input) };
}
#else
[shader("fragment")]
#ifdef MOVE_OUTPUT
float4 fragmentMain(FragmentInput input) : SV_Target1
#else
float4 fragmentMain(FragmentInput input) : SV_Target0
#endif
{
    return shadeFixture(input);
}
#endif
