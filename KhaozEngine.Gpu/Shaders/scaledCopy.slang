// GpuScaledCopy's program: Render3D's fullscreen triangle, copied because this package does not reference
// Render3D, and a fragment that takes one exact sample when the copy does not reduce, else four bilinear taps
// around the destination texel's centre, averaged, with alpha forced to one.

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;

struct VertexOutput
{
    [[vk::location(0)]] float2 Uv : TEXCOORD0;
    float4 Position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] float2 Uv : TEXCOORD0;
};

[shader("vertex")]
VertexOutput vertexMain(uint vertexId : SV_VertexID)
{
    float2 p = float2(float((vertexId << 1u) & 2u), float(vertexId & 2u));
    VertexOutput output;
    output.Uv = p;
    output.Position = float4(p * 2.0 - 1.0, 0.0, 1.0);
    return output;
}

// Both paths are sampled before one is selected, so every texture read and derivative stays in uniform control flow.
[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    // Every fullscreen pass renders vertically flipped on every backend, and no final blit follows this one, so flip V.
    float2 uv = float2(input.Uv.x, 1.0 - input.Uv.y);
    float2 texel = float2(ddx(uv.x), ddy(uv.y));
    uint width, height;
    Src.GetDimensions(width, height);
    float2 footprint = abs(texel) * float2(width, height);
    // At 1:1 uv lands on a source texel centre, so one bilinear sample returns that texel exactly.
    float3 exact = Src.Sample(Samp, uv).rgb;
    float2 o = 0.25 * texel;
    float3 box = (Src.Sample(Samp, uv + float2(-o.x, -o.y)).rgb
                + Src.Sample(Samp, uv + float2(o.x, -o.y)).rgb
                + Src.Sample(Samp, uv + float2(-o.x, o.y)).rgb
                + Src.Sample(Samp, uv + float2(o.x, o.y)).rgb) * 0.25;
    bool reduces = footprint.x > 1.0 + 1.0 / 256.0 || footprint.y > 1.0 + 1.0 / 256.0;
    return float4(reduces ? box : exact, 1.0);
}
