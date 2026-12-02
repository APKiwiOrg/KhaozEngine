import khaoz.atmosphere;
import khaoz.effectQuad;
import khaoz.fullscreen;

struct DecalFrameParameters
{
    float4x4 InvViewProj;
    float4 TimeQ;
    float4 RenderOrigin;
};

[[vk::binding(0, 0)]] Texture2D<float> DepthTex;
// Integer loads bypass the sampler, which remains part of the decal layout.
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<DecalFrameParameters> Frame;
[[vk::binding(3, 0)]] Texture2D<float4> NormalTex;
[[vk::binding(4, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(5, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(6, 0)]] SamplerState AtmoSkySampler;

static const float GroundNormalMinY = 0.5;

struct DecalVertex
{
    [[vk::location(0)]] float4 IScreenRect : TEXCOORD0;
    [[vk::location(1)]] float4 ICenter : TEXCOORD1;
    [[vk::location(2)]] float4 ISize : TEXCOORD2;
    [[vk::location(3)]] float4 IFill : TEXCOORD3;
    [[vk::location(4)]] float4 IOutline : TEXCOORD4;
    [[vk::location(5)]] float4 IParams : TEXCOORD5;
    [[vk::location(6)]] float4 IGate : TEXCOORD6;
    [[vk::location(7)]] float4 IPattern : TEXCOORD7;
    [[vk::location(8)]] float4 IEnergy : TEXCOORD8;
    [[vk::location(9)]] float4 IExtra : TEXCOORD9;
    [[vk::location(10)]] float4 IAccent : TEXCOORD10;
    [[vk::location(11)]] float4 IMisc : TEXCOORD11;
};

struct DecalVaryings
{
    [[vk::location(0)]] nointerpolation float4 Center : TEXCOORD0;
    [[vk::location(1)]] nointerpolation float4 Size : TEXCOORD1;
    [[vk::location(2)]] nointerpolation float4 Fill : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float4 Outline : TEXCOORD3;
    [[vk::location(4)]] nointerpolation float4 Params : TEXCOORD4;
    [[vk::location(5)]] nointerpolation float4 Gate : TEXCOORD5;
    [[vk::location(6)]] nointerpolation float4 PatternP : TEXCOORD6;
    [[vk::location(7)]] nointerpolation float4 Energy : TEXCOORD7;
    [[vk::location(8)]] nointerpolation float4 Extra : TEXCOORD8;
    [[vk::location(9)]] nointerpolation float4 Accent : TEXCOORD9;
    [[vk::location(10)]] nointerpolation float4 Misc : TEXCOORD10;
    float4 position : SV_Position;
};

[shader("vertex")]
DecalVaryings vertexMain(DecalVertex input, uint vertexId : SV_VertexID)
{
    float2 ndc = lerp(input.IScreenRect.xy, input.IScreenRect.zw, instancedQuadUv(vertexId));
    DecalVaryings output;
    output.Center = input.ICenter;
    output.Size = input.ISize;
    output.Fill = input.IFill;
    output.Outline = input.IOutline;
    output.Params = input.IParams;
    output.Gate = input.IGate;
    output.PatternP = input.IPattern;
    output.Energy = input.IEnergy;
    output.Extra = input.IExtra;
    output.Accent = input.IAccent;
    output.Misc = input.IMisc;
    output.position = float4(ndc, 1.0, 1.0);
    return output;
}

float sdCircle(float2 p, float r) { return length(p) - r; }
float sdRing(float2 p, float ri, float ro) { float d = length(p); return max(ri - d, d - ro); }
float sdBox(float2 p, float2 b) { float2 d = abs(p) - b; return length(max(d, 0.0)) + min(max(d.x, d.y), 0.0); }

bool planeHit(float2 ndcXY, float planeY, out float3 hit, out float tOut, out float3 ro, out float3 rd)
{
    float4 n4 = mul(Frame.InvViewProj, float4(ndcXY, 0.0, 1.0));
    float4 f4 = mul(Frame.InvViewProj, float4(ndcXY, 1.0, 1.0));
    ro = n4.xyz / n4.w;
    rd = f4.xyz / f4.w - ro;
    hit = float3(0.0);
    tOut = 0.0;
    if (abs(rd.y) < 1e-6) return false;
    tOut = (planeY - ro.y) / rd.y;
    if (tOut < 0.0) return false;
    hit = ro + rd * tOut;
    return true;
}

float2 crackPoint(float2 cell, float t)
{
    float2 h = float2(hash21(cell), hash21(cell + 91.7));
    return cell + 0.5 + 0.42 * sin(6.2831853 * h + t * float2(3.1, 2.3));
}

float crackBorderDist(float2 qp, float t, out float2 outCell)
{
    float2 n = floor(qp);
    float2 mg = float2(0.0), mr = float2(0.0);
    float md = 8.0;
    for (int j = -1; j <= 1; j++)
    for (int i = -1; i <= 1; i++)
    {
        float2 g = float2(float(i), float(j));
        float2 r = crackPoint(n + g, t) - qp;
        float d = dot(r, r);
        if (d < md) { md = d; mr = r; mg = g; }
    }
    outCell = n + mg;
    md = 8.0;
    for (int j = -2; j <= 2; j++)
    for (int i = -2; i <= 2; i++)
    {
        float2 g = mg + float2(float(i), float(j));
        float2 r = crackPoint(n + g, t) - qp;
        if (dot(mr - r, mr - r) > 1e-5)
            md = min(md, dot(0.5 * (mr + r), normalize(r - mr)));
    }
    return md;
}

float crackBorderDistCheap(float2 qp, float t, out float2 outCell)
{
    float2 n = floor(qp);
    float f1 = 8.0, f2 = 8.0;
    outCell = n;
    for (int j = -1; j <= 1; j++)
    for (int i = -1; i <= 1; i++)
    {
        float2 g = float2(float(i), float(j));
        float d = length(crackPoint(n + g, t) - qp);
        if (d < f1) { f2 = f1; f1 = d; outCell = n + g; }
        else if (d < f2) { f2 = d; }
    }
    return (f2 - f1) * 0.5;
}

struct DecalTargets
{
    float4 color : SV_Target0;
#if KHAOZ_AMBIENT_BLOB
    float4 ambient : SV_Target1;
#endif
};

[shader("fragment")]
DecalTargets fragmentMain(DecalVaryings input)
{
    DecalTargets rejected = {};
    uint width, height;
    DepthTex.GetDimensions(width, height);
    // Top-left pixel centres match the raw inverse view-projection on every backend.
    int3 texel = int3(int2(input.position.xy), 0);
    float2 uv = input.position.xy / float2(width, height);
    float2 ndcXY = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float3 world = float3(0.0);
    bool onPlane = false;

    if (input.Extra.y > 0.5)
    {
        float3 hit, ro, rd;
        float t;
        if (!planeHit(ndcXY, input.Center.y, hit, t, ro, rd))
        {
            discard;
            return rejected;
        }
        world = hit;
        onPlane = true;
    }
    else
    {
        float depth = DepthTex.Load(texel);
        float4 wp = mul(Frame.InvViewProj, float4(ndcXY, depth, 1.0));
        float3 g = wp.xyz / wp.w;

        float gateLo = input.Gate.x - input.Gate.y;
        float gateHi = input.Gate.x + input.Gate.z;
        bool isGround = (g.y >= gateLo && g.y <= gateHi);

        // Under MSAA, the early blob pass runs before the normal target is resolved.
        if (Frame.TimeQ.w > 0.5)
        {
            float4 normal = NormalTex.Load(texel);
            if (normal.a < 0.03)
            {
                discard;
                return rejected;
            }
            isGround = isGround && normal.y * 2.0 - 1.0 >= GroundNormalMinY;
        }

        if (isGround)
        {
            world = g;
        }
        else if (input.Extra.w > 0.5)
        {
            float3 hit, ro, rd;
            float t;
            if (!planeHit(ndcXY, input.Center.y, hit, t, ro, rd))
            {
                discard;
                return rejected;
            }
            float tGeom = (g.y - ro.y) / rd.y;
            if (t > tGeom)
            {
                discard;
                return rejected;
            }
            world = hit;
            onPlane = true;
        }
        else
        {
            discard;
            return rejected;
        }
    }

    float2 q = world.xz - input.Center.xz;
    float c = cos(-input.Center.w), s = sin(-input.Center.w);
    float2 local = float2(q.x * c - q.y * s, q.x * s + q.y * c);

    int shape = int(input.Params.w + 0.5);
    float edge = max(input.Params.x, 1e-4);
    float fillFrac = clamp(input.Params.y, 0.0, 1.0);
    float sd;
    float swept;
    float halfDim;

    if (shape == 0)
    {
        sd = sdCircle(local, input.Size.x);
        swept = sdCircle(local, input.Size.x * fillFrac);
        halfDim = input.Size.x;
    }
    else if (shape == 1)
    {
        sd = sdRing(local, input.Size.x, input.Size.y);
        swept = sdRing(local, input.Size.x, input.Size.x + (input.Size.y - input.Size.x) * fillFrac);
        halfDim = (input.Size.y - input.Size.x) * 0.5;
    }
    else if (shape == 2)
    {
        float2 b = float2(input.Size.x, input.Size.y);
        float2 p = local - float2(input.Size.x, 0.0);
        sd = sdBox(p, b);
        swept = sdBox(p, float2(input.Size.x * fillFrac, input.Size.y));
        halfDim = input.Size.y;
    }
    else if (shape == 3)
    {
        float ang = atan2(local.y, local.x);
        float inAng = abs(ang) - input.Size.y;
        float inRad = length(local) - input.Size.x;
        sd = max(inRad, inAng);
        swept = max(length(local) - input.Size.x * fillFrac, inAng);
        halfDim = input.Size.x * 0.5;
    }
    else
    {
        float ang = atan2(local.y, local.x) - input.Size.z;
        ang += 6.2831853;
        ang -= 6.2831853 * floor(ang / 6.2831853);
        float band = abs(length(local) - input.Size.x) - input.Size.y;
        float halfSweep = input.Size.w * 0.5;
        float inAng = abs(ang - halfSweep) - halfSweep;
        sd = max(band, inAng);
        float sweptHalf = (input.Size.w * fillFrac) * 0.5;
        swept = max(band, abs(ang - sweptHalf) - sweptHalf);
        halfDim = input.Size.y;
    }

    float ero = input.Misc.y;
    if (ero > 0.0)
    {
        float en = vnoise(local * 2.7 + 31.7);
        if (Frame.TimeQ.y > 0.5) en = 0.65 * en + 0.35 * vnoise(local * 6.1 + 7.9);
        float bite = ero * 0.35 * max(halfDim, 0.0) * (1.0 - en);
        sd += bite;
        swept += bite;
    }

    float feather = max(input.Gate.w, 0.0);

    float cover = 1.0 - smoothstep(-feather, edge + feather, swept);
    float fillA = cover * input.Fill.a;

    float outlineA = (1.0 - smoothstep(edge, edge * 2.0 + feather * 0.5, abs(sd))) * input.Outline.a;

    if (input.Extra.x > 0.0)
    {
        float baseCover = 1.0 - smoothstep(-feather, edge + feather, sd);
        float baseA = baseCover * input.Fill.a * input.Extra.x;
        fillA = max(fillA, baseA);
        cover = max(cover, baseCover * input.Extra.x);
    }

    float3 fillRgb = input.Fill.rgb;
    float patIdx = input.PatternP.x;
    if (patIdx > 2.5 && cover > 0.0)
    {
        float cells = input.PatternP.z > 0.0 ? input.PatternP.z : 1.0;
        float t = Frame.TimeQ.x * input.PatternP.y;
        float2 qp = local * cells;
        float2 cellId;
        float bd = Frame.TimeQ.y > 0.5 ? crackBorderDist(qp, t, cellId) : crackBorderDistCheap(qp, t, cellId);
        float w = input.Misc.x > 0.0 ? input.Misc.x : 0.22;

        float pulse = 0.89 + 0.11 * sin(6.2831853 * (t + hash21(cellId + 7.3)));
        float glow = (1.0 - smoothstep(0.0, w, bd)) * pulse;
        float core = 1.0 - smoothstep(0.0, w * 0.35, bd);

        float3 crackRgb = lerp(input.Accent.rgb, float3(1.0), 0.75 * core) * (1.0 + 1.5 * core * pulse);
        fillRgb = lerp(input.Fill.rgb, crackRgb, clamp(glow, 0.0, 1.0));
        fillA = max(fillA, cover * input.Accent.a * glow);
    }
    else if (patIdx > 0.5 && fillA > 0.0)
    {
        float cells = input.PatternP.z > 0.0 ? input.PatternP.z : 1.0;
        float t = Frame.TimeQ.x * input.PatternP.y;
        float n;
        if (patIdx < 1.5)
        {
            float2 qp = local * cells;
            float2 drift = float2(t, t * 0.7);
            float2 warp = float2(vnoise(qp * 0.55 + drift * 0.6),
                             vnoise(qp * 0.55 - drift * 0.4 + 17.3)) - 0.5;
            n = vnoise(qp + warp * 2.6 + drift);
            if (Frame.TimeQ.y > 0.5)
                n = 0.62 * n + 0.38 * vnoise(qp * 2.3 + warp * 3.5 - float2(t * 1.3, -t));
        }
        else
        {
            float rr = length(local);
            float twist = rr * cells * 0.5 - t * 1.6;
            float cs2 = cos(twist), sn2 = sin(twist);
            float2 sp = float2(local.x * cs2 - local.y * sn2, local.x * sn2 + local.y * cs2) * cells;
            n = vnoise(sp + float2(0.0, t * 0.9));
            if (Frame.TimeQ.y > 0.5)
                n = 0.65 * n + 0.35 * vnoise(sp * 2.1 - float2(t * 1.1, t * 0.5));
        }

        float filaments = smoothstep(0.35, 0.75, n);
        fillA *= 0.35 + 0.95 * filaments;
    }

    if (input.PatternP.w > 0.0 && fillA > 0.0)
    {
        float hollowBand = edge * 3.0 + feather * 2.0;
        float depthIn = clamp(-swept / max(hollowBand, 1e-4), 0.0, 1.0);
        fillA *= 1.0 - input.PatternP.w * depthIn * depthIn;
    }

    float3 rgb = fillRgb;
    float a = fillA;

    rgb = lerp(rgb, input.Outline.rgb, outlineA <= 0.0 ? 0.0 : outlineA / max(outlineA + fillA, 1e-4));
    a = max(a, outlineA);

    if (input.Energy.x > 0.0)
    {

        float rim = (1.0 - smoothstep(0.0, edge * 1.5 + feather * 0.5, abs(sd))) * input.Energy.x;
        float shimmer = 0.85 + 0.15 * sin(Frame.TimeQ.x * 6.0 + input.Center.x + input.Center.z
            + Frame.RenderOrigin.x + Frame.RenderOrigin.z);
        rgb = lerp(rgb, input.Outline.rgb, clamp(rim * 0.6, 0.0, 1.0));
        a = max(a, rim * shimmer * input.Outline.a * 0.8);
    }
    if (input.Energy.y > 0.0)
    {

        float lead = 1.0 - smoothstep(0.0, edge * 2.0 + feather, abs(swept));
        rgb += input.Outline.rgb * (lead * input.Energy.y * 0.7);
        a = max(a, lead * input.Energy.y * 0.6 * input.Fill.a);
    }
    if (input.Energy.z > 0.0 && Frame.TimeQ.y > 0.5)
    {

        float bmask = 1.0 - smoothstep(0.0, edge * 3.0 + feather, abs(sd));
        float2 cell = floor(local * 11.0);
        float ph = hash21(cell + floor(Frame.TimeQ.x * 7.0));
        float tw = smoothstep(0.94, 0.995, ph);
        rgb += float3(1.0) * (bmask * tw * input.Energy.z);
        a = max(a, bmask * tw * input.Energy.z * 0.9);
    }
    if (input.Energy.w > 0.0)
    {

        float oband = 1.0 - smoothstep(edge, edge * 2.0 + feather, abs(sd));
        float seg = frac(atan2(local.y, local.x) * 1.2732395 + Frame.TimeQ.x * 0.45);
        float dash = smoothstep(0.32, 0.42, seg) * (1.0 - smoothstep(0.78, 0.88, seg));
        rgb = lerp(rgb, input.Outline.rgb, clamp(oband * dash * input.Energy.w * 0.85, 0.0, 1.0));
        a = max(a, oband * dash * input.Energy.w * input.Outline.a);
    }

    rgb = clamp(rgb, 0.0, Frame.TimeQ.z);

    rgb = clamp(rgb + input.Params.z, 0.0, Frame.TimeQ.z);

    if (onPlane) a *= 1.0 - input.Extra.z;
    if (a <= 0.001)
    {
        discard;
        return rejected;
    }

    a = clamp(a, 0.0, 1.0);
    float3 transmission;
    rgb = shadeAtmosphereFog(Atmosphere, AtmoSkyView, AtmoSkySampler, rgb, world,
        input.Misc.z > 0.5, Frame.RenderOrigin.w > 0.5, transmission);
    DecalTargets output;
    output.color = float4(rgb, a);
#if KHAOZ_AMBIENT_BLOB
    output.ambient = float4(0.0, 0.0, 0.0, output.color.a);
#endif
    return output;
}
