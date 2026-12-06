[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

#if defined(CALLEE)
[noinline]
#else
[ForceInline]
#endif
void route(float x)
{
    if (x < 4) discard;
}

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float x = position.x;
    route(x);
    return fwidth(x);
}
