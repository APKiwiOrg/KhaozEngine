import khaoz.atmosphere;
import khaoz.watercolumn;
import khaoz.waterfragment;
import khaoz.watergeometry;
import khaoz.wateroptics;
import khaoz.waterparameters;

[[vk::binding(0, 0)]] Texture2D<float4> BathyTex;
[[vk::binding(1, 0)]] SamplerState BathySamp;
[[vk::binding(2, 0)]] Texture2DArray<float4> OceanMap;
[[vk::binding(3, 0)]] SamplerState OceanSamp;
// Texel loads keep the depth, optics and copied-colour reads exact. The sampler slots preserve the surface ABI.
[[vk::binding(4, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(5, 0)]] SamplerState Samp;
[[vk::binding(6, 0)]] ConstantBuffer<WaterParameters> Water;
[[vk::binding(7, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(8, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(9, 0)]] SamplerState AtmoSkySampler;
[[vk::binding(10, 0)]] Texture2D<float4> OpticsTex;
[[vk::binding(11, 0)]] SamplerState OpticsSamp;
[[vk::binding(12, 0)]] Texture2D<float4> ColumnShadowAtlas;
[[vk::binding(13, 0)]] SamplerState ColumnShadowSampler;
[[vk::binding(14, 0)]] ConstantBuffer<WaterColumnFrame> WaterLitFrame;
[[vk::binding(15, 0)]] Texture2D<float4> ColumnSceneColor;
[[vk::binding(16, 0)]] SamplerState ColumnColorSampler;

struct BoundedTransform
{
    float4x4 LocalToRender;
    float4x4 RenderToLocal;
};

[[vk::binding(0, 1)]] ConstantBuffer<BoundedTransform> BoundedWaterTransform;
[[vk::binding(1, 1)]] ByteAddressBuffer BoundedWaterDomain;

float boundedCross(float2 a, float2 b, float2 p)
{
    return (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
}

bool containsOriginalDomain(float3 renderPosition)
{
    float2 p = mul(BoundedWaterTransform.RenderToLocal, float4(renderPosition, 1.0)).xz;
    uint count = uint(asfloat(BoundedWaterDomain.Load(4u)));
    for (uint i = 0; i < count; ++i)
    {
        uint offset = 16u + i * 48u;
        float2 a = asfloat(BoundedWaterDomain.Load2(offset));
        float2 b = asfloat(BoundedWaterDomain.Load2(offset + 16u));
        float2 c = asfloat(BoundedWaterDomain.Load2(offset + 32u));
        float3 sides = float3(boundedCross(a, b, p), boundedCross(b, c, p), boundedCross(c, a, p));
        if (all(sides >= 0.0) || all(sides <= 0.0)) return true;
    }
    return false;
}

[shader("vertex")]
WaterVaryings boundedVertex(SurfaceVertex input)
{
    float3 renderPosition = mul(BoundedWaterTransform.LocalToRender, float4(input.position, 1.0)).xyz;
    WaterVaryings output;
    output.vWorldPos = waterVertexTap(Water, BathyTex, BathySamp, OceanMap, OceanSamp,
        renderPosition, 0.0, output.vRefXz, output.vFocusRot);
    output.position = mul(Water.ViewProj, float4(output.vWorldPos, 1.0));
    return output;
}

[shader("fragment")]
float4 boundedFragment(WaterVaryings input) : SV_Target0
{
    WaterFragmentInputs data = prepareWaterFragment(Water, BathyTex, BathySamp, OceanMap, OceanSamp, DepthTex, input);
    float bedDepth = opticalBedDepth(Water, OpticsTex, data.world, data.legacyDepth);
    WaterSurfaceFrame frame = prepareWaterSurfaceFrame(Water, Atmosphere, AtmoSkyView, AtmoSkySampler, data);
    WaterSurfaceLighting lighting = waterSurfaceLighting(Water, BathyTex, BathySamp, data, bedDepth, frame);
    if (Water.ColumnExtinction.w > 0.5)
    {
        if (!containsOriginalDomain(data.world))
        {
            discard;
            return float4(0.0);
        }
        return waterColumnOutput(Water, WaterLitFrame, Atmosphere, AtmoSkyView, AtmoSkySampler,
            ColumnShadowAtlas, ColumnShadowSampler, ColumnSceneColor, data, lighting);
    }

    float4 surface;
    if (!tryWaterSurfaceOutput(Water, Atmosphere, AtmoSkyView, AtmoSkySampler, data.world, bedDepth, lighting, surface))
    {
        discard;
        return float4(0.0);
    }
    if (!containsOriginalDomain(data.world))
    {
        discard;
        return float4(0.0);
    }
    return surface;
}
