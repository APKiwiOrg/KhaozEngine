import khaoz.fullscreen;
import khaoz.temporalParameters;

struct DepthStoreParameters { float4 CurrentDepth; };

[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(2, 0)]] SamplerState Samp;
[[vk::binding(3, 0)]] ConstantBuffer<DepthStoreParameters> DepthStore;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    int2 texel = int2(input.position.xy);
    float ndcDepth = SceneDepth.Load(int3(texel, 0)).r;
    float2 motion = MotionTex.Load(int3(texel, 0)).rg;
    float viewDepth = temporalViewDepth(motion, ndcDepth, DepthStore.CurrentDepth);
    // Retain TEXCOORD0 in the native pixel signature for FXC's positional linkage.
    return float4(viewDepth + input.uv.x * 1.0e-30, 0.0, 0.0, 1.0);
}
