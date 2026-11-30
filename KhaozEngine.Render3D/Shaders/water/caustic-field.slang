import khaoz.fullscreen;
import khaoz.watercaustics;
import khaoz.waterwaves;

[[vk::binding(0, 0)]] ConstantBuffer<CausticBodyParameters> CausticBody;

struct FieldVaryings
{
    [[vk::location(0)]] float2 lattice : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
FieldVaryings vertexMain(uint vertexId : SV_VertexID)
{
    float cell = CausticBody.CausticWindow.w;
    float2 windowMin = CausticBody.CausticWindow.xy;
    float2 low = max(CausticBody.CausticRect.xy - cell, windowMin);
    float2 high = min(CausticBody.CausticRect.zw + cell, windowMin + 1.0 / CausticBody.CausticWindow.z);
    float2 position = lerp(low, high, causticQuadCorner(proceduralVertexIndex(vertexId)));
    FieldVaryings output;
    output.lattice = (position - windowMin) / cell;
    output.position = causticClip((output.lattice + 0.5) / CausticFieldTexels, CausticBody.CausticAtlas);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FieldVaryings input) : SV_Target0
{
    float cell = CausticBody.CausticWindow.w;
    float time = CausticBody.WaveParams.w;
    float2 relative = CausticBody.CausticWindow.xy + input.lattice * cell;
    float2 absolute = relative + CausticBody.RenderOrigin.xz;

    float3 offset, swellNormal;
    float fold;
    gerstnerEvaluate(absolute, time, CausticBody.SwellParams, CausticBody.SwellShape, offset, swellNormal, fold);
    float3 slope = waterSlope(absolute + offset.xz, time, CausticBody.WaveParams.x, CausticBody.WaveParams.y,
        CausticBody.DetailParams.x, 1.0, cell, CausticBody.FootprintParams.x, CausticBody.RippleSpectrum);
    float3 ripple = slopeToNormal(slope.x, slope.y, CausticBody.WaveParams.z);
    float3 normal = normalize(float3(swellNormal.x + ripple.x, swellNormal.y, swellNormal.z + ripple.z));
    float3 stillRay = CausticBody.StillRay.xyz;
    return float4(offset.xz + stillRay.xz * offset.y / -stillRay.y, normal.xz / normal.y);
}
