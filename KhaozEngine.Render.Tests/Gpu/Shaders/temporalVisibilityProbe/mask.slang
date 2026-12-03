import khaoz.fullscreen;
import khaoz.temporalVisibility;

struct MaskParameters { float4 currentDepth; float4 sizes; };

[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(2, 0)]] SamplerState LinearClamp;
[[vk::binding(3, 0)]] ConstantBuffer<MaskParameters> Probe;

float viewDepth(int2 texel)
{
    return temporalVisibilityViewDepth(MotionTex.Load(int3(texel, 0)).rg, SceneDepth.Load(int3(texel, 0)).r, Probe.currentDepth);
}

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float fragmentMain(FullscreenVaryings input) : SV_Target0
{
    // Keep TEXCOORD0 before SV_Position for FXC while the texel coordinate remains integral.
    int2 centre = int2(input.position.xy + float2(input.uv.x * 1.0e-30, 0.0));
    int2 last = int2(Probe.sizes.xy) - 1;
    float depth = viewDepth(centre);
    uint accepted = 0u;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            int2 texel = clamp(centre + int2(x, y), int2(0), last);
            accepted |= temporalVisibilityCurrentBit(viewDepth(texel), depth, uint((y + 1) * 3 + x + 1));
        }
    return float(temporalVisibilityCurrentMask(accepted, depth));
}
