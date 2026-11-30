import khaoz.fullscreen;
import khaoz.waterbinary32;
import khaoz.wateropticsorientation;
import khaoz.wateropticstriangles;

struct QueryData
{
    float4 rectangle;
    float4 optics;
    uint4 queries[128];
};

[[vk::binding(0, 0)]] ConstantBuffer<QueryData> Queries;
[[vk::binding(1, 0)]] Texture2D<float4> Optics;

[shader("vertex")]
float4 probeVertex(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

float4 encodeWord(uint bits)
{
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}

uint fieldWord(uint4 q, uint lane)
{
    uint bits = 0u;
    if (lane < 2u)
    {
        float depth;
        bool hit = tryOpticsTriangle(Optics, int(Queries.optics.z), Queries.rectangle.zw, q.xy, depth);
        bits = lane == 0u ? uint(hit) : asuint(depth);
    }
    else
    {
        switch (lane)
        {
            case 2u: bits = opticsAdd(q.z, q.w); break;
            case 3u: bits = opticsAdd(q.z, q.w ^ 0x80000000u); break;
            case 4u: bits = opticsMul(q.z, q.w); break;
            case 5u: bits = opticsDiv(q.z, q.w); break;
        }
    }
    return bits;
}

[shader("fragment")]
float4 fieldFragment(float4 position : SV_Position) : SV_Target0
{
    uint pixel = uint(position.x);
    return encodeWord(fieldWord(Queries.queries[pixel / 8u], pixel % 8u));
}

[shader("fragment")]
float4 wideFieldFragment(float4 position : SV_Position) : SV_Target0
{
    uint pixel = uint(position.x);
    uint4 q = Queries.queries[pixel / 8u];
    uint lane = pixel % 8u;
    if (lane < 6u) return encodeWord(fieldWord(q, lane));
    int edge = int(asfloat(q.w));
    int width = int(Queries.optics.z);
    uint2 a = uint2(opticsScalar(Optics, width, edge), opticsScalar(Optics, width, edge + 1));
    uint2 b = uint2(opticsScalar(Optics, width, edge + 2), opticsScalar(Optics, width, edge + 3));
    int result = lane == 6u ? opticsOrientBaseShift(a, b, q.xy) : opticsOrient(a, b, q.xy);
    return encodeWord(asuint(result));
}

[shader("fragment")]
float4 physicalFragment(float4 position : SV_Position) : SV_Target0
{
    float4 q = asfloat(Queries.queries[uint(position.x)]);
    float depth;
    if (!tryTriangleOpticalBedDepth(Optics, Queries.rectangle, Queries.optics, q.xzy, depth))
        discard;
    return encodeWord(asuint(depth));
}
