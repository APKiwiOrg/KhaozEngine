import khaoz.fullscreen;
import khaoz.temporalParameters;
import khaoz.temporalAccumulate;
import khaoz.temporalResolve;

#ifndef KHAOZ_TEMPORAL_CHECKED
#define KHAOZ_TEMPORAL_CHECKED 0
#endif

#if KHAOZ_TEMPORAL_CHECKED
struct TemporalVisibilityHistoryParameters { float4 PreviousJitter; };
#endif

[[vk::binding(0, 0)]] Texture2D<float4> SceneColor;
[[vk::binding(1, 0)]] Texture2D<float4> OpaqueColor;
[[vk::binding(2, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(4, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(5, 0)]] Texture2D<float4> HistoryColor;
[[vk::binding(6, 0)]] Texture2D<float4> HistoryConfidence;
[[vk::binding(7, 0)]] SamplerState LinearClamp;
[[vk::binding(8, 0)]] ConstantBuffer<TemporalResolveParameters> Resolve;
#if KHAOZ_TEMPORAL_CHECKED
[[vk::binding(9, 0)]] Texture2D<float4> KeyShadowVisibility;
[[vk::binding(10, 0)]] Texture2D<float4> PreviousKeyShadowVisibility;
[[vk::binding(11, 0)]] ConstantBuffer<TemporalVisibilityHistoryParameters> VisibilityHistory;
#endif

TemporalHistoryInputs historyInputs()
{
    TemporalHistoryInputs inputs;
    inputs.surface = { SceneDepth, MotionTex, PrevDepth, Resolve };
    inputs.sceneColor = SceneColor;
    inputs.historyColor = HistoryColor;
    inputs.historyConfidence = HistoryConfidence;
    inputs.clampSampler = LinearClamp;
#if KHAOZ_TEMPORAL_CHECKED
    inputs.currentVisibility = KeyShadowVisibility;
    inputs.previousVisibility = PreviousKeyShadowVisibility;
    inputs.previousJitter = VisibilityHistory.PreviousJitter;
#endif
    return inputs;
}

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

struct HistoryTargets
{
    float4 colour : SV_Target0;
    float4 state : SV_Target1;
};

[shader("fragment")]
HistoryTargets fragmentMain(FullscreenVaryings input)
{
    TemporalPixel p = temporalResolvePixel(historyInputs(), OpaqueColor, int2(input.position.xy));
    // Retain TEXCOORD0 in the native pixel signature for FXC's positional linkage.
#ifdef KHAOZ_TEMPORAL_MOTION_PROOF
    return { p.motionProof + float4(0.0, 0.0, 0.0, input.uv.x * 1.0e-30),
        float4(p.shimmer, p.clip, p.disocclusion, p.reactive) };
#else
#ifdef KHAOZ_TEMPORAL_PATH_PROOF
    return { temporalVisibilityExport(p, input.uv.x),
        float4(p.confidence, temporalStoreLock(p.stability, p.moved), p.drift, p.swing) };
#else
    return { float4(p.color, p.alpha + input.uv.x * 1.0e-30),
        float4(p.confidence, temporalStoreLock(p.stability, p.moved), p.drift, p.swing) };
#endif
#endif
}
