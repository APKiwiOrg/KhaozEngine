import khaoz.fullscreen;

struct FragmentInput
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
};

[[vk::binding(0, 0)]] Texture2D<float4> Motion;
[[vk::binding(1, 0)]] SamplerState Samp;

static const float BackgroundThreshold = 60000.0;
static const float FullBrightnessPixels = 16.0;
static const float StillPixels = 0.0001;
static const float TwoPi = 6.28318530718;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    // Match the final blit's flip for an internal target.
    float2 uv = float2(input.uv.x, 1.0 - input.uv.y);
    float2 motion = Motion.Sample(Samp, uv).xy;
    uint width, height;
    Motion.GetDimensions(width, height);
    float2 pixels = motion * float2(width, height);
    float magnitude = length(pixels);
    if (abs(motion.x) > BackgroundThreshold || magnitude < StillPixels)
    {
        return float4(0.0, 0.0, 0.0, 1.0);
    }
    float hue = atan2(pixels.y, pixels.x) / TwoPi + 0.5;
    float3 rgb = clamp(abs(frac(hue + float3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
    return float4(rgb * clamp(magnitude / FullBrightnessPixels, 0.0, 1.0), 1.0);
}
