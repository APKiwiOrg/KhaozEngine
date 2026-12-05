module control_vertex;

// Inline SV_VertexID across the import to avoid Vulkan's unsupported DrawParameters capability.
[ForceInline]
public uint controlVertexIndex(uint vertexId)
{
    __target_switch
    {
    case spirv:
        return spirv_asm { result:$$uint = OpLoad builtin(VertexIndex:uint); };
    default:
        return vertexId;
    }
}
