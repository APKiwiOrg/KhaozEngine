module "temporalVisibilityProbe.referenceFullscreen";

public struct ReferenceFullscreenVaryings
{
    [[vk::location(0)]] public float2 uv : TEXCOORD0;
    public float4 position : SV_Position;
};

// Reading VertexIndex directly avoids Slang's DrawParameters capability on Vulkan.
[ForceInline]
uint referenceVertexIndex(uint vertexId)
{
    __target_switch
    {
    case spirv:
        return spirv_asm { result:$$uint = OpLoad builtin(VertexIndex:uint); };
    default:
        return vertexId;
    }
}

[ForceInline]
public ReferenceFullscreenVaryings referenceFullscreenTriangle(uint vertexId)
{
    uint index = referenceVertexIndex(vertexId);
    float2 p = float2(float((index << 1u) & 2u), float(index & 2u));
    return { p, float4(p * 2.0 - 1.0, 0.0, 1.0) };
}

public int2 referenceFullscreenPixel(ReferenceFullscreenVaryings input)
{
    __target_switch
    {
    case hlsl:
        // FXC needs TEXCOORD0 live before SV_Position. The UV term leaves integer pixel addresses intact.
        return int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0));
    default:
        return int2(input.position.xy);
    }
}
