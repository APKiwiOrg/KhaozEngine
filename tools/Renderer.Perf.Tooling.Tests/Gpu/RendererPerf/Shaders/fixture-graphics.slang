#ifdef HAS_UNIFORM
struct FixtureParams
{
    float4 value;
};
[[vk::binding(0, 0)]] ConstantBuffer<FixtureParams> Params;
#endif

[shader("vertex")]
float4 fixtureVertex() : SV_Position
{
#ifdef ZERO_POSITION
    return float4(0.0f);
#else
    return float4(0.0f, 0.0f, 0.0f, 1.0f);
#endif
}

[shader("fragment")]
float4 fixtureFragment() : SV_Target0
{
#ifdef ALTERNATE_FRAGMENT
    return float4(0.5f);
#else
    return float4(1.0f);
#endif
}
