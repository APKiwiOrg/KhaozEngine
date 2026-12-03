#if defined(TIMESTAMP_WRITE)
[[vk::binding(0, 0)]] RWByteAddressBuffer WordBuf;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    WordBuf.Store(0, 17u);
}
#elif defined(TIMESTAMP_DRAW)
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ByteAddressBuffer WordBuf;

struct VertexOutput
{
    [[vk::location(0)]] float4 Colour : TEXCOORD0;
    float4 Position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] float4 Colour : TEXCOORD0;
};

[shader("vertex")]
VertexOutput vertexMain(uint vertexId : SV_VertexID)
{
    VertexOutput output;
    output.Position = fullscreenTriangle(vertexId).position;
    output.Colour = WordBuf.Load(0) == 17u ? float4(0, 1, 0, 1) : float4(1, 0, 0, 1);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    return input.Colour;
}
#else
[[vk::binding(0, 0)]] Texture2D<float4> Source;
[[vk::binding(1, 0)]] RWByteAddressBuffer PixelBuf;

[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    PixelBuf.Store4(0, uint4(round(Source.Load(int3(8, 8, 0)) * 255.0)));
}
#endif
