import khaoz.atmosphere;
import khaoz.effectQuad;
import khaoz.fullscreen;

[[vk::binding(0, 0)]] ConstantBuffer<EffectFrameParameters> Frame;
[[vk::binding(1, 0)]] Texture2D<float4> DepthTex;
[[vk::binding(2, 0)]] SamplerState Samp;
[[vk::binding(3, 0)]] Texture2D<float4> MotionTex;
[[vk::binding(4, 0)]] Texture2D<float4> AtlasTex;
[[vk::binding(5, 0)]] SamplerState AtlasSamp;
[[vk::binding(6, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(7, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(8, 0)]] SamplerState AtmoSkySampler;

struct ParticleVertex
{
    [[vk::location(0)]] float4 ICenterSize : TEXCOORD0;
    [[vk::location(1)]] float4 IVelocityRot : TEXCOORD1;
    [[vk::location(2)]] float4 IColor : TEXCOORD2;
    [[vk::location(3)]] float4 IShape : TEXCOORD3;
    [[vk::location(4)]] float4 IExtra : TEXCOORD4;
    [[vk::location(5)]] float4 IFlip : TEXCOORD5;
};

// Per-instance values stay flat so interpolation cannot alter the packed 24-bit grid in vFlip.w.
struct ParticleVaryings
{
    [[vk::location(0)]] float2 vLocal : TEXCOORD0;
    [[vk::location(1)]] nointerpolation float4 vColor : TEXCOORD1;
    [[vk::location(2)]] nointerpolation float4 vShape : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float4 vExtra : TEXCOORD3;
    [[vk::location(4)]] float3 vWorld : TEXCOORD4;
    [[vk::location(5)]] nointerpolation float4 vFlip : TEXCOORD5;
    float4 position : SV_Position;
};

[shader("vertex")]
ParticleVaryings vertexMain(ParticleVertex input, uint vertexId : SV_VertexID)
{
    ParticleVaryings o;
    float2 corner = instancedQuadUv(vertexId) * 2.0 - 1.0;

    float size = max(input.ICenterSize.w, 1e-5);

    float3 planeX = Frame.CamRight.xyz;
    float3 planeY = Frame.CamUp.xyz;
    if (input.IExtra.z > 0.5)
    {
        planeX = float3(1.0, 0.0, 0.0);
        planeY = float3(0.0, 0.0, 1.0);
    }

    float2 v2 = float2(dot(input.IVelocityRot.xyz, planeX), dot(input.IVelocityRot.xyz, planeY));
    float speed2 = length(v2);
    float aspect = 1.0;
    float2 ax;
    if (input.IExtra.x > 0.0 && speed2 > 1e-4)
    {
        ax = v2 / speed2;
        aspect = min(1.0 + input.IExtra.x * speed2 / size, 8.0);
    }
    else
    {
        float cr = cos(input.IVelocityRot.w);
        float sr = sin(input.IVelocityRot.w);
        ax = float2(cr, sr);
    }
    float2 ay = float2(-ax.y, ax.x);
    float3 axisX = planeX * ax.x + planeY * ax.y;
    float3 axisY = planeX * ay.x + planeY * ay.y;
    float3 world = input.ICenterSize.xyz + axisX * (corner.x * size * aspect) + axisY * (corner.y * size);
    o.position = mul(Frame.ViewProj, float4(world, 1.0));
    o.vLocal = corner;
    o.vColor = input.IColor;
    o.vShape = input.IShape;
    o.vExtra = float4(aspect, input.IExtra.y, input.IExtra.z, input.IExtra.w);
    o.vWorld = world;
    o.vFlip = input.IFlip;
    return o;
}

// Clamp to the mip range that keeps at least four texels on the shortest cell edge.
float cellLod(float2 sz, float2 cell, float2 dlx, float2 dly)
{
    float2 cellPx = sz * cell;
    float maxLod = max(log2(max(min(cellPx.x, cellPx.y), 1.0) / 4.0), 0.0);
    float2 dx = dlx * cell * sz;
    float2 dy = dly * cell * sz;
    float lod = 0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-20));
    return clamp(lod, 0.0, maxLod);
}

