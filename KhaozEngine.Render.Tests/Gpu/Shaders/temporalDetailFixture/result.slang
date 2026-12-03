import khaoz.fullscreen;
import khaoz.temporalDetail;

[[vk::binding(0, 0)]] Texture2D<float4> Input;
[[vk::binding(1, 0)]] SamplerState LinearClamp;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

struct ResultTargets
{
    float4 raw : SV_Target0;
    float4 rounded : SV_Target1;
};

[shader("fragment")]
ResultTargets fragmentMain(FullscreenVaryings input)
{
    float4 value = Input.Load(int3(int2(input.position.xy), 0));
    // Keep FXC linkage while both half conversions receive the same representable input.
    return { value + float4(input.uv.x * 1.0e-30), detailStoredResult(value) };
}
