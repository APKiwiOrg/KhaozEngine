import khaoz.fullscreen;
import khaoz.temporalVisibility;

struct ProbeUniforms
{
    float4 currentDepth;
    float4 sizes;
    float4 jitter;
    float4 previousJitter;
    float4 seed;
};

[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(2, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(3, 0)]] Texture2D<float4> KeyShadowVisibility;
[[vk::binding(4, 0)]] Texture2D<float4> PreviousKeyShadowVisibility;
[[vk::binding(5, 0)]] SamplerState LinearClamp;
[[vk::binding(6, 0)]] ConstantBuffer<ProbeUniforms> Probe;
[[vk::binding(7, 0)]] Texture2D<float4> CaseUvX;
[[vk::binding(8, 0)]] Texture2D<float4> CaseUvY;
[[vk::binding(9, 0)]] Texture2D<float4> CasePreviousUvX;
[[vk::binding(10, 0)]] Texture2D<float4> CasePreviousUvY;
[[vk::binding(11, 0)]] Texture2D<float4> CaseCentre;
[[vk::binding(12, 0)]] Texture2D<float4> CaseExpectedDepth;

struct Result
{
    [[vk::location(0)]] float flags : SV_Target0;
    [[vk::location(1)]] float change : SV_Target1;
};

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

float viewDepth(int2 at)
{
    return temporalVisibilityViewDepth(MotionTex.Load(int3(at, 0)).rg, SceneDepth.Load(int3(at, 0)).r,
        Probe.currentDepth);
}

uint currentMask(TemporalVisibilitySite site)
{
    float centre = viewDepth(site.centre);
    uint accepted = 0u;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 at = clamp(site.centre + int2(x, y), int2(0), site.last);
            accepted |= temporalVisibilityCurrentBit(viewDepth(at), centre, uint((y + 1) * 3 + x + 1));
        }
    return temporalVisibilityCurrentMask(accepted, centre);
}


[shader("fragment")]
Result fragmentMain(FullscreenVaryings input)
{
    // Keep TEXCOORD0 before SV_Position in the FXC input.
    int3 pixel = int3(int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0)), 0);
    int packed = int(CaseCentre.Load(pixel).r);
    TemporalVisibilitySite site;
    site.uv = float2(CaseUvX.Load(pixel).r, CaseUvY.Load(pixel).r);
    site.previousUv = float2(CasePreviousUvX.Load(pixel).r, CasePreviousUvY.Load(pixel).r);
    site.centre = int2(packed % 4096, packed / 4096);
    site.last = int2(Probe.sizes.xy) - 1;
    site.expectedDepth = CaseExpectedDepth.Load(pixel).r;
    TemporalVisibilityParameters parameters;
    parameters.size = Probe.sizes.xy;
    parameters.jitter = Probe.jitter.xy;
    parameters.previousJitter = Probe.previousJitter.xy;
    parameters.currentDepth = Probe.currentDepth;
    TemporalVisibilityRelease release = temporalVisibilityReleaseChecked(site, parameters, currentMask(site),
        MotionTex, SceneDepth, KeyShadowVisibility, PreviousKeyShadowVisibility, PrevDepth, LinearClamp);

    uint flags = release.status == TemporalVisibilityStatus.Computed ? 1u : 0u;
    if (release.released) flags |= 2u;
    if (release.path == TemporalVisibilityPath.Fast) flags |= 4u;
    else flags |= 8u;
    if (release.status == TemporalVisibilityStatus.RangeSkipped) flags |= 16u;
    if (release.path == TemporalVisibilityPath.SlowBinade) flags |= 32u;
    return { float(flags), release.signedChange };
}
