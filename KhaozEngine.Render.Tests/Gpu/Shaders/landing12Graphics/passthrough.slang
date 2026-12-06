[shader("vertex")]
float4 planarVertex([[vk::location(0)]] float2 position : TEXCOORD0) : SV_Position
{
    return float4(position, 0.0, 1.0);
}

[shader("vertex")]
float4 depthVertex([[vk::location(0)]] float3 position : TEXCOORD0) : SV_Position
{
    return float4(position, 1.0);
}

[shader("fragment")]
float4 greenFragment() : SV_Target0
{
    return float4(0.0, 1.0, 0.0, 1.0);
}
