import khaoz.fullscreen;
import khaoz.temporalAccumulate;
import khaoz.temporalDetail;

[[vk::binding(0, 0)]] Texture2D<float4> DetailColor;
[[vk::binding(1, 0)]] Texture2D<float4> Result;
[[vk::binding(2, 0)]] Texture2D<float4> Mean;
[[vk::binding(3, 0)]] Texture2D<float4> Transport;
[[vk::binding(4, 0)]] SamplerState LinearClamp;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

struct ChildTargets
{
    float4 child0 : SV_Target0;
    float4 child1 : SV_Target1;
    float4 child2 : SV_Target2;
    float4 child3 : SV_Target3;
};

[shader("fragment")]
ChildTargets fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0)
{
    float4 r = Result.Load(int3(0));
    TemporalFinePixel detail = {};
    detail.transport = Transport.Load(int3(0));
    detailMeanAt(DetailColor, LinearClamp, detail.transport.xy, float2(1.0), detail);
    detail.mean = Mean.Load(int3(0));
    ChildTargets targets;
    detailChildren(r, detail, targets.child0, targets.child1, targets.child2, targets.child3);
    // Keep FXC linkage without perturbing the exact halves written by the control.
    if (uv.x < 0.0) targets.child0 = float4(0.0);
    return targets;
}
