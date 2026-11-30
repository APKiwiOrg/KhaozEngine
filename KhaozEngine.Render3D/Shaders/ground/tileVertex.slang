struct TileGroundVaryings
{
    [[vk::location(0)]] float3 worldPos : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 weights : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float4 slots : TEXCOORD3;
    // Full-width carriers prevent FXC from packing later scalars into earlier float3 registers.
    [[vk::location(4)]] float4 jitter : TEXCOORD4;
    [[vk::location(5)]] float4 tint : TEXCOORD5;
    [[vk::location(6)]] float4 emissive : TEXCOORD6;
    [[vk::location(7)]] nointerpolation float4 overlaySlot : TEXCOORD7;
#ifdef KHAOZ_MOTION
    [[vk::location(8)]] float4 currentClip : TEXCOORD8;
    [[vk::location(9)]] float4 previousClip : TEXCOORD9;
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
TileGroundVaryings vertexMain(GroundVertex input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 world = mul(model, float4(input.position, 1.0));
    TileGroundVaryings output;
    output.worldPos = world.xyz;
    output.normal = normalize(mul((float3x3)model, input.normal));
    output.weights = input.weights;
    output.slots = float4(input.uv, input.tangent.xy);
    output.jitter = float4(input.tangent.z, 0.0, 0.0, 0.0);
    output.tint = input.tint;
    output.emissive = input.emissive;
    output.overlaySlot = float4(input.tangent.w, 0.0, 0.0, 0.0);
#ifdef KHAOZ_MOTION
    output.currentClip = mul(MotionFrame.CurViewProj, world);
    output.previousClip = previousMotionClip(MotionFrame, output.currentClip, world);
#endif
    output.position = mul(U.ViewProj, world);
    return output;
}
