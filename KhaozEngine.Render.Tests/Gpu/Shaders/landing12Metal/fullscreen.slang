// A direct VertexIndex load avoids Slang's DrawParameters capability on Vulkan.
[ForceInline]
uint fullscreenVertexIndex(uint vertexId)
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
float4 fullscreenVertex(uint vertexId : SV_VertexID) : SV_Position
{
    uint index = fullscreenVertexIndex(vertexId);
    float2 p = float2((index << 1) & 2u, index & 2u);
    return float4(p * 2.0 - 1.0, 0.0, 1.0);
}

[shader("vertex")]
float4 rightHalfVertex(uint vertexId : SV_VertexID) : SV_Position
{
    uint index = fullscreenVertexIndex(vertexId);
    float2 p = float2((index << 1) & 2u, index & 2u);
    return float4(p.x, p.y * 2.0 - 1.0, 0.0, 1.0);
}

[shader("vertex")]
float4 zeroPositionVertex() : SV_Position
{
    return float4(0.0);
}

[shader("fragment")]
float4 greenFragment() : SV_Target0
{
    return float4(0.0, 1.0, 0.0, 1.0);
}

[shader("fragment")]
float4 redFragment() : SV_Target0
{
    return float4(1.0, 0.0, 0.0, 1.0);
}

[shader("fragment")]
float4 transferFragment() : SV_Target0
{
    return float4(32.0 / 255.0, 192.0 / 255.0, 96.0 / 255.0, 1.0);
}

[shader("fragment")]
float4 whiteFragment() : SV_Target0
{
    return float4(1.0);
}
