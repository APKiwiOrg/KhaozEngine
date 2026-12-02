import khaoz.fullscreen;
import khaoz.temporalVisibility;

struct ReleaseParameters
{
    float4 currentDepth;
    float4 sizes;
    float4 jitter;
    float4 previousJitter;
    float4 site;
    float4 reference;
    float4 flags;
};

[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(2, 0)]] Texture2D<float4> PrevDepth;
[[vk::binding(3, 0)]] Texture2D<float4> KeyShadowVisibility;
[[vk::binding(4, 0)]] Texture2D<float4> PreviousKeyShadowVisibility;
[[vk::binding(5, 0)]] SamplerState LinearClamp;
[[vk::binding(6, 0)]] ConstantBuffer<ReleaseParameters> Probe;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float2 previousUv = Probe.site.zw;
    TemporalVisibilityRelease release = { TemporalVisibilityPath.Slow, TemporalVisibilityStatus.Invalid, 0.0, false };
    if (Probe.flags.x > 0.5 && Probe.flags.y < 0.5
        && all(previousUv >= float2(0.0)) && all(previousUv <= float2(1.0)))
    {
        TemporalVisibilitySite site = { Probe.site.xy, int2(Probe.reference.yz), int2(Probe.sizes.xy) - 1,
            previousUv, Probe.reference.x };
        TemporalVisibilityParameters parameters = { Probe.sizes.xy, Probe.jitter.xy,
            Probe.previousJitter.xy, Probe.currentDepth };
        release = temporalVisibilityReleaseChecked(site, parameters, 0u, MotionTex, SceneDepth,
            KeyShadowVisibility, PreviousKeyShadowVisibility, PrevDepth, LinearClamp);
    }
    // Keep TEXCOORD0 before SV_Position for FXC while the channel remains integral.
    int channel = int(input.position.x + input.uv.x * 1.0e-30);
    if (channel == 0) return release.signedChange;
    if (channel == 1) return release.status == TemporalVisibilityStatus.Computed ? 1.0 : 0.0;
    if (channel == 2) return release.released ? 1.0 : 0.0;
    float width = temporalVisibilityTextureSize(SceneDepth).x + temporalVisibilityTextureSize(MotionTex).x
        + temporalVisibilityTextureSize(PrevDepth).x + temporalVisibilityTextureSize(KeyShadowVisibility).x
        + temporalVisibilityTextureSize(PreviousKeyShadowVisibility).x;
    return (width + Probe.previousJitter.x) * 1.0e-30;
}
