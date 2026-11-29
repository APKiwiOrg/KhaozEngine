import khaoz.effectQuad;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ConstantBuffer<EffectFrameParameters> Frame;
[[vk::binding(1, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(2, 0)]] SamplerState Samp;

struct DistortionVertex
{
    [[vk::location(0)]] float4 ICenterSize : TEXCOORD0;
    [[vk::location(1)]] float4 IShapeLife : TEXCOORD1;
    [[vk::location(2)]] float4 IExtra : TEXCOORD2;
};

struct DistortionVaryings
{
    [[vk::location(0)]] float2 vLocal : TEXCOORD0;
    [[vk::location(1)]] float4 vShape : TEXCOORD1;
    [[vk::location(2)]] float4 vExtra : TEXCOORD2;
    [[vk::location(3)]] float3 vWorld : TEXCOORD3;
    float4 position : SV_Position;
};

[shader("vertex")]
DistortionVaryings vertexMain(DistortionVertex input, uint vertexId : SV_VertexID)
{
    DistortionVaryings o;
    float2 corner = instancedQuadUv(vertexId) * 2.0 - 1.0;

    float size = max(input.ICenterSize.w, 1e-5);

    float3 planeX = Frame.CamRight.xyz;
    float3 planeY = Frame.CamUp.xyz;
    if (input.IExtra.z > 0.5)
    {
        planeX = float3(1.0, 0.0, 0.0);
        planeY = float3(0.0, 0.0, 1.0);
    }
    float cr = cos(input.IExtra.y);
    float sr = sin(input.IExtra.y);
    float2 ax = float2(cr, sr);
    float2 ay = float2(-ax.y, ax.x);
    float3 axisX = planeX * ax.x + planeY * ax.y;
    float3 axisY = planeX * ay.x + planeY * ay.y;
    float3 world = input.ICenterSize.xyz + axisX * (corner.x * size) + axisY * (corner.y * size);
    o.position = mul(Frame.ViewProj, float4(world, 1.0));
    o.vLocal = corner;
    o.vShape = input.IShapeLife;
    o.vExtra = input.IExtra;
    o.vWorld = world;
    return o;
}

[shader("fragment")]
float4 fragmentMain(DistortionVaryings input) : SV_Target0
{
    int shape = int(input.vShape.x + 0.5);
    float param = clamp(input.vShape.y, 0.0, 1.0);
    float seed = input.vShape.w;
    float strength = input.vExtra.x;
    float t = Frame.CamPosTime.w;
    float quality = Frame.Params.y;
    float ratio = Frame.Params.w;
    float d = length(input.vLocal);

    uint width, height;
    DepthTex.GetDimensions(width, height);
    float2 depthSize = float2(width, height);
    // Fetch scene depth before the shape and soft-fade branches.
    float depth = DepthTex.Load(int3(int2(input.position.xy * ratio), 0)).r;

    float2 offset;
    if (shape == 0)
    {
        float th = lerp(0.05, 0.22, param);
        float ringDistance = (d - 0.7) / th;
        float band = exp(-ringDistance * ringDistance);
        float2 dir = d > 1e-4 ? input.vLocal / d : float2(0.0);
        offset = dir * band;
    }
    else if (shape == 1)
    {
        float freq = lerp(3.0, 9.0, param);
        float2 p = input.vLocal * freq + float2(seed * 41.0, seed * 17.0);
        float2 up = float2(0.0, -t * 0.6);
        float nx = vnoise(p + up) - 0.5;
        float ny = vnoise(p + float2(19.7, 4.3) + up) - 0.5;
        if (quality > 0.5)
        {
            nx += (vnoise(p * 2.3 + up * 1.7) - 0.5) * 0.5;
            ny += (vnoise(p * 2.3 + float2(11.1, 7.9) + up * 1.7) - 0.5) * 0.5;
        }
        offset = float2(nx, ny) * 2.0;
    }
    else
    {
        float falloff = 1.0 - smoothstep(0.0, lerp(0.5, 1.0, param), d);
        offset = -input.vLocal * falloff;
    }

    float footprint = 1.0 - smoothstep(0.85, 1.0, d);
    float fade = 1.0;
    float fadeDist = Frame.Params.x * input.vExtra.w;
    if (fadeDist > 0.0 && input.vExtra.z < 0.5)
    {
        if (abs(depth - Frame.Params.z) > 1e-6)
        {
            float2 fullUv = input.position.xy * ratio / depthSize;
            float4 ndc = float4(fullUv.x * 2.0 - 1.0, 1.0 - fullUv.y * 2.0, depth, 1.0);
            float4 wp = mul(Frame.InvViewProj, ndc);
            float3 sceneWorld = wp.xyz / wp.w;
            float sceneDist = distance(sceneWorld, Frame.CamPosTime.xyz);
            float fragDist = distance(input.vWorld, Frame.CamPosTime.xyz);
            fade = clamp((sceneDist - fragDist) / fadeDist, 0.0, 1.0);
        }
    }

    return float4(offset * strength * footprint * fade, 0.0, 0.0);
}
