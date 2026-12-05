[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

[noinline]
float slope(float x) { return fwidth(x); }

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float x = position.x;
#if defined(BEFORE_KILL)
    float width = slope(x);
#endif
    if (x < 1.0) discard;
#if !defined(BEFORE_KILL)
    float width = slope(x);
#endif
    return width;
}
