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

struct DebugParameters { float4 Mode; };
[[vk::binding(0, 1)]] ConstantBuffer<DebugParameters> DebugView;

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
{
    TemporalHistoryInputs history = historyInputs();
    int2 size = temporalDisplaySize(history);
    int2 p = clamp(int2(float2(uv.x, 1.0 - uv.y) * float2(size)), int2(0), size - int2(1));
    TemporalPixel t = temporalResolvePixel(history, OpaqueColor, p);
    float l = dot(max(t.color, float3(0.0)), float3(0.2126, 0.7152, 0.0722));
    float3 context = float3(0.35 * l / (1.0 + l));
    int mode = int(DebugView.Mode.x + 0.5);
    float3 c = context;
    if (mode == 2)
    {
        c = float3(clamp(t.confidence, 0.0, 1.0));
        if (t.stability >= 0.5) c = lerp(c, float3(0.1, 0.95, 0.25), 0.6);
    } else if (mode == 3)
    {
        c = t.disocclusion >= 0.5 ? float3(1.0, 0.1, 0.1) : context;
    } else if (mode == 4)
    {
        c = lerp(context, float3(1.0, 0.85, 0.1), clamp(t.reactive, 0.0, 1.0));
    } else if (mode == 5)
    {
        c = lerp(context, float3(0.15, 0.55, 1.0), clamp(t.shimmer, 0.0, 1.0));
    }
    return float4(c, 1.0);
}
