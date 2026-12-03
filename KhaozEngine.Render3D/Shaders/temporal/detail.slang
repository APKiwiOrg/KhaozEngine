import khaoz.fullscreen;
import khaoz.temporalParameters;
import khaoz.temporalAccumulate;
import khaoz.temporalResolve;
import khaoz.temporalDetail;

struct TemporalVisibilityHistoryParameters { float4 PreviousJitter; };

[[vk::binding(0, 0)]] Texture2D<float4> SceneColor;
[[vk::binding(1, 0)]] Texture2D<float4> OpaqueColor;
[[vk::binding(2, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(4, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(5, 0)]] Texture2D<float4> HistoryColor;
[[vk::binding(6, 0)]] Texture2D<float4> HistoryConfidence;
[[vk::binding(7, 0)]] SamplerState LinearClamp;
[[vk::binding(8, 0)]] ConstantBuffer<TemporalResolveParameters> Resolve;
[[vk::binding(9, 0)]] Texture2D<float4> KeyShadowVisibility;
[[vk::binding(10, 0)]] Texture2D<float4> PreviousKeyShadowVisibility;
[[vk::binding(11, 0)]] ConstantBuffer<TemporalVisibilityHistoryParameters> VisibilityHistory;

#ifdef KHAOZ_TEMPORAL_FINE_DEBUG
struct DebugParameters { float4 Mode; };
[[vk::binding(0, 1)]] ConstantBuffer<DebugParameters> DebugView;
[[vk::binding(0, 2)]] Texture2D<float4> DetailColor;
[[vk::binding(1, 2)]] Texture2D<float4> DetailClassification;
#else
[[vk::binding(0, 1)]] Texture2D<float4> DetailColor;
#if !defined(KHAOZ_TEMPORAL_FINE_CLASSIFY) && !defined(KHAOZ_TEMPORAL_FINE_CLASSIFY_EXPORT)
[[vk::binding(1, 1)]] Texture2D<float4> DetailClassification;
#endif
#endif

TemporalHistoryInputs historyInputs()
{
    TemporalHistoryInputs inputs;
    inputs.surface = { SceneDepth, MotionTex, PrevDepth, Resolve };
    inputs.sceneColor = SceneColor;
    inputs.historyColor = HistoryColor;
    inputs.historyConfidence = HistoryConfidence;
    inputs.clampSampler = LinearClamp;
    inputs.currentVisibility = KeyShadowVisibility;
    inputs.previousVisibility = PreviousKeyShadowVisibility;
    inputs.previousJitter = VisibilityHistory.PreviousJitter;
    return inputs;
}

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

TemporalFineHistory fineInputs()
{
    TemporalFineHistory fine;
    fine.color = DetailColor;
#if !defined(KHAOZ_TEMPORAL_FINE_CLASSIFY) && !defined(KHAOZ_TEMPORAL_FINE_CLASSIFY_EXPORT)
    fine.classification = DetailClassification;
#endif
    return fine;
}

#if defined(KHAOZ_TEMPORAL_FINE_CLASSIFY) || defined(KHAOZ_TEMPORAL_FINE_CLASSIFY_EXPORT)
struct ClassificationTargets
{
    float4 classification : SV_Target0;
#ifdef KHAOZ_TEMPORAL_FINE_STORE
    float4 depth : SV_Target1;
    float4 visibility : SV_Target2;
#endif
};

[shader("fragment")]
ClassificationTargets fragmentMain(FullscreenVaryings input)
{
    ClassificationTargets targets;
    int2 pixel = int2(input.position.xy);
#ifdef KHAOZ_TEMPORAL_FINE_STORE
    float ndc = SceneDepth.Load(int3(pixel, 0)).r;
    float2 motion = MotionTex.Load(int3(pixel, 0)).rg;
    float depth = temporalViewDepth(motion, ndc, Resolve.CurrentDepth);
    targets.depth = float4(depth + input.uv.x * 1.0e-30, 0.0, 0.0, 1.0);
    targets.visibility = detailStoreVisibility(KeyShadowVisibility, pixel);
#endif
    TemporalFinePixel detail;
    temporalResolvePixel(historyInputs(), OpaqueColor, pixel, fineInputs(), detail);
#ifdef KHAOZ_TEMPORAL_FINE_CLASSIFY_EXPORT
    targets.classification = detail.classification + float4(input.uv.x * 1.0e-30);
#else
    uint flags = uint(detail.classification.w);
    // Keep the fullscreen varying live for FXC linkage without moving the rounded R8 code.
    targets.classification = float4((float(detailDistrust(flags) | (flags & 32u)) + 0.25) / 255.0)
        + float4(input.uv.x * 1.0e-30);
#endif
    return targets;
}
#elif defined(KHAOZ_TEMPORAL_FINE_DEBUG) || defined(KHAOZ_TEMPORAL_FINE_PROBE)
TemporalPixel replayFine(TemporalHistoryInputs history, int2 pixel)
{
    TemporalFinePixel detail;
    return temporalResolvePixel(history, OpaqueColor, pixel, fineInputs(), detail);
}

#ifdef KHAOZ_TEMPORAL_FINE_DEBUG
[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
{
    TemporalHistoryInputs history = historyInputs();
    int2 size = temporalDisplaySize(history);
    int2 p = clamp(int2(float2(uv.x, 1.0 - uv.y) * float2(size)), int2(0), size - int2(1));
    TemporalPixel t = replayFine(history, p);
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
#else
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
            TemporalPixel t = replayFine(history, p);
            hits += float3(t.disocclusion >= 0.5 ? 1.0 : 0.0, t.reactive >= 0.5 ? 1.0 : 0.0, t.clip >= 0.5 ? 1.0 : 0.0);
        }
    }
    return float4(hits / 16.0, 1.0);
}
#endif
#elif defined(KHAOZ_TEMPORAL_MOTION_PROOF)
struct MotionTargets
{
    float4 decisions : SV_Target0;
    float4 flags : SV_Target1;
};

[shader("fragment")]
MotionTargets fragmentMain(FullscreenVaryings input)
{
    TemporalFinePixel detail;
    TemporalPixel p = temporalResolvePixel(historyInputs(), OpaqueColor, int2(input.position.xy), fineInputs(), detail);
    // A disjoint tag records Fine in the same channel as the shading veto.
    return { p.motionProof + float4(0.0, 0.0, 0.0, 2.0 * detail.transport.w + input.uv.x * 1.0e-30),
        float4(p.shimmer, p.clip, p.disocclusion, p.reactive) };
}
#else
struct DetailTargets
{
    float4 colour : SV_Target0;
    float4 state : SV_Target1;
    float4 child0 : SV_Target2;
    float4 child1 : SV_Target3;
    float4 child2 : SV_Target4;
    float4 child3 : SV_Target5;
#ifdef KHAOZ_TEMPORAL_FINE_TRANSPORT
    float4 transport : SV_Target6;
#endif
};

[shader("fragment")]
DetailTargets fragmentMain(FullscreenVaryings input)
{
    int2 pixel = int2(input.position.xy);
    TemporalFinePixel detail;
    TemporalPixel result = temporalResolvePixel(historyInputs(), OpaqueColor, pixel, fineInputs(), detail);
    DetailTargets targets;
#ifdef KHAOZ_TEMPORAL_FINE_MARKERS
    targets.colour = SceneColor.Load(int3(pixel, 0));
    if (input.uv.x < 0.0) targets.colour = float4(0.0);
#else
    // FXC needs TEXCOORD0 before SV_POSITION in the fullscreen fragment signature.
    targets.colour = float4(result.color, result.alpha + input.uv.x * 1.0e-30);
#endif
    detailChildren(targets.colour, detail, targets.child0, targets.child1, targets.child2, targets.child3);
    targets.state = float4(result.confidence, temporalStoreLock(result.stability, result.moved), result.drift, result.swing);
#ifdef KHAOZ_TEMPORAL_FINE_TRANSPORT
    targets.transport = detail.transport;
#endif
    return targets;
}
#endif
