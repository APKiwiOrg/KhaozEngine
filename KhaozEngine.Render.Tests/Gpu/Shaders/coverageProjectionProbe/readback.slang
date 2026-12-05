struct ProbeInput
{
#ifdef PROBE_MOTION
    [[vk::location(0)]] nointerpolation float3 normal : TEXCOORD0;
    [[vk::location(1)]] nointerpolation float4 colour : TEXCOORD1;
    [[vk::location(2)]] nointerpolation float3 worldPos : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float2 uv : TEXCOORD3;
    [[vk::location(4)]] nointerpolation float4 tint : TEXCOORD4;
    [[vk::location(5)]] nointerpolation float4 emissive : TEXCOORD5;
    [[vk::location(6)]] nointerpolation float4 specParams : TEXCOORD6;
    [[vk::location(7)]] nointerpolation float4 tangent : TEXCOORD7;
    [[vk::location(8)]] nointerpolation float dynamicMask : TEXCOORD8;
    [[vk::location(9)]] nointerpolation float3 dissolve : TEXCOORD9;
    [[vk::location(10)]] nointerpolation float4 currentClip : TEXCOORD10;
    [[vk::location(11)]] nointerpolation float4 previousClip : TEXCOORD11;
#else
    [[vk::location(0)]] nointerpolation float lightDepth : TEXCOORD0;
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

[shader("fragment")]
float4 fragmentMain(ProbeInput input) : SV_Target0
{
#ifdef PROBE_MOTION
    // FXC links the motion inputs after the live prefix of the shipped vertex signature.
    float prefix = input.normal.x + input.colour.x + input.worldPos.y + input.uv.x + input.tint.x
        + input.emissive.x + input.specParams.x + input.tangent.x + input.dynamicMask + input.dissolve.x;
    return float4(input.currentClip.z, input.previousClip.z, input.previousClip.x, prefix);
#else
    return float4(input.lightDepth, 0.0, 0.0, 1.0);
#endif
}
