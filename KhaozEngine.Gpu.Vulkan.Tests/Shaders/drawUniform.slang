struct Tint
{
    float4 colour;
};

[[vk::binding(0, 0)]] ConstantBuffer<Tint> tint;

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
    return tint.colour;
}
