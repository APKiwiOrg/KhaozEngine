import khaoz.fullscreen;
import khaoz.ground;
import khaoz.litpacking;
import khaoz.material;

#if defined(BIASED)
struct SamplingParameters
{
    float4 Params;
};

[[vk::binding(0, 0)]] ConstantBuffer<SamplingParameters> U;
[[vk::binding(1, 0)]] Texture2D<float4> Albedo;
[[vk::binding(2, 0)]] SamplerState Samp;
#else
[[vk::binding(0, 0)]] Texture2D<float4> Albedo;
[[vk::binding(1, 0)]] SamplerState Samp;
#endif

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 inputUv : TEXCOORD0) : SV_Target0
{
#if defined(FIELD_UV)
    float2 uv = float2(inputUv.x, inputUv.y * 0.37) * exp2(inputUv.y * 9.0 - 3.0);
#else
    float2 uv = inputUv;
#endif

#if defined(BIASED)
    LitFrame frame = {};
    frame.Params = U.Params;
#endif
#if defined(GROUND_PATH)
    float3 world = float3(uv.x, 0.0, uv.y);
#if defined(BIASED)
    GroundProjection projection = groundProjection(frame, world);
    return Albedo.SampleGrad(Samp, world.xz, projection.dx.xz, projection.dy.xz);
#else
    return Albedo.SampleGrad(Samp, world.xz, ddx(world).xz, ddy(world).xz);
#endif
#elif defined(BIASED)
    return materialSample(Albedo, Samp, uv, materialGradScale(frame));
#else
    return Albedo.SampleGrad(Samp, uv, ddx(uv), ddy(uv));
#endif
}
