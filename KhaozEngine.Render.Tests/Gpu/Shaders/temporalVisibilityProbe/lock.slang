import khaoz.fullscreen;
import khaoz.temporalLockRelease;

struct LockParameters { float4 sizes; };

[[vk::binding(0, 0)]] Texture2D<float4> CaseValue;
[[vk::binding(1, 0)]] Texture2D<float4> CaseMotion;
[[vk::binding(2, 0)]] Texture2D<float4> CaseReactive;
[[vk::binding(3, 0)]] Texture2D<float4> CaseEdge;
[[vk::binding(4, 0)]] SamplerState LinearClamp;
[[vk::binding(5, 0)]] ConstantBuffer<LockParameters> Probe;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float fragmentMain(FullscreenVaryings input) : SV_Target0
{
    // Keep FXC's TEXCOORD0 input without perturbing the lock's stored zero bits.
    int3 texel = int3(int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0)), 0);
    float value = CaseValue.Load(texel).r;
    float motion = CaseMotion.Load(texel).r;
    float reactive = CaseReactive.Load(texel).r;
    float edge = CaseEdge.Load(texel).r;
#ifndef KHAOZ_TEMPORAL_UNHINTED_LOCK
    [branch]
#endif
    if (asuint(value) != 0u
        || (asuint(motion) & 0x7f800000u) == 0x7f800000u
        || (asuint(reactive) & 0x7f800000u) == 0x7f800000u
        || (asuint(edge) & 0x7f800000u) == 0x7f800000u)
        value = temporalReleaseLock(value, motion, reactive, edge, Probe.sizes.x);
    return value;
}
