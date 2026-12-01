import khaoz.fullscreen;
import khaoz.temporalLockRelease;
import khaoz.temporalPrecision;
import khaoz.temporalVisibility;

struct Inputs
{
    float4 testValues;
    float4 dimensions;
};

[[vk::binding(0, 0)]] ConstantBuffer<Inputs> Probe;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return fullscreenTriangle(vertexId);
}

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float4 values = Probe.testValues;
    float width = Probe.dimensions.x;
    float lock = temporalReleaseLock(values.x, values.y, values.z, values.w, width);
    TemporalAccumulationScalar moment = TemporalAccumulationScalar(values.x) * TemporalAccumulationScalar(values.y);
    bool binade = temporalVisibilitySlowForBinade(int(Probe.dimensions.y), Probe.dimensions.z);
    return float4(lock, temporalHalf(values.w), float(moment), binade ? 1.0 : input.uv.x * 1.0e-30);
}
