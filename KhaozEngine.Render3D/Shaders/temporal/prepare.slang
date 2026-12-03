import khaoz.fullscreen;
import khaoz.temporalParameters;
import khaoz.temporalSurface;
import khaoz.temporalPrecision;
import khaoz.temporalVisibility;

[[vk::binding(0, 0)]] Texture2D<float4> SceneColor;
[[vk::binding(1, 0)]] Texture2D<float4> OpaqueColor;
[[vk::binding(2, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(3, 0)]] Texture2D<float4> MotionTex;
// Keep the existing sampler slot in the pass layout even though every read is a texel load.
[[vk::binding(4, 0)]] SamplerState LinearClamp;
[[vk::binding(5, 0)]] ConstantBuffer<TemporalResolveParameters> Resolve;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

struct PrepareTargets
{
    float4 prepared : SV_Target0;
    float4 surface : SV_Target1;
    float4 expected : SV_Target2;
    float4 edge : SV_Target3;
    float4 depth : SV_Target4;
};

[shader("fragment")]
PrepareTargets fragmentMain(FullscreenVaryings input)
{
    TemporalSurfaceInputs inputs = { SceneDepth, MotionTex, SceneDepth, Resolve };
    PrepareTargets targets;
    int2 maxTexel = int2(inputs.resolve.Sizes.xy) - int2(1);
    int2 texel = clamp(int2(input.position.xy), int2(0), maxTexel);
    float3 weightedColor = temporalWeighted(SceneColor.Load(int3(texel, 0)).rgb);
    float3 ycc = rgbToYCoCg(weightedColor);
    float reactiveDifference = temporalReactiveDifference(weightedColor,
        OpaqueColor.Load(int3(texel, 0)).rgb);
    float closestDepth = 2.0 * BackgroundLinearDepth;
    int2 closestTexel = texel;

    float viewDepth = temporalViewDepth(MotionTex.Load(int3(texel, 0)).rg,
        SceneDepth.Load(int3(texel, 0)).r, Resolve.CurrentDepth);
    uint visibilityAccepted = 0u;
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            int2 at = temporalNeighbourTexel(texel, x, y, maxTexel);
            float depth = temporalViewDepth(MotionTex.Load(int3(at, 0)).rg,
                SceneDepth.Load(int3(at, 0)).r, Resolve.CurrentDepth);
            temporalDilate(at, depth, closestDepth, closestTexel);
            visibilityAccepted |= temporalVisibilityCurrentBit(depth, viewDepth, uint((y + 1) * 3 + (x + 1)));
        }
    }
    TemporalSurface surface = temporalPrepareSurface(inputs, texel, closestTexel, closestDepth, maxTexel,
        temporalVisibilityCurrentMask(visibilityAccepted, viewDepth));
    targets.prepared = temporalPrepared(ycc, reactiveDifference);
    targets.surface = temporalStoreSurface(surface);
    targets.expected = float4(surface.expectedDepth, 0.0, 0.0, 1.0);
    targets.edge = float4(surface.edgeMotion, 0.0, 0.0, 1.0);
    // Retain TEXCOORD0 in the native pixel signature for FXC's positional linkage.
    targets.depth = float4(viewDepth + input.uv.x * 1.0e-30, 0.0, 0.0, 1.0);
    return targets;
}
