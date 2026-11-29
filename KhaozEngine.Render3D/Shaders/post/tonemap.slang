import khaoz.fullscreen;
import khaoz.tonemap;

struct ToneParams
{
    float4 Params;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<ToneParams> Tone;

#ifdef KHAOZ_COLOR_GRADE
[[vk::binding(3, 0)]] Texture2D<float4> Grade;

float2 gradeUv(float2 rg, float slice)
{
    float2 tile = float2(slice - 8.0 * floor(slice / 8.0), floor(slice / 8.0));
    // Texel centers keep bilinear taps inside their own blue slice at the tile boundaries.
    return (tile * 32.0 + rg + 0.5) / float2(256.0, 128.0);
}

float3 gradeColour(float3 rgb)
{
    float3 p = clamp(rgb, 0.0, 1.0) * 31.0;
    float slice = floor(p.b);
    float3 a = Grade.SampleLevel(Samp, gradeUv(p.rg, slice), 0.0).rgb;
    float3 b = Grade.SampleLevel(Samp, gradeUv(p.rg, min(slice + 1.0, 31.0)), 0.0).rgb;
    return lerp(rgb, lerp(a, b, frac(p.b)), Tone.Params.w);
}
#endif

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float4 s = Src.Sample(Samp, input.uv);
    float4 oColor = float4(tonemapColour(s.rgb, Tone.Params.xyz), s.a);
#ifdef KHAOZ_COLOR_GRADE
    oColor.rgb = gradeColour(oColor.rgb);
#endif
    return oColor;
}
