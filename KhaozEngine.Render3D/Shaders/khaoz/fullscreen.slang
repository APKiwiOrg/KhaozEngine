module "khaoz.fullscreen";

public struct FullscreenVaryings
{
    // FXC links registers in declaration order, with TEXCOORD0 before SV_Position.
    [[vk::location(0)]] public float2 uv : TEXCOORD0;
    public float4 position : SV_Position;
};

// Slang's SPIR-V lowering for SV_VertexID requires DrawParameters, which the Vulkan device does not enable.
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

// Slang otherwise declares DrawParameters when an entry passes SV_VertexID across the import.
[ForceInline]
public FullscreenVaryings fullscreenTriangle(uint vertexId)
{
    uint i = vertexIndex(vertexId);
    float2 p = float2(float((i << 1u) & 2u), float(i & 2u));
    FullscreenVaryings o;
    o.uv = p;
    o.position = float4(p * 2.0 - 1.0, 0.0, 1.0);
    return o;
}
