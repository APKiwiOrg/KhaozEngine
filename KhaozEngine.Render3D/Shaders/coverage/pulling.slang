module "coverage.pulling";

import khaoz.coverageCarryArithmetic;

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
    float x = covNativeMul(row.x, value.x);
    float y = covNativeMul(row.y, value.y);
    float z = covNativeMul(row.z, value.z);
    float w = covNativeMul(row.w, value.w);
    return covNativeAdd(covNativeAdd(covNativeAdd(x, y), z), w);
}

public float4 coverageTransform(float4x4 matrix, float4 value)
{
    return float4(coverageDot4(matrix[0], value), coverageDot4(matrix[1], value),
        coverageDot4(matrix[2], value), coverageDot4(matrix[3], value));
}
