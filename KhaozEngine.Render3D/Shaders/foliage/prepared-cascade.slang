import khaoz.foliage;
import khaoz.foliagecaster;
import khaoz.sceneanchor;
import khaoz.shadowcaster;

[[vk::binding(0, 0)]] ConstantBuffer<FoliageCascadeFrame> U;
[[vk::binding(0, 1)]] ConstantBuffer<FoliageFrame> Foliage;
#if defined(KHAOZ_CUTOUT)
[[vk::binding(0, 2)]] Texture2D<float4> Albedo;
[[vk::binding(1, 2)]] SamplerState Samp;
#endif
[[vk::binding(0, 3)]] ConstantBuffer<SceneAnchorParameters> SceneAnchor;

[shader("vertex")]
FoliageCascadeVaryings vertexMain(FoliageVertex input)
{
    return projectFoliageCaster(input, Foliage, float3(0.0, 0.0, 0.0), SceneAnchor.Absolute.xz,
        anchorViewProjection(U.LightViewProj, SceneAnchor), anchorViewProjection(U.CameraViewProj, SceneAnchor));
}

[shader("fragment")]
float4 fragmentMain(FoliageCascadeVaryings input) : SV_Target0
{
#if defined(KHAOZ_CUTOUT)
    // Implicit LOD needs the quad before the varying cutoff can discard a lane.
    float alpha = Albedo.Sample(Samp, input.uv).a;
    if (rejectsFoliageCutout(input.cutoff, alpha))
    {
        discard;
        return float4(0.0, 0.0, 0.0, 0.0);
    }
#endif
    return writeCascadeDepth(input.lightDepth);
}
