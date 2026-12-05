import coverage.pulling;
import khaoz.fullscreen;
import outline.mask;

struct OutlineDraw
{
    float4x4 ViewProj;
    float4x4 World;
    float4 Params;
    float4 RenderOrigin;
};

[[vk::binding(0, 0)]] ConstantBuffer<OutlineDraw> Draw;
[[vk::binding(0, 1)]] Texture2D<float4> Albedo;
[[vk::binding(1, 1)]] SamplerState Samp;
[[vk::binding(0, 2)]] ByteAddressBuffer CoverageCurrent;
[[vk::binding(1, 2)]] ByteAddressBuffer CoverageStatic;
[[vk::binding(2, 2)]] ConstantBuffer<CoverageDrawParameters> CoverageDraw;
[[vk::binding(3, 2)]] ByteAddressBuffer CoveragePrevious;

[shader("vertex")]
MaskVaryings vertexMain(uint vertexId : SV_VertexID)
{
    uint index = coverageIndex(CoverageStatic, CoverageDraw.Header.z, proceduralVertexIndex(vertexId));
    float4 local = float4(coveragePosition(CoverageCurrent, CoverageDraw.Header.x, index), 1.0);
    float4 world = coverageTransform(Draw.World, local);
    uint address = CoverageDraw.Header.x * 4u + index * 64u;

    MaskVaryings output;
    output.uv = asfloat(CoverageCurrent.Load2(address + 40u));
    output.worldPosition = world.xyz + Draw.RenderOrigin.xyz;
    output.position = coverageTransform(Draw.ViewProj, world);
    return output;
}

[shader("fragment")]
float fullMask([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
{
    float alpha = Albedo.Sample(Samp, uv).a;
    if (Draw.Params.x > 0.0 && alpha < Draw.Params.x)
    {
        discard;
        return 0.0;
    }
    return 1.0;
}

[shader("fragment")]
VisibleMaskTargets visibleMask(MaskVaryings input)
{
    VisibleMaskTargets rejected = {};
    float depthSlope = fwidth(input.position.z);
    float alpha = Albedo.Sample(Samp, input.uv).a;
    if (Draw.Params.x > 0.0 && alpha < Draw.Params.x)
    {
        discard;
        return rejected;
    }
    if (!survivesOutlineDissolve(Draw.Params.y, Draw.Params.z, input.worldPosition))
    {
        discard;
        return rejected;
    }
    return visibleMaskTargets(input.position.z, depthSlope);
}
