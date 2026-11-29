struct VertexOutput
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
VertexOutput vertexMain([[vk::location(0)]] float2 uv : TEXCOORD0)
{
    VertexOutput result;
    result.position = float4(uv, 0, 1);
    result.uv = uv;
    return result;
}

float4 shade(float2 uv)
{
    __target_switch
    {
        case metal:
#ifdef METAL_ENTRY_OVERLOAD
            __requirePrelude(R"PRELUDE(
namespace metal { using ReviewProbeResult = float4; }
metal::ReviewProbeResult fragmentMain(uint helperValue)
{
    return float4(helperValue);
}
)PRELUDE");
#endif
            return float4(uv, 0, 1);
        case hlsl:
#ifdef HLSL_ENTRY_OVERLOAD
            __requirePrelude(R"PRELUDE(
float4 fragmentMain(uint helperValue)
{
    return float4(helperValue);
}
)PRELUDE");
#elif defined(HLSL_AMBIGUOUS_ENTRY)
            __requirePrelude(R"PRELUDE(
float4 fragmentMain(uint helperValue : SV_SampleIndex) : SV_Target0
{
    return float4(helperValue);
}
)PRELUDE");
#endif
            return float4(uv, 0, 1);
        default:
            return float4(uv, 0, 1);
    }
}

[shader("fragment")]
#ifdef MOVE_OUTPUT
float4 fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target1
#else
float4 fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
#endif
{
    return shade(uv);
}
