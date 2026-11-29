import khaoz.fullscreen;
import khaoz.edge;

[[vk::binding(0, 0)]] Texture2D<float4> ColorTex;
[[vk::binding(1, 0)]] Texture2D<float4> NormalTex;
[[vk::binding(2, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(3, 0)]] SamplerState Samp;
[[vk::binding(4, 0)]] ConstantBuffer<EdgeParams> Edge;
[[vk::binding(5, 0)]] Texture2D<float4> OpaqueTex;

struct OutlineTargets
{
    float4 scene : SV_Target0;
    float4 opaque : SV_Target1;
};

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
OutlineTargets fragmentMain(FullscreenVaryings input)
{
    // Keep TEXCOORD0 live so FXC links the pixel position at the vertex stage's register.
    float2 nuv = input.position.xy * Edge.Texel.xy + input.uv * 1.0e-30;
    float4 baseSrc = ColorTex.Sample(Samp, nuv);
    float4 opaqueSrc = OpaqueTex.Sample(Samp, nuv);
    float3 n0 = NormalTex.Sample(Samp, nuv).rgb * 2.0 - 1.0;
    float d0 = DepthTex.Sample(Samp, nuv).r;
    float edge = edgeWeight(NormalTex, DepthTex, Samp, nuv, Edge.Texel, Edge.Thresh, Edge.Fade, n0, d0);

    OutlineTargets targets;
    targets.scene = float4(lerp(baseSrc.rgb, Edge.OutlineColor.rgb, edge), baseSrc.a);
    targets.opaque = float4(lerp(opaqueSrc.rgb, Edge.OutlineColor.rgb, edge), opaqueSrc.a);
    return targets;
}
