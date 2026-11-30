module "khaoz.billboard";

public struct FogBlendParameters
{
    public float4x4 ViewProj;
    public float4 FogBlend;
};

public struct BillboardVertex
{
    [[vk::location(0)]] public float3 Position : TEXCOORD0;
    [[vk::location(1)]] public float2 Uv : TEXCOORD1;
    [[vk::location(2)]] public float4 Color : TEXCOORD2;
};

public struct BillboardVaryings
{
    [[vk::location(0)]] public float2 vUv : TEXCOORD0;
    [[vk::location(1)]] public float4 vColor : TEXCOORD1;
    [[vk::location(2)]] public float3 vWorld : TEXCOORD2;
    public float4 position : SV_Position;
};

public BillboardVaryings billboardVertex(BillboardVertex input, float4x4 viewProj)
{
    return { input.Uv, input.Color, input.Position, mul(viewProj, float4(input.Position, 1.0)) };
}
