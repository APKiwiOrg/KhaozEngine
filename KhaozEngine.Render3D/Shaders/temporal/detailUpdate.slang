import khaoz.fullscreen;
#ifdef KHAOZ_TEMPORAL_FINE_COPY_UP
import khaoz.temporalDetail;
#endif

[[vk::binding(0, 0)]] Texture2D<float4> Child0;
[[vk::binding(1, 0)]] Texture2D<float4> Child1;
[[vk::binding(2, 0)]] Texture2D<float4> Child2;
[[vk::binding(3, 0)]] Texture2D<float4> Child3;
[[vk::binding(4, 0)]] SamplerState LinearClamp;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    int2 texel = int2(input.position.xy);
    int3 pixel = int3(texel / 2, 0);
    int child = (texel.x & 1u) + 2u * (texel.y & 1u);
    float4 colour;
    if (child == 0) colour = Child0.Load(pixel);
    else if (child == 1) colour = Child1.Load(pixel);
    else if (child == 2) colour = Child2.Load(pixel);
    else colour = Child3.Load(pixel);
    // Covered UV x is nonnegative, keeping FXC's linkage without perturbing stored zeros.
    if (input.uv.x < 0.0) colour = float4(0.0);
#ifdef KHAOZ_TEMPORAL_FINE_COPY_UP
    colour = float4(detailUpperHalf(colour.x), detailUpperHalf(colour.y),
        detailUpperHalf(colour.z), detailUpperHalf(colour.w));
#endif
    return colour;
}
