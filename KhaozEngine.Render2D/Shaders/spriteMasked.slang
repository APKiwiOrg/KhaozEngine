// SpriteBatch's masked program: the ordinary sprite vertex stage, and a fragment that multiplies the sampled
// alpha by an alpha mask read at the quad's local coordinate.
import khaoz.sprite;

[[vk::binding(0, 0)]] Texture2D<float4> Tex;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] Texture2D<float4> Mask;
[[vk::binding(3, 0)]] SamplerState MaskSamp;
[[vk::binding(0, 1)]] ConstantBuffer<ViewProjection> Vp;

[shader("vertex")]
VertexOutput vertexMain(VertexInput input)
{
    return spriteVertex(input, Vp.ViewProj);
}

[shader("fragment")]
float4 maskedFragmentMain(FragmentInput input) : SV_Target0
{
    float4 base = Tex.Sample(Samp, input.Uv) * input.Color;
    base.a *= Mask.Sample(MaskSamp, input.Local).a;
    return base;
}
