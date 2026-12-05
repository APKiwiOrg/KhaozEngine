import khaoz.fullscreen;
import khaoz.shadowvisibility;

struct UnderwaterCases { float4 items[384]; };

[[vk::binding(0, 0)]] Texture2D<float4> Source;
[[vk::binding(1, 0)]] SamplerState ShadowSampler;
[[vk::binding(2, 0)]] ConstantBuffer<UnderwaterCases> Cases;

[shader("vertex")]
float4 vertexMain(uint vertexId : SV_VertexID) : SV_Position
{
    return fullscreenTriangle(vertexId).position;
}

float underwaterKernelNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

float2x2 underwaterKernelRotation(float radiusTexels, float2 pixel)
{
    float amount = clamp(radiusTexels - 1.0, 0.0, 1.0);
    float angle = (underwaterKernelNoise(pixel) - 0.5) * 6.28318530718 * amount;
    float c = cos(angle), s = sin(angle);
    return float2x2(c, -s, s, c);
}

float2 underwaterKernelJitter(float radiusTexels, float2 pixel)
{
    float2 noise = float2(underwaterKernelNoise(pixel + float2(19.0, 47.0)),
                      underwaterKernelNoise(pixel + float2(73.0, 11.0)));
    return (noise - float2(0.5)) * (0.5 * clamp(radiusTexels - 1.0, 0.0, 1.0));
}

static const float2 UnderwaterKernelPattern[16] =
{
    float2(-0.53033009, -0.53033009), float2(-0.19411428, -0.72444437),
    float2( 0.19411428, -0.72444437), float2( 0.53033009, -0.53033009),
    float2(-0.72444437, -0.19411428), float2(-0.17677670, -0.17677670),
    float2( 0.17677670, -0.17677670), float2( 0.72444437, -0.19411428),
    float2(-0.72444437,  0.19411428), float2(-0.17677670,  0.17677670),
    float2( 0.17677670,  0.17677670), float2( 0.72444437,  0.19411428),
    float2(-0.53033009,  0.53033009), float2(-0.19411428,  0.72444437),
    float2( 0.19411428,  0.72444437), float2( 0.53033009,  0.53033009) };

float filterKeyShadowWidened(float3 rowX, float3 rowY, float3 rowZ, float stepSize,
    float2 uv, float depth, float radiusTexels, float2 pixel)
{
    float radius = clamp(radiusTexels, 1.0, 8.0);
    if (radius <= 1.0)
        return pcfCascade(Source, ShadowSampler, 0, 1, uv, depth, stepSize);
    float2 texel = uv / stepSize - float2(0.5);
    float2 base = floor(texel);
    float2 f = texel - base;
    float4 wx = float4(1.0 - f.x, 1.0, 1.0, f.x);
    float4 wy = float4(1.0 - f.y, 1.0, 1.0, f.y);
    float widening = clamp(radius - 1.0, 0.0, 1.0);
    float2x2 rotation = underwaterKernelRotation(radius, pixel);
    float2 jitter = underwaterKernelJitter(radius, pixel);
    float3 worldYPerClip = float3(rowX.y / dot(rowX, rowX), rowY.y / dot(rowY, rowY),
                             rowZ.y / dot(rowZ, rowZ));
    float lit = 0.0;
    for (int y = 0; y < 4; y++) {
        for (int x = 0; x < 4; x++) {
            float2 offset = float2(float(x), float(y)) - float2(1.0) - f;
            float2 spread = mul(rotation, lerp(offset, UnderwaterKernelPattern[y * 4 + x] * radius, widening)) + jitter;
            float2 luv = (floor(uv / stepSize + spread) + float2(0.5)) * stepSize;
            luv = clamp(luv, float2(stepSize * 0.5), float2(1.0 - stepSize * 0.5));
            float2 dryUv = (base + float2(float(x), float(y)) - float2(0.5)) * stepSize;
            dryUv = clamp(dryUv, float2(stepSize * 0.5), float2(1.0 - stepSize * 0.5));
            float2 atlasUv = luv;
            float stored = Source.SampleLevel(ShadowSampler, atlasUv, 0.0).r;

            float heightDifference = dot(worldYPerClip,
                float3((luv - dryUv) * float2(2.0, -2.0), stored - depth));
            bool tapLit = heightDifference == 0.0 ? depth <= stored
                : rowZ.y > 0.0 ? heightDifference > 0.0 : heightDifference < 0.0;
            float weight = lerp(wx[x] * wy[y] / 9.0, 1.0 / 16.0, widening);
            lit += (stored >= 1.0 || tapLit ? 1.0 : 0.0) * weight;
        }
    }
    return lit;
}

[shader("fragment")]
float4 fragmentMain(float4 position : SV_Position) : SV_Target0
{
    int i = int(position.x) * 6;
    float3 column0 = Cases.items[i].xyz;
    float3 column1 = Cases.items[i + 1].xyz;
    float3 column2 = Cases.items[i + 2].xyz;
    float3 rowX = float3(column0.x, column1.x, column2.x);
    float3 rowY = float3(column0.y, column1.y, column2.y);
    float3 rowZ = float3(column0.z, column1.z, column2.z);
    float4 site = Cases.items[i + 4];
    float stepSize = Cases.items[i + 5].x;
    uint bits = asuint(filterKeyShadowWidened(rowX, rowY, rowZ, stepSize, site.xy, site.z, site.w, float2(0.0)));
    return float4(bits & 255u, (bits >> 8u) & 255u, (bits >> 16u) & 255u, bits >> 24u) / 255.0;
}
