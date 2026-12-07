import temporalVisibilityProbe.referenceFullscreen;

[[vk::binding(0, 0)]] Texture2D<float4> CaseValue;
[[vk::binding(1, 0)]] Texture2D<float4> CaseMotion;
[[vk::binding(2, 0)]] Texture2D<float4> CaseReactive;
[[vk::binding(3, 0)]] Texture2D<float4> CaseEdge;
[[vk::binding(4, 0)]] SamplerState LinearClamp;

[shader("vertex")]
ReferenceFullscreenVaryings vertexMain(uint vertexId : SV_VertexID)
{
    return referenceFullscreenTriangle(vertexId);
}

float releaseLock(float value, float motion, float reactive, float edge)
{
    __target_switch
    {
    case metal:
        // SPIRV-Cross expresses the frozen NoContraction operations as separate FMAs on Metal.
        float motionKeep = fma(-1.0, clamp(fma(-1.0, 1.0, motion) / 3.0, 0.0, 1.0), 1.0);
        float reactiveKeep = fma(-1.0, clamp(fma(reactive, 2.0, 0.0), 0.0, 1.0), 1.0);
        float edgeKeep = fma(-1.0, clamp(fma(edge, 1.0, 0.0), 0.0, 1.0), 1.0);
        float keep = fma(fma(motionKeep, reactiveKeep, 0.0), edgeKeep, 0.0);
        return fma(value, keep, 0.0);
    default:
        precise float motionRelease = clamp((motion - 1.0) / (4.0 - 1.0), 0.0, 1.0);
        precise float result = value * ((1.0 - motionRelease) * (1.0 - clamp(reactive * 2.0, 0.0, 1.0))
            * (1.0 - clamp(edge * 1.0, 0.0, 1.0)));
        return result;
    }
}

[shader("fragment")]
float fragmentMain(ReferenceFullscreenVaryings input) : SV_Target0
{
    int3 texel = int3(referenceFullscreenPixel(input), 0);
    float value = CaseValue.Load(texel).r;
    float motion = CaseMotion.Load(texel).r;
    float reactive = CaseReactive.Load(texel).r;
    float edge = CaseEdge.Load(texel).r;
    return releaseLock(value, motion, reactive, edge);
}
