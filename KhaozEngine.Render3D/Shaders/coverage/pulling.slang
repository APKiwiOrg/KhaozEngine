module "coverage.pulling";

public struct CoverageDrawParameters
{
    public uint4 Header;
    public float4x4 PreviousModel;
};

public struct CoverageVertex
{
    public float3 position;
    public float3 normal;
    public float4 colour;
    public float2 uv;
    public float4 tangent;
};

public uint coverageIndex(ByteAddressBuffer indices, uint firstCorner, uint vertexIndex)
{
    return indices.Load((vertexIndex + firstCorner) * 4u);
}

public float3 coveragePosition(ByteAddressBuffer vertices, uint baseWord, uint index)
{
    return asfloat(vertices.Load3(baseWord * 4u + index * 64u));
}

public CoverageVertex coverageVertex(ByteAddressBuffer vertices, uint baseWord, uint index)
{
    uint address = baseWord * 4u + index * 64u;
    CoverageVertex result;
    result.position = asfloat(vertices.Load3(address));
    result.normal = asfloat(vertices.Load3(address + 12u));
    result.colour = asfloat(vertices.Load4(address + 24u));
    result.uv = asfloat(vertices.Load2(address + 40u));
    result.tangent = asfloat(vertices.Load4(address + 48u));
    return result;
}

float coverageDot4(float4 row, float4 value)
{
    __target_switch
    {
    case spirv:
        // Slang can reassociate before SPIR-V emission even when the precise stage disables optimization.
        precise float x = row.x * value.x;
        precise float y = row.y * value.y;
        precise float z = row.z * value.z;
        precise float w = row.w * value.w;
        precise float xy = x + y;
        precise float xyz = xy + z;
        precise float xyzw = xyz + w;
        return xyzw;
    default:
        // Each product and addition rounds separately with the vertex stage's native precise policy.
        float x = row.x * value.x;
        float y = row.y * value.y;
        float z = row.z * value.z;
        float w = row.w * value.w;
        float xy = x + y;
        float xyz = xy + z;
        return xyz + w;
    }
}

public float4 coverageTransform(float4x4 matrix, float4 value)
{
    return float4(coverageDot4(matrix[0], value), coverageDot4(matrix[1], value),
        coverageDot4(matrix[2], value), coverageDot4(matrix[3], value));
}
