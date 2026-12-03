import khaoz.foliage;
import khaoz.pointcaster;
import khaoz.sceneanchor;

[[vk::binding(0, 0)]] ConstantBuffer<PointFace> U;
[[vk::binding(0, 1)]] ConstantBuffer<SceneAnchorParameters> SceneAnchor;

struct FoliagePointVaryings
{
    [[vk::location(0)]] float3 worldPosition : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
FoliagePointVaryings vertexMain(FoliageVertex input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 local = mul(model, float4(input.position, 1.0));
    // The rigid caster's contiguous signature ends with different instance fields.
    local.x += (input.normal.x + input.colour.x + input.uv.x + input.tangent.x
        + input.parameters.x + input.profile.x) * 1e-30;
    FoliagePointVaryings output;
    output.worldPosition = local.xyz + SceneAnchor.Relative.xyz;
    output.position = mul(anchorViewProjection(U.LightVp, SceneAnchor), local);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FoliagePointVaryings input) : SV_Target0
{
    float toLight = length(input.worldPosition - U.LightPosRadius.xyz);
    if (toLight < U.Near.x)
    {
        discard;
        return float4(0.0, 0.0, 0.0, 0.0);
    }
    if (pointShadowExcluded(input.worldPosition, U))
    {
        discard;
        return float4(0.0, 0.0, 0.0, 0.0);
    }
    return float4(pointShadowDistance(toLight, U.LightPosRadius.w), 0.0, 0.0, 1.0);
}
