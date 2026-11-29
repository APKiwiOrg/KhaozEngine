import khaoz.aoGeometry;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] Texture2D<float> DeviceDepth;
[[vk::binding(1, 0)]] Texture2D<float4> GeometryNormal;
[[vk::binding(2, 0)]] Texture2D<float4> Diffuse;
// Integer loads bypass the sampler, which remains part of the fullscreen layout.
[[vk::binding(3, 0)]] SamplerState Point;
[[vk::binding(4, 0)]] ConstantBuffer<AoParameters> AoFrame;

static const float HalfPi = 1.57079632679;

float arc(float normalAngle, float horizon)
{
    return (cos(normalAngle) + 2.0 * horizon * sin(normalAngle) - cos(2.0 * horizon - normalAngle)) * 0.25;
}

float horizon(int2 pixel, int2 fullSize, float3 center, float3 normal, float3 toEye, float2 ray, float pixels)
{
    float cosine = -1.0;
    int2 previous = pixel;
    for (int step = 1; step <= 4; ++step)
    {
        // Quadratic spacing keeps contact samples close while still reaching the outer radius.
        float t = float(step) * 0.25;
        int2 q = pixel + int2(round(ray * max(float(step), pixels * t * t)));
        if (any(q < 0) || any(q >= fullSize)) break;
        if (all(pixel == q) || all(previous == q)) continue;
        previous = q;
        float depth = depthAt(DeviceDepth, q);
        if (!covered(Diffuse, q, depth, AoFrame.Params.z)) continue;
        float3 delta = viewPosition(AoFrame.InverseProjection, q, depth, fullSize) - center;
        float distance = length(delta);
        // The plane bias rejects depth and normal quantization on the receiving plane.
        if (distance <= 0.0 || distance >= AoFrame.Params.x || dot(normal, delta) <= max(0.01, distance * 0.025)) continue;
        float falloff = 1.0 - smoothstep(0.15, 1.0, distance / AoFrame.Params.x);
        cosine = max(cosine, lerp(-1.0, clamp(dot(delta, toEye) / distance, -1.0, 1.0), falloff));
    }
    return acos(cosine);
}

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    int2 fullSize = textureSize(DeviceDepth);
    int2 pixel = guidePixel(int2(position.xy), fullSize);
    float depth = depthAt(DeviceDepth, pixel);
    if (!covered(Diffuse, pixel, depth, AoFrame.Params.z)) return float4(0.0);

    float3 center = viewPosition(AoFrame.InverseProjection, pixel, depth, fullSize);
    float3 normal = viewNormal(AoFrame.View, GeometryNormal, pixel);
    bool ortho = AoFrame.ProjectionScale.z == 0.0;
    float3 toEye = ortho ? float3(0.0, 0.0, 1.0) : normalize(-center);
    float2 radiusPixels = min(float2(fullSize) * 2.0, AoFrame.ProjectionScale.xy *
        (AoFrame.Params.x / (ortho ? 1.0 : max(1e-4, -center.z * AoFrame.ProjectionScale.z))));
    if (max(radiusPixels.x, radiusPixels.y) < 1.0) return float4(0.0);
    float visibility = 0.0, unoccluded = 0.0;

    // Fixed screen axes avoid an independent noise sequence before temporal resolve.
    for (int i = 0; i < 4; ++i)
    {
        float angle = float(i) * 0.78539816339;
        float2 axis = float2(cos(angle), sin(angle));
        float2 pixelRay = axis * radiusPixels;
        float pixels = length(pixelRay);
        float2 ray = pixelRay / max(pixels, 1e-5);
        float3 tangent = float3(axis.x, -axis.y, 0.0);
        tangent = normalize(tangent - toEye * dot(tangent, toEye));
        float2 projected = float2(dot(normal, toEye), dot(normal, tangent));
        float lengthN = length(projected);
        if (lengthN < 1e-4) continue;
        float normalAngle = atan2(projected.y, max(0.0001, projected.x));
        float lo = normalAngle - HalfPi, hi = normalAngle + HalfPi;
        float hLo = clamp(-horizon(pixel, fullSize, center, normal, toEye, -ray, pixels), lo, hi);
        float hHi = clamp(horizon(pixel, fullSize, center, normal, toEye, ray, pixels), lo, hi);
        unoccluded += lengthN * (arc(normalAngle, lo) + arc(normalAngle, hi));
        visibility += lengthN * (arc(normalAngle, hLo) + arc(normalAngle, hHi));
    }
    return float4(clamp(1.0 - visibility / max(unoccluded, 1e-4), 0.0, 1.0), 0.0, 0.0, 0.0);
}
