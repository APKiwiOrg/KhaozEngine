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

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
{
    TemporalHistoryInputs history = historyInputs();
    int2 size = temporalDisplaySize(history);
    float2 cell = floor(float2(uv.x, 1.0 - uv.y) * float2(32.0, 18.0));
    float3 hits = float3(0.0);
    for (int sy = 0; sy < 4; sy++)
    {
        for (int sx = 0; sx < 4; sx++)
        {
            float2 at = (cell + (float2(float(sx), float(sy)) + 0.5) / 4.0) / float2(32.0, 18.0);
            int2 p = clamp(int2(at * float2(size)), int2(0), size - int2(1));
            TemporalPixel t = temporalResolvePixel(history, OpaqueColor, p);
            hits += float3(t.disocclusion >= 0.5 ? 1.0 : 0.0, t.reactive >= 0.5 ? 1.0 : 0.0, t.clip >= 0.5 ? 1.0 : 0.0);
        }
    }
    return float4(hits / 16.0, 1.0);
}
