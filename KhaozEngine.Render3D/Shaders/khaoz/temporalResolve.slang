module "khaoz.temporalResolve";

import khaoz.temporalParameters;
import khaoz.temporalSurface;
import khaoz.temporalPrecision;
import khaoz.temporalVisibility;
import khaoz.temporalAccumulate;
#ifdef KHAOZ_TEMPORAL_FINE
import khaoz.temporalDetail;
#endif

public TemporalPixel temporalResolvePixel(TemporalHistoryInputs inputs, Texture2D<float4> opaqueTexture, int2 displayPixel
#ifdef KHAOZ_TEMPORAL_FINE
    , TemporalFineHistory fine, out TemporalFinePixel detail
#endif
    )
{
    float2 uv;
    int2 maxTexel;
    int2 centreTexel;
    temporalPixelSite(inputs, displayPixel, uv, maxTexel, centreTexel);
#ifdef KHAOZ_TEMPORAL_FINE_VALIDITY
    if (!(inputs.surface.resolve.Jitter.w > 0.5))
    {
        detail = {};
        detail.classification.w = 1.0;
        return {};
    }
    float closestDepth = 2.0 * BackgroundLinearDepth;
    int2 closestTexel = centreTexel;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 texel = temporalNeighbourTexel(centreTexel, x, y, maxTexel);
            float depth = temporalViewDepth(inputs.surface.motion.Load(int3(texel, 0)).rg,
                inputs.surface.sceneDepth.Load(int3(texel, 0)).r, inputs.surface.resolve.CurrentDepth);
            temporalDilate(texel, depth, closestDepth, closestTexel);
        }
    TemporalSurface surface = temporalPrepareSurface(inputs.surface, centreTexel, closestTexel, closestDepth, maxTexel, 0u);
    return temporalAccumulatePixel(inputs, uv, centreTexel, maxTexel, temporalNeighbourhood(), {}, false, surface,
        fine, displayPixel, detail);
#else
    TemporalKernels kernels = temporalKernels(inputs, uv, centreTexel, maxTexel);
    TemporalNeighbourhood neighbourhood = temporalNeighbourhood();
    float closestDepth = 2.0 * BackgroundLinearDepth;
    int2 closestTexel = centreTexel;
    TemporalAccumulationScalar lumas[9];

    float centreViewDepth = temporalViewDepth(inputs.surface.motion.Load(int3(centreTexel, 0)).rg, inputs.surface.sceneDepth.Load(int3(centreTexel, 0)).r, inputs.surface.resolve.CurrentDepth);
    uint visibilityAccepted = 0u;

    int2 nextTexel = temporalFirstTexel(centreTexel, maxTexel);
    float4 nextScene = inputs.sceneColor.Load(int3(nextTexel, 0));
    float2 nextMotion = inputs.surface.motion.Load(int3(nextTexel, 0)).rg;
    float nextDepth = inputs.surface.sceneDepth.Load(int3(nextTexel, 0)).r;
    float3 nextOpaque = opaqueTexture.Load(int3(nextTexel, 0)).rgb;
    for (int y = -1; y <= 1; y++)
    {
        for (int x = -1; x <= 1; x++)
        {
            int2 texel = nextTexel;
            float4 sceneColor = nextScene;
            float2 motion = nextMotion;
            float ndcDepth = nextDepth;
            float3 opaqueColor = nextOpaque;
            nextTexel = temporalNextTexel(centreTexel, x, y, maxTexel);
            nextScene = inputs.sceneColor.Load(int3(nextTexel, 0));
            nextMotion = inputs.surface.motion.Load(int3(nextTexel, 0)).rg;
            nextDepth = inputs.surface.sceneDepth.Load(int3(nextTexel, 0)).r;
            nextOpaque = opaqueTexture.Load(int3(nextTexel, 0)).rgb;
            float3 weightedColor = temporalWeighted(sceneColor.rgb);
            float4 prepared = temporalPrepared(rgbToYCoCg(weightedColor),
                temporalReactiveDifference(weightedColor, opaqueColor));
            lumas[(y + 1) * 3 + (x + 1)] = TemporalAccumulationScalar(prepared.x);
            temporalGather(neighbourhood, kernels, x + 1, y + 1, TemporalAccumulationVector(prepared.xyz), TemporalAccumulationScalar(sceneColor.a),
                TemporalAccumulationScalar(prepared.w));
            float viewDepth = temporalViewDepth(motion, ndcDepth, inputs.surface.resolve.CurrentDepth);
            temporalDilate(texel, viewDepth, closestDepth, closestTexel);
            visibilityAccepted |= temporalVisibilityCurrentBit(viewDepth, centreViewDepth, uint((y + 1) * 3 + (x + 1)));
        }
    }

    TemporalSurface surface = temporalPrepareSurface(inputs.surface, centreTexel, closestTexel, closestDepth, maxTexel, temporalVisibilityCurrentMask(visibilityAccepted, centreViewDepth));
    bool ridge = temporalRidge(lumas[0], lumas[1], lumas[2], lumas[3], lumas[4], lumas[5], lumas[6], lumas[7],
        lumas[8]);
    return temporalAccumulatePixel(inputs, uv, centreTexel, maxTexel, neighbourhood, kernels, ridge, surface
#ifdef KHAOZ_TEMPORAL_FINE
        , fine, displayPixel, detail
#endif
    );
#endif
}
