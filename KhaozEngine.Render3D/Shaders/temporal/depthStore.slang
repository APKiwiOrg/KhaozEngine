import khaoz.fullscreen;
import khaoz.temporalParameters;
#ifdef KHAOZ_TEMPORAL_STORE_VISIBILITY
import khaoz.temporalDetail;
#endif

struct DepthStoreParameters { float4 CurrentDepth; };

[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(2, 0)]] SamplerState Samp;
[[vk::binding(3, 0)]] ConstantBuffer<DepthStoreParameters> DepthStore;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

#ifdef KHAOZ_TEMPORAL_STORE_VISIBILITY
[[vk::binding(4, 0)]] Texture2D<float4> KeyShadowVisibility;

struct DepthVisibilityTargets
{
    float4 depth : SV_Target0;
    float4 visibility : SV_Target1;
};

[shader("fragment")]
DepthVisibilityTargets fragmentMain(FullscreenVaryings input)
#else
[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
#endif
{
    int2 texel = int2(input.position.xy);
    float ndcDepth = SceneDepth.Load(int3(texel, 0)).r;
    float2 motion = MotionTex.Load(int3(texel, 0)).rg;
    float viewDepth = temporalViewDepth(motion, ndcDepth, DepthStore.CurrentDepth);
    // Retain TEXCOORD0 in the native pixel signature for FXC's positional linkage.
#ifdef KHAOZ_TEMPORAL_STORE_VISIBILITY
    return { float4(viewDepth + input.uv.x * 1.0e-30, 0.0, 0.0, 1.0), detailStoreVisibility(KeyShadowVisibility, texel) };
#else
    return float4(viewDepth + input.uv.x * 1.0e-30, 0.0, 0.0, 1.0);
#endif
}
