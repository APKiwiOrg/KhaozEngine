import khaoz.shared;

[shader("vertex")]
float4 vertexMain(float2 position : TEXCOORD0) : SV_Position
{
    uint hash = getStringHash(R"(entry
lines)");
    return float4(position, float(hash & 255u) / 255.0, 1.0);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return sharedColor();
}
