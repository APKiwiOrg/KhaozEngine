struct ProbeInput
{
#if defined(PROBE_CASCADE)
    [[vk::location(0)]] nointerpolation float v0 : TEXCOORD0;
#elif defined(PROBE_OUTLINE)
    [[vk::location(0)]] nointerpolation float2 v0 : TEXCOORD0;
#else
    [[vk::location(0)]] nointerpolation float3 v0 : TEXCOORD0;
#endif
#ifdef PROBE_MODEL
    [[vk::location(1)]] nointerpolation float4 v1 : TEXCOORD1;
    [[vk::location(2)]] nointerpolation float3 v2 : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float2 v3 : TEXCOORD3;
    [[vk::location(4)]] nointerpolation float4 v4 : TEXCOORD4;
    [[vk::location(5)]] nointerpolation float4 v5 : TEXCOORD5;
    [[vk::location(6)]] nointerpolation float4 v6 : TEXCOORD6;
    [[vk::location(7)]] nointerpolation float4 v7 : TEXCOORD7;
    [[vk::location(8)]] nointerpolation float v8 : TEXCOORD8;
    [[vk::location(9)]] nointerpolation float3 v9 : TEXCOORD9;
#ifdef PROBE_MOTION
    [[vk::location(10)]] nointerpolation float4 v10 : TEXCOORD10;
    [[vk::location(11)]] nointerpolation float4 v11 : TEXCOORD11;
#endif
#elif defined(PROBE_DISSOLVE) || defined(PROBE_OUTLINE)
    [[vk::location(1)]] nointerpolation float3 v1 : TEXCOORD1;
#ifdef PROBE_DISSOLVE
    [[vk::location(2)]] nointerpolation float2 v2 : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float v3 : TEXCOORD3;
#endif
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
ProbeInput vertexMain()
{
    ProbeInput output = {};
    output.position = float4(0.0, 0.0, 0.0, 1.0);
    return output;
}

bool valid(float value)
{
    __target_switch
    {
    case spirv: return !isnan(value);
    default: return isfinite(value);
    }
}

[shader("fragment")]
float4 fragmentMain(ProbeInput input) : SV_Target0
{
    // FXC links the live input prefix of the shipped vertex signature.
#ifdef PROBE_CASCADE
    bool witness = valid(input.v0);
#else
    bool witness = valid(input.v0.x);
#endif
#ifdef PROBE_MODEL
    witness = witness && valid(input.v1.x) && valid(input.v2.x) && valid(input.v3.x)
        && valid(input.v4.x) && valid(input.v5.x) && valid(input.v6.x) && valid(input.v7.x)
        && valid(input.v8) && valid(input.v9.x);
#ifdef PROBE_MOTION
    witness = witness && valid(input.v10.x) && valid(input.v11.x);
#endif
#elif defined(PROBE_DISSOLVE)
    witness = witness && valid(input.v1.x) && valid(input.v2.x) && valid(input.v3);
#elif defined(PROBE_OUTLINE)
    witness = witness && valid(input.v1.x);
#endif
#if defined(PROBE_CASCADE)
    return float4(input.position.z, input.v0, 0.0, witness ? 1.0 : -2.0);
#elif defined(PROBE_MOTION)
    return float4(input.position.z, input.v10.z, input.v11.z, witness ? input.v11.x : -2.0);
#else
    return float4(input.position.z, 0.0, 0.0, witness ? 1.0 : -2.0);
#endif
}
