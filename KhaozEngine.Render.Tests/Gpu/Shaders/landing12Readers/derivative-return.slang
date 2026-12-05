[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

[noinline]
float route(float x)
{
#if defined(DIVERGENT)
    if (x < 4) discard;
#else
    if (x < 4) x = 0;
#endif
    return 1;
}

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    return route(position.x) + fwidth(position.x);
}
