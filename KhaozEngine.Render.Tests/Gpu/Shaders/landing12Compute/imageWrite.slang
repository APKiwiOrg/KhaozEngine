struct SizeParams { uint Size; uint Pad0; uint Pad1; uint Pad2; };

[[vk::binding(0, 0)]] [[vk::image_format("rgba8")]] WTexture2D<float4> Dst;
[[vk::binding(1, 0)]] ConstantBuffer<SizeParams> Params;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint2 pixel = threadId.xy;
    if (pixel.x >= Params.Size || pixel.y >= Params.Size)
        return;

    Dst.Store(pixel, float4(float(pixel.x) / 255.0, float(pixel.y) / 255.0, 0.0, 1.0));
}
