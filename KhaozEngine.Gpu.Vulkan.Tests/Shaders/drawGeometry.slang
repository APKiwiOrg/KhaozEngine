struct Vertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 tint : TEXCOORD1;
#ifdef INTEGER_INPUT
    [[vk::location(2)]] uint4 instance : TEXCOORD2;
#else
    [[vk::location(2)]] float4 instance : TEXCOORD2;
#endif
};

struct Raster
{
    [[vk::location(0)]] float3 tint : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
Raster vertexMain(Vertex vertex)
{
    Raster output;
    output.position = float4(vertex.position.x + vertex.instance.x, vertex.position.yz, 1.0);
    output.tint = vertex.tint * vertex.instance.yzw;
    return output;
}

[shader("fragment")]
float4 fragmentMain(Raster input) : SV_Target0
{
    return float4(input.tint, 1.0);
}
