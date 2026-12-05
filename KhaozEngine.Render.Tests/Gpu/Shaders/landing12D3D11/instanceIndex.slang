struct Varyings
{
    [[vk::location(0)]] float slot : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
Varyings vertexMain(uint instanceId : SV_InstanceID)
{
    Varyings output;
    output.slot = float(int(instanceId));
    output.position = float4(0.0, 0.0, 0.0, 1.0);
    return output;
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float slot : TEXCOORD0) : SV_Target0
{
    return float4(slot);
}
