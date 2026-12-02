import khaoz.aoGeometry;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float> DeviceDepth;
[[vk::binding(1, 0)]] Texture2D<float4> GeometryNormal;
[[vk::binding(2, 0)]] Texture2D<float4> Diffuse;
[[vk::binding(3, 0)]] SamplerState Point;
[[vk::binding(4, 0)]] ConstantBuffer<AoParameters> AoFrame;
[[vk::binding(5, 0)]] Texture2D<float> Occlusion;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    int2 pixel = int2(position.xy);
    float4 diffuse = diffuseAt(Diffuse, pixel);
    if (diffuse.a < 0.5 || all(diffuse.rgb == 0.0))
    {
        discard;
        return float4(0.0);
    }

    int2 fullSize = textureSize(DeviceDepth);
    float3 p = viewPosition(AoFrame.InverseProjection, pixel, depthAt(DeviceDepth, pixel), fullSize);
    float3 normal = viewNormal(AoFrame.View, GeometryNormal, pixel);
    int2 size = textureSize(Occlusion);
    float total = 0.0, sum = 0.0;

    // View-space plane distances keep sloped surfaces connected across the joint upsample.
    int2 halfPixel = pixel / 2;
    for (int y = -1; y <= 1; ++y)
    for (int x = -1; x <= 1; ++x)
    {
        int2 q = halfPixel + int2(x, y);
        if (any(q < 0) || any(q >= size)) continue;
        int2 guide = guidePixel(q, fullSize);
        float depth = depthAt(DeviceDepth, guide);
        if (!covered(Diffuse, guide, depth, AoFrame.Params.z)) continue;
        float3 delta = viewPosition(AoFrame.InverseProjection, guide, depth, fullSize) - p;
        float plane = clamp(1.0 - abs(dot(delta, normal)) / max(0.025, 0.12 * AoFrame.Params.x), 0.0, 1.0);
        float range = clamp(1.0 - length(delta) / AoFrame.Params.x, 0.0, 1.0);
        float alignment = max(0.0, dot(normal, viewNormal(AoFrame.View, GeometryNormal, guide)));
        float2 d = float2(guide - pixel);
        float w = exp2(-0.13 * dot(d, d)) * plane * plane * range * pow(alignment, 8.0);
        sum += w * Occlusion.Load(int3(q, 0));
        total += w;
    }
    // Isolated thin surfaces may have too few matched samples for a confident filter.
    float loss = sum / max(total, 0.1);
    return float4(diffuse.rgb * (AoFrame.Params.y * loss), 0.0);
}
