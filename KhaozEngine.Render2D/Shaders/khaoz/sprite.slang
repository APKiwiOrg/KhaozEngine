// The sprite vertex stage and varyings every SpriteBatch program shares. It declares no resources, because slangc
// reflects every global of the compiled file into the program's bindings and numbers an import's globals after
// the file's own, so each entry file declares exactly the resources its program binds.
module "khaoz.sprite";

public struct ViewProjection
{
    public float4x4 ViewProj;
};

// Direct3D 11 input layouts name vertex location N TEXCOORDN, so every location carries that semantic.
public struct VertexInput
{
    [[vk::location(0)]] public float2 LocalPos : TEXCOORD0;
    [[vk::location(1)]] public float2 Uv : TEXCOORD1;
    [[vk::location(2)]] public float4 Color : TEXCOORD2;
    [[vk::location(3)]] public float2 Local : TEXCOORD3;
    [[vk::location(4)]] public float4 Shape : TEXCOORD4;
    [[vk::location(5)]] public float2 Mode : TEXCOORD5;
};

// The varyings are written out twice because slangc 2026.23 crashes emitting Metal for a vertex output that
// nests a struct of two or more varyings (shader-slang/slang#8183). The position comes last and the fragment
// input leaves it out, so the fragment's TEXCOORD registers match the vertex output's, as Direct3D 11 links them.
public struct VertexOutput
{
    [[vk::location(0)]] public float2 Uv : TEXCOORD0;
    [[vk::location(1)]] public float4 Color : TEXCOORD1;
    [[vk::location(2)]] public float2 Local : TEXCOORD2;
    [[vk::location(3)]] public float4 Shape : TEXCOORD3;
    [[vk::location(4)]] public float2 Mode : TEXCOORD4;
    public float4 Position : SV_Position;
};

public struct FragmentInput
{
    [[vk::location(0)]] public float2 Uv : TEXCOORD0;
    [[vk::location(1)]] public float4 Color : TEXCOORD1;
    [[vk::location(2)]] public float2 Local : TEXCOORD2;
    [[vk::location(3)]] public float4 Shape : TEXCOORD3;
    [[vk::location(4)]] public float2 Mode : TEXCOORD4;
};

// Each corner arrives in the batch's authoring space and leaves through the per-Begin view-projection.
public VertexOutput spriteVertex(VertexInput input, float4x4 viewProj)
{
    VertexOutput output;
    output.Position = mul(viewProj, float4(input.LocalPos, 0.0, 1.0));
    output.Uv = input.Uv;
    output.Color = input.Color;
    output.Local = input.Local;
    output.Shape = input.Shape;
    output.Mode = input.Mode;
    return output;
}