[shader("fragment")]
float4 fragmentMain(ParticleVaryings input) : SV_Target0
{
    int shape = int(input.vShape.x + 0.5);
    float param = clamp(input.vShape.y, 0.0, 1.0);
    float life = clamp(input.vShape.z, 0.0, 1.0);
    float seed = input.vShape.w;
    float t = Frame.CamPosTime.w;
    float quality = Frame.Params.y;
    float d = length(input.vLocal);

    uint width, height;
    DepthTex.GetDimensions(width, height);
    float2 depthSize = float2(width, height);
    // Fetch scene depth before the shape and soft-fade branches.
    float depth = DepthTex.Load(int3(int2(input.position.xy), 0)).r;

    float packedW = input.vFlip.w;
    bool useFlip = packedW > 0.5;
    float cols  = fmod(packedW, 128.0);
    float rows  = fmod(floor(packedW / 128.0), 128.0);
    float mstr  = fmod(floor(packedW / 16384.0), 256.0) / 64.0;
    float flipU = fmod(floor(packedW / 4194304.0), 2.0);
    float flipV = floor(packedW / 8388608.0);
    float safeCols = max(cols, 1.0);
    float2 cell = 1.0 / max(float2(cols, rows), float2(1.0));
    float2 lu = input.vLocal * 0.5 + 0.5;

    lu = lerp(lu, float2(1.0) - lu, float2(flipU, flipV));
    float2 uvA = (float2(fmod(input.vFlip.x, safeCols), floor(input.vFlip.x / safeCols)) + lu) * cell;
    float2 uvB = (float2(fmod(input.vFlip.y, safeCols), floor(input.vFlip.y / safeCols)) + lu) * cell;

    // Take flipbook derivatives in uniform control flow, before any shape branch.
    float2 dlx = ddx(lu);
    float2 dly = ddy(lu);
    uint motionWidth, motionHeight;
    MotionTex.GetDimensions(motionWidth, motionHeight);
    float mlod = cellLod(float2(motionWidth, motionHeight), cell, dlx, dly);
    float2 mvA = (MotionTex.SampleLevel(AtlasSamp, uvA, mlod).rg * 2.0 - 1.0) * mstr * cell;
    float2 mvB = (MotionTex.SampleLevel(AtlasSamp, uvB, mlod).rg * 2.0 - 1.0) * mstr * cell;
    float fb = input.vFlip.z;
    uint atlasWidth, atlasHeight;
    AtlasTex.GetDimensions(atlasWidth, atlasHeight);
    float alod = cellLod(float2(atlasWidth, atlasHeight), cell, dlx, dly);
    float4 texA = AtlasTex.SampleLevel(AtlasSamp, uvA - mvA * fb, alod);
    float4 texB = AtlasTex.SampleLevel(AtlasSamp, uvB + mvB * (1.0 - fb), alod);
    float4 flipCol = lerp(texA, texB, fb);

    float mask;
    if (shape == 0)
    {
        float k = lerp(5.0, 14.0, param);
        mask = max(exp(-d * d * k) - exp(-k), 0.0) / (1.0 - exp(-k));
    }
    else if (shape == 1)
    {
        float coreK = lerp(28.0, 10.0, param);
        float flicker = 1.0;
        if (quality > 0.5) flicker = 0.82 + 0.36 * vnoise(float2(seed * 289.0, t * 7.0));
        mask = (exp(-d * d * coreK) + exp(-d * d * 3.5) * 0.30) * flicker;
    }
    else if (shape == 2)
    {
        float2 q = float2(input.vLocal.x * input.vExtra.x, input.vLocal.y);
        float capR = 0.30;
        float halfLen = max(input.vExtra.x - capR, 0.0);
        float sd = length(q - float2(clamp(q.x, -halfLen, halfLen), 0.0));
        float body = 1.0 - smoothstep(capR * 0.25, capR, sd);
        float along = clamp(q.x / max(input.vExtra.x, 1e-4) * 0.5 + 0.5, 0.0, 1.0);
        mask = body * (0.35 + 0.65 * pow(along, lerp(1.0, 3.0, param)));
    }
    else if (shape == 3)
    {
        float base = 1.0 - smoothstep(0.25, 1.0, d);
        float2 np = input.vLocal * 2.6 + float2(seed * 157.0, seed * 93.0);
        float n = vnoise(np + float2(t * 0.35, -t * 0.22));
        if (quality > 0.5) n = 0.65 * n + 0.35 * vnoise(np * 2.3 - float2(t * 0.5, t * 0.3));
        float erode = lerp(0.08, 0.85, life) + (param - 0.5) * 0.3;
        mask = base * smoothstep(erode, erode + 0.28, n * 0.7 + base * 0.5);
    }
    else if (shape == 4)
    {
        float th = lerp(0.055, 0.24, param);
        mask = (1.0 - smoothstep(th * 0.35, th, abs(d - 0.70))) * (1.0 - smoothstep(0.92, 1.0, d));
    }
    else
    {
        float ang = atan2(input.vLocal.y, input.vLocal.x);
        float rays = pow(abs(cos(ang * 2.0)), lerp(2.0, 10.0, param));
        mask = exp(-d * d * 5.0) * (0.22 + 0.78 * rays) + exp(-d * d * 30.0) * 0.6;
    }

    float fade = 1.0;
    // A flat quad is coplanar with the floor, so a depth fade would erase its arcs.
    float fadeDist = Frame.Params.x * input.vExtra.w;
    if (fadeDist > 0.0 && input.vExtra.z < 0.5)
    {
        if (abs(depth - Frame.Params.z) > 1e-6)
        {
            float4 ndc = float4(input.position.x / depthSize.x * 2.0 - 1.0, 1.0 - input.position.y / depthSize.y * 2.0, depth, 1.0);
            float4 wp = mul(Frame.InvViewProj, ndc);
            float3 sceneWorld = wp.xyz / wp.w;
            float sceneDist = distance(sceneWorld, Frame.CamPosTime.xyz);
            float fragDist = distance(input.vWorld, Frame.CamPosTime.xyz);
            fade = clamp((sceneDist - fragDist) / fadeDist, 0.0, 1.0);
        }
    }

    float a;
    float3 rgb;
    if (useFlip)
    {
        a = clamp(input.vColor.a * flipCol.a, 0.0, 1.0) * fade;
        rgb = input.vColor.rgb * flipCol.rgb * a;
    }
    else
    {
        a = clamp(input.vColor.a * mask, 0.0, 1.0) * fade;
        rgb = input.vColor.rgb * a;
    }
    rgb = shadeAtmosphereFogPremultiplied(Atmosphere, AtmoSkyView, AtmoSkySampler, rgb, a,
    input.vWorld, input.vExtra.y, Frame.Params.w > 0.5);
    return float4(rgb, a * (1.0 - input.vExtra.y));
}
