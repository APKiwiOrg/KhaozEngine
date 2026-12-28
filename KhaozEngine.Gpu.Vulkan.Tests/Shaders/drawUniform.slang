#if defined(DRAW_CUBE_ARRAY) || defined(DRAW_ARRAY) || defined(DRAW_SAMPLED)
[[vk::binding(0, 2)]] SamplerState pointSampler;
#if defined(DRAW_CUBE_ARRAY)
[[vk::binding(1, 2)]] TextureCubeArray<float4> source;
#elif defined(DRAW_ARRAY)
[[vk::binding(1, 2)]] Texture2DArray<float4> source;
#else
[[vk::binding(1, 2)]] Texture2D<float4> source;
#endif
#else
struct Tint
{
    float4 colour;
};

[[vk::binding(0, 0)]] ConstantBuffer<Tint> tint;
#endif

uint vertexIndex(uint vertexId)
{
    __target_switch
    {
    case spirv:
        return spirv_asm { result:$$uint = OpLoad builtin(VertexIndex:uint); };
    default:
        return vertexId;
    }
}

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    uint index = vertexIndex(vertexId);
    float2 point = float2(float((index << 1u) & 2u), float(index & 2u));
    return float4(point * 2.0 - 1.0, 0.0, 1.0);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
#if defined(DRAW_CUBE_ARRAY)
    return source.SampleLevel(pointSampler, float4(1, 0, 0, 1), 0.0);
#elif defined(DRAW_ARRAY)
    return source.SampleLevel(pointSampler, float3(0.5, 0.5, 0.0), 0.0);
#elif defined(DRAW_SAMPLED)
    return source.SampleLevel(pointSampler, float2(0.5, 0.5), 0.0);
#else
    return tint.colour;
#endif
}
