struct Parameters { float count; float weights[8]; };
[[vk::binding(0, 0)]] ConstantBuffer<Parameters> Params;

[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float x = position.x;
    float result = 0.0;
    [loop]
    for (int i = 0; i < 8; ++i)
    {
#if defined(DIVERGENT)
        if (i >= int(x)) break;
#else
        if (i >= int(Params.count)) break;
#endif
        if (Params.weights[i] > 0.0) result += fwidth(x * float(i));
    }
    return result;
}
