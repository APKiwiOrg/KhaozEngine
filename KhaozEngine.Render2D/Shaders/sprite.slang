// SpriteBatch's ordinary program: a textured, tinted quad with optional rounded-box coverage.
import khaoz.sprite;

[[vk::binding(0, 0)]] Texture2D<float4> Tex;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(0, 1)]] ConstantBuffer<ViewProjection> Vp;

[shader("vertex")]
VertexOutput vertexMain(VertexInput input)
{
    return spriteVertex(input, Vp.ViewProj);
}

// The rounded-box coverage is computed for every fragment so fwidth stays in uniform control flow, and a plain
// draw (Mode.y below one half) returns the sampled colour untouched.
[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    float4 base = Tex.Sample(Samp, input.Uv) * input.Color;
    float2 b = input.Shape.xy;
    float r = input.Shape.z;
    float soft = input.Shape.w;
    float stroke = input.Mode.x;
    float2 q = abs(input.Local) - b + r;
    float d = min(max(q.x, q.y), 0.0) + length(max(q, float2(0.0))) - r;
    float dStroke = abs(d) - stroke * 0.5;
    d = stroke > 0.0 ? dStroke : d;
    // Slang lowers a scalar ?: to a branch, so fwidth is hoisted out of the select to stay in uniform control flow.
    float derivative = max(fwidth(d), 1e-4);
    float aa = soft > 0.0 ? soft : derivative;
    float cov = clamp(0.5 - d / aa, 0.0, 1.0);
    if (input.Mode.y < 0.5)
    {
        return base;
    }
    base.a *= cov;
    return base;
}
