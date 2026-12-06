struct Varyings
{
    [[vk::location(0)]] float4 colour : TEXCOORD0;
    float4 position : SV_Position;
};

struct Entry
{
    float4 place;
    float4 colour;
};

Entry readEntry(ByteAddressBuffer entries, float slot)
{
    uint offset = uint(int(slot)) * 32u;
    Entry entry;
    entry.place = asfloat(entries.Load4(offset));
    entry.colour = asfloat(entries.Load4(offset + 16u));
    return entry;
}

#if defined(RIGID_MOTION)
struct FrameParameters { float4 Frame; };
struct MotionParameters { float4 ColourScale; };

[[vk::binding(0, 0)]] ConstantBuffer<FrameParameters> U;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLightBuffer;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusterBuffer;
[[vk::binding(3, 0)]] Texture2D<float4> Albedo;
[[vk::binding(4, 0)]] Texture2D<float4> NormalMap;
[[vk::binding(5, 0)]] Texture2D<float4> RoughnessMap;
[[vk::binding(6, 0)]] SamplerState Samp;
[[vk::binding(7, 0)]] Texture2D<float4> ShadowMap;
[[vk::binding(8, 0)]] SamplerState ShadowSamp;
[[vk::binding(9, 0)]] Texture2D<float4> PointShadowMap;
[[vk::binding(10, 0)]] Texture2D<float4> PointShadowTransientMap;
[[vk::binding(0, 1)]] ConstantBuffer<MotionParameters> MotionFrame;
[[vk::binding(1, 1)]] ByteAddressBuffer PreviousInstanceTransforms;

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
    [[vk::location(3)]] float2 texCoord : TEXCOORD3;
    [[vk::location(4)]] float4 tangent : TEXCOORD4;
    [[vk::location(5)]] float4 model0 : TEXCOORD5;
    [[vk::location(6)]] float4 model1 : TEXCOORD6;
    [[vk::location(7)]] float4 model2 : TEXCOORD7;
    [[vk::location(8)]] float4 model3 : TEXCOORD8;
    [[vk::location(9)]] float4 tint : TEXCOORD9;
    [[vk::location(10)]] float4 emissive : TEXCOORD10;
    [[vk::location(11)]] float4 specParams : TEXCOORD11;
    [[vk::location(12)]] float dynamicFlag : TEXCOORD12;
    [[vk::location(13)]] float2 dissolve : TEXCOORD13;
    [[vk::location(14)]] float dissolveComplement : TEXCOORD14;
    [[vk::location(15)]] float motionSlot : TEXCOORD15;
};

[shader("vertex")]
Varyings vertexMain(VertexInput input)
{
    Entry entry = readEntry(PreviousInstanceTransforms, input.motionSlot);
    float4 zero = float4(input.normal, input.dynamicFlag) + input.color + float4(input.texCoord, input.dissolve)
        + input.tangent + input.model0 + input.model1 + input.model2 + input.model3 + input.tint
        + input.emissive + input.specParams + float4(input.position.z, input.dissolveComplement, 0.0, 0.0);
    Varyings output;
    output.position = float4(entry.place.xy + input.position.xy * entry.place.z * U.Frame.x, 0.0, 1.0) + zero;
    output.colour = entry.colour * MotionFrame.ColourScale;
    return output;
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float4 colour : TEXCOORD0) : SV_Target0
{
    float2 uv = 0.5;
    float4 maps = Albedo.SampleLevel(Samp, uv, 0.0) + NormalMap.SampleLevel(Samp, uv, 0.0)
        + RoughnessMap.SampleLevel(Samp, uv, 0.0) + ShadowMap.SampleLevel(ShadowSamp, uv, 0.0)
        + PointShadowMap.SampleLevel(ShadowSamp, uv, 0.0) + PointShadowTransientMap.SampleLevel(ShadowSamp, uv, 0.0);
    float lights = float(PointLightBuffer.Load(0u) + PointLightClusterBuffer.Load(0u));
    return colour + maps + (lights + U.Frame.y);
}
#else
[[vk::binding(0, 0)]] ByteAddressBuffer Entries;

struct VertexInput
{
    [[vk::location(0)]] float2 corner : TEXCOORD0;
    [[vk::location(1)]] float slot : TEXCOORD1;
};

[shader("vertex")]
Varyings vertexMain(VertexInput input)
{
    Entry entry = readEntry(Entries, input.slot);
    Varyings output;
    output.position = float4(entry.place.xy + input.corner * entry.place.z, 0.0, 1.0);
    output.colour = entry.colour;
    return output;
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float4 colour : TEXCOORD0) : SV_Target0
{
    return colour;
}
#endif
