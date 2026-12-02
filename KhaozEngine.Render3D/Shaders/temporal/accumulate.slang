import khaoz.fullscreen;
import khaoz.temporalParameters;
import khaoz.temporalSurface;
import khaoz.temporalPrecision;
import khaoz.temporalAccumulate;

#ifndef KHAOZ_TEMPORAL_CHECKED
#define KHAOZ_TEMPORAL_CHECKED 0
#endif

#if KHAOZ_TEMPORAL_CHECKED
struct TemporalVisibilityHistoryParameters { float4 PreviousJitter; };
#endif

[[vk::binding(0, 0)]] Texture2D<float4> SceneColor;
[[vk::binding(1, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(2, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(3, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(4, 0)]] Texture2D<float4> HistoryColor;
[[vk::binding(5, 0)]] Texture2D<float4> HistoryConfidence;
[[vk::binding(6, 0)]] Texture2D<float4> PreparedColour;
[[vk::binding(7, 0)]] Texture2D<float4> PreparedSurface;
[[vk::binding(8, 0)]] Texture2D<float4> PreparedExpected;
[[vk::binding(9, 0)]] Texture2D<float4> PreparedEdge;
[[vk::binding(10, 0)]] SamplerState LinearClamp;
[[vk::binding(11, 0)]] ConstantBuffer<TemporalResolveParameters> Resolve;
#if KHAOZ_TEMPORAL_CHECKED
[[vk::binding(12, 0)]] Texture2D<float4> KeyShadowVisibility;
[[vk::binding(13, 0)]] Texture2D<float4> PreviousKeyShadowVisibility;
[[vk::binding(14, 0)]] ConstantBuffer<TemporalVisibilityHistoryParameters> VisibilityHistory;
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

TemporalPixel temporalSplitPixel(TemporalHistoryInputs inputs, int2 displayPixel)
{
    float2 uv;
    int2 maxTexel;
    int2 centreTexel;
    temporalPixelSite(inputs, displayPixel, uv, maxTexel, centreTexel);
    TemporalKernels kernels = temporalKernels(inputs, uv, centreTexel, maxTexel);
    TemporalNeighbourhood neighbourhood = temporalNeighbourhood();
    TemporalAccumulationScalar lumas[9];

    int2 nextTexel = temporalFirstTexel(centreTexel, maxTexel);
    TemporalAccumulationColour nextPrepared = TemporalAccumulationColour(PreparedColour.Load(int3(nextTexel, 0)));
    TemporalAccumulationScalar nextAlpha = TemporalAccumulationScalar(SceneColor.Load(int3(nextTexel, 0)).a);
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            TemporalAccumulationColour prepared = nextPrepared;
            TemporalAccumulationScalar alpha = nextAlpha;
            nextTexel = temporalNextTexel(centreTexel, x, y, maxTexel);
            nextPrepared = TemporalAccumulationColour(PreparedColour.Load(int3(nextTexel, 0)));
            nextAlpha = TemporalAccumulationScalar(SceneColor.Load(int3(nextTexel, 0)).a);
            lumas[(y + 1) * 3 + (x + 1)] = prepared.x;
            temporalGather(neighbourhood, kernels, x + 1, y + 1, prepared.xyz, alpha, prepared.w);
        }
    }

    TemporalSurface surface = temporalStoredSurface(
        PreparedSurface.Load(int3(centreTexel, 0)),
        PreparedExpected.Load(int3(centreTexel, 0)).r,
        PreparedEdge.Load(int3(centreTexel, 0)).r);
    bool ridge = temporalRidge(lumas[0], lumas[1], lumas[2], lumas[3], lumas[4], lumas[5], lumas[6], lumas[7],
        lumas[8]);
    return temporalAccumulatePixel(inputs, uv, centreTexel, maxTexel, neighbourhood, kernels, ridge, surface);
}

struct HistoryTargets
{
    float4 colour : SV_Target0;
    float4 state : SV_Target1;
};

[shader("fragment")]
HistoryTargets fragmentMain(FullscreenVaryings input)
{
    TemporalPixel p = temporalSplitPixel(historyInputs(), int2(input.position.xy));
    // Retain TEXCOORD0 in the native pixel signature for FXC's positional linkage.
#ifdef KHAOZ_TEMPORAL_PATH_PROOF
    return { temporalVisibilityExport(p, input.uv.x),
        float4(p.confidence, temporalStoreLock(p.stability, p.moved), p.drift, p.swing) };
#else
    return { float4(p.color, p.alpha + input.uv.x * 1.0e-30),
        float4(p.confidence, temporalStoreLock(p.stability, p.moved), p.drift, p.swing) };
#endif
}
