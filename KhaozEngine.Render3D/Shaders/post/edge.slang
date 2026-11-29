import khaoz.fullscreen;
import khaoz.edge;

[[vk::binding(0, 0)]] Texture2D<float4> ColorTex;
[[vk::binding(1, 0)]] Texture2D<float4> NormalTex;
[[vk::binding(2, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(3, 0)]] SamplerState Samp;
[[vk::binding(4, 0)]] ConstantBuffer<EdgeParams> Edge;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float2 uv = input.uv;
    // An odd number of prior passes flips the chain source relative to the raw normal and depth attachments.
    float2 nuv = Edge.Fade.z > 0.5 ? float2(uv.x, 1.0 - uv.y) : uv;
    float4 baseSrc = ColorTex.Sample(Samp, uv);
    float3 n0 = NormalTex.Sample(Samp, nuv).rgb * 2.0 - 1.0;
    float d0 = DepthTex.Sample(Samp, nuv).r;
    float edge = edgeWeight(NormalTex, DepthTex, Samp, nuv, Edge.Texel, Edge.Thresh, Edge.Fade, n0, d0);
    return float4(lerp(baseSrc.rgb, Edge.OutlineColor.rgb, edge), baseSrc.a);
}
