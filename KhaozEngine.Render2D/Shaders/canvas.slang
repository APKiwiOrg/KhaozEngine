import khaoz.canvas_shapes;
import khaoz.canvas_fill;
import khaoz.canvas_clips;
import khaoz.canvas_shadow;

struct CanvasInstance
{
    float4 bounds;
    float4 geometry;
    float4 radii;
    float4 color;
    float4 parameters;
    float4 extra[3];
    uint4 meta;
    float4 forwardX;
    float4 forwardY;
    float4 inverseX;
    float4 inverseY;
    uint4 scopeMeta;
};

struct CanvasView
{
    float2 inverseExtent;
};

struct CanvasFragment
{
    nointerpolation uint row : TEXCOORD0;
    float2 uv : TEXCOORD1;
    float4 color : TEXCOORD2;
    nointerpolation uint plain : TEXCOORD3;
    nointerpolation float4 edges : TEXCOORD4;
    nointerpolation float4 paint : TEXCOORD5;
    nointerpolation float4 source : TEXCOORD6;
    nointerpolation uint way : TEXCOORD7;
    nointerpolation float4 second : TEXCOORD8;
    nointerpolation float3 adjustment : TEXCOORD9;
    nointerpolation float4 frameData : TEXCOORD10;
    nointerpolation float4 frameRange : TEXCOORD11;
    float4 position : SV_Position;
};

[[vk::binding(0, 0)]] ByteAddressBuffer Instances;
[[vk::binding(1, 0)]] ConstantBuffer<CanvasView> View;
[[vk::binding(2, 0)]] ByteAddressBuffer Fills;
[[vk::binding(3, 0)]] ByteAddressBuffer Clips;
[[vk::binding(4, 0)]] ByteAddressBuffer Quads;
[[vk::binding(0, 1)]] Texture2D<float4> Picture;
[[vk::binding(1, 1)]] SamplerState PictureSampler;
[[vk::binding(2, 1)]] Texture2D<float4> MaskPicture;
[[vk::binding(3, 1)]] SamplerState MaskSampler;

static const uint Box = 1;
static const uint Image = 2;
static const uint Frame = 3;
static const uint Arc = 4;
static const uint Triangles = 5;
static const uint LayerComposite = 256;
static const uint Shadow = 10;
static const uint Letter = 13;
static const uint PlainKind = 511u;
static const uint PixelEdges = 512u;
static const uint PlainAdditive = 1024u;
static const uint PicturePaint = 128u;
static const uint PremultipliedPicture = 256u;
static const uint PlainQuad = 1;
static const uint FrameQuad = 2;
static const uint PictureQuad = 3;
static const uint ColorQuad = 4;
static const uint GradientQuad = 5;
static const uint ShadowYQuad = 6;
static const uint FrameSampleQuad = 7;
static const uint PictureSampleQuad = 8;
static const uint CopyQuad = 9;
static const uint CopyTintQuad = 10;
static const uint CopyPeriodMask = 32767u;
static const uint CopyAdditive = 1u << 30;
static const uint CopyStraight = 1u << 31;
static const uint FramePartShift = 16u;

[ForceInline]
uint absoluteVertexIndex(uint vertex)
{
    // Vulkan vertex indices must include the draw's first vertex.
    __target_switch
    {
    case spirv:
        return spirv_asm { result:$$uint = OpLoad builtin(VertexIndex:uint); };
    default:
        return vertex;
    }
}

CanvasInstance readInstance(uint row)
{
    uint offset = row * 224u;
    CanvasInstance item;
    item.bounds = asfloat(Instances.Load4(offset));
    item.geometry = asfloat(Instances.Load4(offset + 16u));
    item.radii = asfloat(Instances.Load4(offset + 32u));
    item.color = asfloat(Instances.Load4(offset + 48u));
    item.parameters = asfloat(Instances.Load4(offset + 64u));
    item.extra[0] = asfloat(Instances.Load4(offset + 80u));
    item.extra[1] = asfloat(Instances.Load4(offset + 96u));
    item.extra[2] = asfloat(Instances.Load4(offset + 112u));
    item.meta = Instances.Load4(offset + 128u);
    item.forwardX = asfloat(Instances.Load4(offset + 144u));
    item.forwardY = asfloat(Instances.Load4(offset + 160u));
    item.inverseX = asfloat(Instances.Load4(offset + 176u));
    item.inverseY = asfloat(Instances.Load4(offset + 192u));
    item.scopeMeta = Instances.Load4(offset + 208u);
    return item;
}

void pictureQuad(inout CanvasFragment result, uint offset, uint4 meta, float2 point, uint part, float4 parameters)
{
    float4 bounds = asfloat(Instances.Load4(offset));
    float2 local = mapPoint(asfloat(Instances.Load4(offset + 176u)), asfloat(Instances.Load4(offset + 192u)), point);
    float2 relative = local - bounds.xy;
    result.source = asfloat(Instances.Load4(offset + 64u));
    result.plain = meta.y;
    result.paint = asfloat(Instances.Load4(offset + 48u));
    if (result.way == FrameQuad || result.way == FrameSampleQuad)
    {
        uint2 section = uint2(part & 3u, (part >> 2) & 3u);
        float4 margins = asfloat(Instances.Load4(offset + 80u));
        float2 low = select(section == 0, 0, select(section == 1, margins.xy, 1 - margins.zw));
        float2 high = select(section == 2, 1, select(section == 1, 1 - margins.zw, margins.xy));
        float2 fraction = (relative - parameters.xy) / parameters.zw + float2(section == 2);
        result.uv = lerp(low, high, fraction);
        float2 inset = 0;
        if ((meta.y & PremultipliedPicture) != 0)
        {
            uint width, height;
            Picture.GetDimensions(width, height);
            inset = min(0.5 / max(float2(width, height) * result.source.zw, 1), (high - low) * 0.5);
        }
        result.edges = float4(low + inset, high - inset);
        if (result.way == FrameSampleQuad)
        {
            result.plain |= part << FramePartShift;
            result.frameData = parameters;
            result.frameRange = float4(low, high);
        }
    }
    else
    {
        result.uv = relative / (bounds.zw - bounds.xy);
        result.edges = float4(0, 0, 1, 1);
    }
    if ((meta.y & PicturePaint) != 0)
    {
        result.adjustment.xy = asfloat(Instances.Load2(offset + 120u));
        if (meta.z != 0)
        {
            uint fill = (meta.z - 1u) * 208u;
            result.adjustment.z = asfloat(Fills.Load(fill + 32u));
            result.second = asfloat(Fills.Load4(fill + 16u));
        }
    }
}

float4 getFill(uint number, float4 plain, float2 p);

#if !defined(KHAOZ_CANVAS_COMPACT)
[shader("vertex")]
CanvasFragment vertexMain(uint vertex : SV_VertexID)
{
    const float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(1, 1),
        float2(0, 0), float2(1, 1), float2(0, 1)
    };
    vertex = absoluteVertexIndex(vertex);
    uint quadOffset = (vertex / 6u) * 48u;
    float4 quadBounds = asfloat(Quads.Load4(quadOffset));
    uint4 quadInfo = Quads.Load4(quadOffset + 16u);
    uint row = quadInfo.x;
    vertex %= 6u;
    uint offset = row * 224u;
    uint4 meta = Instances.Load4(offset + 128u);
    float4 color = asfloat(Instances.Load4(offset + 48u));
    CanvasFragment result;
    result.uv = 0;
    result.color = 0;
    result.plain = 0;
    result.edges = 0;
    result.paint = 0;
    result.source = 0;
    result.way = quadInfo.y;
    result.second = 0;
    result.adjustment = 0;
    result.frameData = 0;
    result.frameRange = 0;
    float2 point;
    if (meta.x == Triangles)
    {
        uint corner = vertex < 3 ? vertex : 0;
        float4 bounds = asfloat(Instances.Load4(offset));
        float4 third = asfloat(Instances.Load4(offset + 32u));
        float4 parameters = asfloat(Instances.Load4(offset + 64u));
        point = corner == 0 ? bounds.xy : (corner == 1 ? bounds.zw : third.xy);
        point = mapPoint(asfloat(Instances.Load4(offset + 144u)), asfloat(Instances.Load4(offset + 160u)), point);
        result.uv = corner == 0 ? third.zw : (corner == 1 ? parameters.xy : parameters.zw);
        result.color = corner == 0 ? color : asfloat(Instances.Load4(offset + 64u + 16u * corner));
    }
    else
    {
        float4 edges = asfloat(Instances.Load4(offset + 16u));
        float2 first = quadBounds.xy;
        float2 last = quadBounds.zw;
        point = lerp(first, last, corners[vertex]);
        if (result.way == CopyQuad || result.way == CopyTintQuad)
        {
            result.source = asfloat(Quads.Load4(quadOffset + 32u));
            result.plain = quadInfo.z;
            result.paint = color;
        }
        if (result.way == FrameQuad || result.way == PictureQuad ||
            result.way == FrameSampleQuad || result.way == PictureSampleQuad)
            pictureQuad(result, offset, meta, point, quadInfo.z, asfloat(Quads.Load4(quadOffset + 32u)));
        if (result.way == ColorQuad)
            result.color = asfloat(Quads.Load4(quadOffset + 32u));
        if (result.way == GradientQuad)
        {
            float2 p = mapPoint(asfloat(Instances.Load4(offset + 176u)), asfloat(Instances.Load4(offset + 192u)), point);
            result.color = getFill(meta.z, color, p);
            if ((meta.y & 1u) != 0)
                result.color.a = 0;
        }
        if (result.way == ShadowYQuad)
        {
            float4 inverseY = asfloat(Instances.Load4(offset + 192u));
            float local = dot(inverseY.xyz, float3(point, 1));
            float4 source = asfloat(Instances.Load4(offset + 80u));
            float sigma = asfloat(Instances.Load(offset + 76u));
            result.uv = (source.yw - local) / sigma;
            result.paint = color;
            result.plain = meta.y & 1u;
        }
        if (result.way == PlainQuad)
        {
            result.edges = edges;
            result.plain = meta.x;
            if (all(result.edges == float4(first, last)))
                result.plain |= PixelEdges;
            if ((meta.y & 1u) != 0)
                result.plain |= PlainAdditive;
            bool single = meta.x == Box || meta.x == Letter;
            result.paint = single ? premultiply(color, 1, (meta.y & 1u) != 0) : color;
            if (meta.x == Letter)
                result.source = asfloat(Instances.Load4(offset + 64u));
            if (!single)
            {
                float2 axes = asfloat(uint2(Instances.Load(offset + 176u), Instances.Load(offset + 196u)));
                float2 uv = (point - edges.xy) / (edges.zw - edges.xy);
                result.uv = select(axes < 0, 1 - uv, uv);
                result.source = asfloat(Instances.Load4(offset + 64u));
                if ((result.plain & PixelEdges) != 0)
                    result.uv = result.source.xy + result.source.zw * result.uv;
            }
        }
    }
    float2 device = point * View.inverseExtent;
    result.position = float4(device.x - 1, 1 - device.y, 0, 1);
    result.row = row;
    return result;
}

// The place of a letter on its page belongs to whole pixels, so no sampler takes part.
#endif

float letterCoverage(float2 devicePoint, float2 page)
{
    return MaskPicture.Load(int3(int2(devicePoint + page), 0)).r;
}

float4 plainFragment(CanvasFragment input)
{
    uint kind = input.plain & PlainKind;
    bool whole = (input.plain & PixelEdges) != 0;
    float coverage = whole ? 1 : rectCoverage(input.edges, input.position.xy);
    if (kind == Box)
        return input.paint * coverage;
    if (kind == Letter)
        return input.paint * (coverage * letterCoverage(input.position.xy, input.source.xy));
    float2 uv = whole ? input.uv : input.source.xy + input.source.zw * saturate(input.uv);
    float4 sampleColor = Picture.SampleLevel(PictureSampler, uv, 0);
    if (kind == LayerComposite)
        return sampleColor * (input.paint.a * coverage);
    return premultiply(input.paint * sampleColor, coverage, (input.plain & PlainAdditive) != 0);
}

float4 getFill(uint number, float4 plain, float2 p)
{
    if (number == 0)
        return float4(plain.rgb * plain.a, plain.a);
    uint offset = (number - 1u) * 208u;
    uint4 meta = Fills.Load4(offset);
    float4 color = fillColor(Fills, offset, meta, p);
    if (meta.z != 0)
    {
        float4 tile = asfloat(Fills.Load4(offset + 32u));
        float2 uv = (p - tile.xy) / tile.zw;
        float4 pixel = Picture.SampleLevel(PictureSampler, uv, 0);
        color *= float4(pixel.rgb * pixel.a, pixel.a);
    }
    return color;
}

float4 samplePicture(float4 source, float2 location, bool premultiplied)
{
    float4 pixel = Picture.SampleLevel(PictureSampler, source.xy + source.zw * location, 0);
    if (!premultiplied)
        pixel.rgb *= pixel.a;
    return pixel;
}

float4 tintPicture(float4 pixel, float4 tint, float2 adjustment, float coverage, bool paint, bool additive)
{
    pixel.rgb *= tint.rgb;
    if (paint)
    {
        float luminance = dot(pixel.rgb, float3(0.2126, 0.7152, 0.0722));
        pixel.rgb = lerp(pixel.rgb, luminance.xxx, adjustment.x);
        pixel.rgb = min(pixel.rgb * (1 + adjustment.y), pixel.aaa);
    }
    pixel *= tint.a * coverage;
    if (additive)
        pixel.a = 0;
    return pixel;
}

float4 shortPicture(CanvasFragment input)
{
    uint flags = input.plain;
    bool additive = (flags & 1u) != 0;
    float2 uv = input.uv;
    if (input.way == FrameSampleQuad || input.way == PictureSampleQuad)
    {
        uint offset = input.row * 224u;
        float4 bounds = asfloat(Instances.Load4(offset));
        float2 p = mapPoint(asfloat(Instances.Load4(offset + 176u)), asfloat(Instances.Load4(offset + 192u)),
            input.position.xy);
        float2 relative = clamp(p - bounds.xy, 0, bounds.zw - bounds.xy);
        if (input.way == FrameSampleQuad)
        {
            uint part = flags >> FramePartShift;
            uint2 section = uint2(part & 3u, (part >> 2) & 3u);
            float2 fraction = (relative - input.frameData.xy) / input.frameData.zw;
            fraction = select(section == 2, 1 + fraction, fraction);
            fraction = select(bool2((part & 16u) != 0, (part & 32u) != 0), frac(fraction), fraction);
            uv = lerp(input.frameRange.xy, input.frameRange.zw, fraction);
        }
        else
            uv = relative / (bounds.zw - bounds.xy);
    }
    float2 location = clamp(uv, input.edges.xy, input.edges.zw);
    if ((flags & (PicturePaint | PremultipliedPicture)) == 0)
        return premultiply(input.paint * Picture.SampleLevel(PictureSampler,
            input.source.xy + input.source.zw * location, 0), 1, additive);
    bool premultiplied = (flags & PremultipliedPicture) != 0;
    float share = input.adjustment.z;
    float4 pixel = samplePicture(input.source, location, premultiplied);
    if (share > 0)
    {
        float4 second = samplePicture(input.second, location, premultiplied);
        pixel = share == 1 ? second : lerp(pixel, second, share);
    }
    return tintPicture(pixel, input.paint, input.adjustment.xy, 1, (flags & PicturePaint) != 0, additive);
}

float4 paintPicture(CanvasInstance item, float2 location, float coverage, bool additive)
{
    bool premultiplied = (item.meta.y & PremultipliedPicture) != 0;
    bool paint = (item.meta.y & PicturePaint) != 0;
    float4 pixel = samplePicture(item.parameters, location, premultiplied);
    if (paint && item.meta.z != 0)
    {
        uint offset = (item.meta.z - 1u) * 208u;
        float share = asfloat(Fills.Load(offset + 32u));
        if (share > 0)
        {
            float4 source = asfloat(Fills.Load4(offset + 16u));
            float4 second = samplePicture(source, location, premultiplied);
            pixel = share == 1 ? second : lerp(pixel, second, share);
        }
    }
    return tintPicture(pixel, item.color, item.extra[2].zw, coverage, paint, additive);
}

int classifyShape(float value, float radius)
{
    if (value > radius) return -1;
    if (value < -radius) return 1;
    return 0;
}

float coverageDistance(CanvasInstance item, float2 point)
{
    return item.meta.x == Arc
        ? arcDistance(point - item.bounds.xy, item.parameters)
        : roundedDistance(item.bounds, item.radii, point);
}

float2 shapeCoverage(CanvasInstance item, float2 devicePoint, float2 p, float4 innerBounds, float4 innerRadii)
{
    bool axisAligned = item.inverseX.y == 0 && item.inverseY.x == 0;
    bool hasBorder = item.meta.x == Box && item.parameters.x > 0;
    bool hasInterior = hasBorder && all(innerBounds.zw > innerBounds.xy);
    bool rectangle = item.meta.x == Box || item.meta.x == Image || item.meta.x == Frame || item.meta.x == LayerComposite;
    if (item.scopeMeta.z != 0 && axisAligned && rectangle && all(item.radii == 0))
    {
        float outer = rectCoverage(item.geometry, devicePoint);
        if (!hasInterior)
            return float2(outer, 0);
        float2 first = mapPoint(item.forwardX, item.forwardY, innerBounds.xy);
        float2 last = mapPoint(item.forwardX, item.forwardY, innerBounds.zw);
        float4 inner = float4(max(min(first, last), item.geometry.xy), min(max(first, last), item.geometry.zw));
        return float2(outer, rectCoverage(inner, devicePoint));
    }
    uint clipIndex = item.scopeMeta.x;
    int clipClass = clipRegion(Clips, clipIndex, devicePoint);
    if (clipClass < 0)
        return 0;

    bool coverQuad = item.meta.x == Triangles || item.meta.x == Letter;
    float2 pixelSize = abs(float2(item.inverseX.x, item.inverseY.y));
    if (clipClass > 0 && axisAligned && (item.meta.x != Arc || all(pixelSize == 1)))
    {
        float outer = coverQuad ? 1
            : (item.meta.x == Arc ? arcCoverage(item.bounds.xy, item.parameters, p) : roundedCoverage(item.bounds, item.radii, p, pixelSize));
        float inner = hasInterior ? roundedCoverage(innerBounds, innerRadii, p, pixelSize) : 0;
        return float2(outer, min(inner, outer));
    }

    float pixelRadius = localPixelRadius(item.inverseX, item.inverseY);
    int outerClass = coverQuad ? 1 : classifyShape(coverageDistance(item, p), pixelRadius);
    if (outerClass < 0)
        return 0;
    int innerClass = hasInterior ? classifyShape(roundedDistance(innerBounds, innerRadii, p), pixelRadius) : -1;
    if (outerClass > 0 && clipClass > 0 && innerClass != 0)
        return float2(1, innerClass > 0 ? 1 : 0);

    float2 coverage = 0;
    for (int y = 0; y < 8; ++y)
    {
        for (int x = 0; x < 8; ++x)
        {
            float2 deviceSample = devicePoint + (float2(x, y) + 0.5) / 8 - 0.5;
            float2 localSample = mapPoint(item.inverseX, item.inverseY, deviceSample);
            bool inside = (clipClass > 0 || clipContains(Clips, clipIndex, deviceSample))
                && (outerClass > 0 || coverageDistance(item, localSample) <= 0);
            if (inside)
            {
                coverage.x += 1;
                if (innerClass > 0 || (innerClass == 0 && roundedDistance(innerBounds, innerRadii, localSample) <= 0))
                    coverage.y += 1;
            }
        }
    }
    return coverage / 64;
}

float shadowAt(CanvasInstance item, float2 p)
{
    bool original = roundedDistance(item.bounds, item.radii, p) <= 0;
    bool inset = (item.meta.y & 32u) != 0;
    bool knockout = (item.meta.y & 64u) != 0;
    if ((inset && !original) || (knockout && original && !inset))
        return 0;
    float4 source = item.extra[0];
    float4 radii = item.extra[1];
    float sigma = item.parameters.w;
    float blurred = 0;
    if (all(source.zw > source.xy))
        blurred = sigma > 0 ? gaussianRoundedBox(p, source, radii, sigma)
            : (roundedDistance(source, radii, p) <= 0 ? 1 : 0);
    return inset ? 1 - blurred : blurred;
}

float shadowCoverage(CanvasInstance item, float2 devicePoint, float2 p)
{
    int clipClass = clipRegion(Clips, item.scopeMeta.x, devicePoint);
    if (clipClass < 0)
        return 0;
    float pixelRadius = localPixelRadius(item.inverseX, item.inverseY);
    float originalDistance = roundedDistance(item.bounds, item.radii, p);
    if ((((item.meta.y & 32u) != 0) && originalDistance > pixelRadius) ||
        (((item.meta.y & 64u) != 0) && originalDistance < -pixelRadius))
        return 0;
    bool boundary = (item.meta.y & 96u) != 0 && abs(originalDistance) <= pixelRadius;
    bool hard = item.parameters.w == 0;
    if (clipClass > 0 && !boundary)
    {
        if (item.parameters.w >= 0.6)
            return shadowAt(item, p);
        if (hard && abs(roundedDistance(item.extra[0], item.extra[1], p)) > pixelRadius)
            return shadowAt(item, p);
    }

    int samples = hard ? 16 : 4;
    float coverage = 0;
    for (int y = 0; y < samples; ++y)
    {
        for (int x = 0; x < samples; ++x)
        {
            float2 deviceSample = devicePoint + (float2(x, y) + 0.5) / samples - 0.5;
            if (clipClass > 0 || clipContains(Clips, item.scopeMeta.x, deviceSample))
                coverage += shadowAt(item, mapPoint(item.inverseX, item.inverseY, deviceSample));
        }
    }
    return coverage / (samples * samples);
}

float4 copyTexel(float2 position, float4 coordinates, uint flags)
{
    if ((flags & (CopyAdditive - 1u)) == 0)
        return Picture.Load(int3(int2(position) + int2(coordinates.xy), 0));
    int2 pixel = int2(position) - int2(coordinates.xy);
    int2 period = int2(flags & CopyPeriodMask, (flags >> 15u) & CopyPeriodMask);
    if (period.x != 0)
        pixel.x %= period.x;
    if (period.y != 0)
        pixel.y %= period.y;
    return Picture.Load(int3(pixel + int2(coordinates.zw), 0));
}

float4 tintTexel(float4 color, float4 tint, uint flags)
{
    bool additive = (flags & CopyAdditive) != 0;
    if ((flags & CopyStraight) != 0)
        return premultiply(color * tint, 1, additive);
    color.rgb *= tint.rgb;
    color *= tint.a;
    if (additive)
        color.a = 0;
    return color;
}

float4 copyFragment(CanvasFragment input)
{
    float4 pixel = copyTexel(input.position.xy, input.source, input.plain);
    return input.way == CopyQuad ? pixel : tintTexel(pixel, input.paint, input.plain);
}

float4 shortFragment(CanvasFragment input)
{
    if (input.way == CopyQuad || input.way == CopyTintQuad)
        return copyFragment(input);
    if (input.way == ColorQuad || input.way == GradientQuad)
        return input.color;
    if (input.way == ShadowYQuad)
        return premultiply(input.paint, gaussianStraightEdge(input.uv), input.plain != 0);
    if (input.way == PlainQuad)
        return plainFragment(input);
    return shortPicture(input);
}

#if defined(KHAOZ_CANVAS_COMPACT)
struct CompactCanvasFragment
{
    nointerpolation uint2 code : TEXCOORD0;
    nointerpolation float4 tint : TEXCOORD1;
    nointerpolation float4 coordinates : TEXCOORD2;
    float4 position : SV_Position;
};

[shader("vertex")]
CompactCanvasFragment vertexMain(uint vertex : SV_VertexID)
{
    const float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(1, 1),
        float2(0, 0), float2(1, 1), float2(0, 1)
    };
    vertex = absoluteVertexIndex(vertex);
    uint quad = (vertex / 6u) * 48u;
    float4 bounds = asfloat(Quads.Load4(quad));
    uint4 piece = Quads.Load4(quad + 16u);
    float2 device = lerp(bounds.xy, bounds.zw, corners[vertex % 6u]) * View.inverseExtent;
    CompactCanvasFragment result;
    result.position = float4(device.x - 1, 1 - device.y, 0, 1);
    result.code = piece.yz;
    result.coordinates = 0;
    result.tint = 0;
    uint row = piece.x * 224u;
    if (piece.y == CopyQuad || piece.y == CopyTintQuad)
    {
        result.coordinates = asfloat(Quads.Load4(quad + 32u));
        if (piece.y == CopyTintQuad)
            result.tint = asfloat(Instances.Load4(row + 48u));
    }
    else if (piece.y == PlainQuad)
    {
        uint2 meta = Instances.Load2(row + 128u);
        result.tint = premultiply(asfloat(Instances.Load4(row + 48u)), 1, (meta.y & 1u) != 0);
        if (meta.x == Letter)
        {
            result.code.x = Letter;
            result.coordinates.xy = asfloat(Instances.Load2(row + 64u));
        }
    }
    else
        result.tint = asfloat(Quads.Load4(quad + 32u));
    return result;
}

[shader("fragment")]
float4 fragmentMain(CompactCanvasFragment input) : SV_Target0
{
    if (input.code.x == CopyQuad || input.code.x == CopyTintQuad)
    {
        float4 pixel = copyTexel(input.position.xy, input.coordinates, input.code.y);
        return input.code.x == CopyQuad ? pixel : tintTexel(pixel, input.tint, input.code.y);
    }
    if (input.code.x == Letter)
        return input.tint * letterCoverage(input.position.xy, input.coordinates.xy);
    return input.tint;
}
#else
[shader("fragment")]
float4 fragmentMain(CanvasFragment input) : SV_Target0
{
#if defined(KHAOZ_CANVAS_SHORT)
    return shortFragment(input);
#else
    if (input.way != 0)
        return shortFragment(input);
    CanvasInstance item = readInstance(input.row);
    float2 devicePoint = input.position.xy;
    float2 p = mapPoint(item.inverseX, item.inverseY, devicePoint);
    uint kind = item.meta.x;
    bool additive = (item.meta.y & 1u) != 0;
    if (kind == Shadow)
        return premultiply(item.color, shadowCoverage(item, devicePoint, p), additive);

    float2 border = item.parameters.xx;
    if ((item.meta.y & 2u) != 0)
        border.y = item.parameters.y;
    float4 innerBounds = item.bounds + float4(border, -border);
    float4 innerRadii = max(item.radii - max(border.x, border.y), 0);
    float2 coverage = shapeCoverage(item, devicePoint, p, innerBounds, innerRadii);
    if (kind == Triangles)
    {
        float4 color = input.color;
        if (item.meta.w != 0)
            color *= Picture.SampleLevel(PictureSampler, input.uv, 0);
        return premultiply(color, coverage.x, additive);
    }
    if (kind == Letter)
    {
        float letterShape = item.scopeMeta.x == 0 ? rectCoverage(item.geometry, devicePoint) : coverage.x;
        return premultiply(item.color, letterShape * letterCoverage(devicePoint, item.parameters.xy), additive);
    }
    if (kind == LayerComposite)
    {
        float2 uv = (p - item.bounds.xy) / (item.bounds.zw - item.bounds.xy);
        float2 margin = item.extra[1].xy;
        uv = clamp(uv * item.parameters.zw, margin, item.parameters.zw - margin);
        float mask = 1;
        if (item.meta.w != 0)
        {
            float4 bounds = item.extra[0];
            float2 maskUv = (p - bounds.xy) / (bounds.zw - bounds.xy);
            mask = MaskPicture.SampleLevel(MaskSampler, maskUv, 0).a;
        }
        return Picture.SampleLevel(PictureSampler, uv, 0) * (coverage.x * mask * item.color.a);
    }
    if (kind == Image || kind == Frame)
    {
        float2 extent = item.bounds.zw - item.bounds.xy;
        float2 relative = clamp(p - item.bounds.xy, 0, extent);
        float2 location = relative / extent;
        if (kind == Frame)
        {
            float2 inset = 0;
            if ((item.meta.y & PremultipliedPicture) != 0)
            {
                uint width, height;
                Picture.GetDimensions(width, height);
                inset = 0.5 / max(float2(width, height) * item.parameters.zw, 1);
            }
            location = frameUv(relative, extent, item.extra[0], item.extra[1], item.extra[2].xy, item.meta.y, inset);
        }
        if ((item.meta.y & (PicturePaint | PremultipliedPicture)) != 0)
            return paintPicture(item, location, coverage.x, additive);
        return premultiply(item.color * Picture.SampleLevel(PictureSampler,
            item.parameters.xy + item.parameters.zw * location, 0), coverage.x, additive);
    }
    float4 fill = getFill(item.meta.z, item.color, p);
    if (kind == Box && (item.meta.y & 2048u) != 0)
        fill = lerp(fill, getFill(item.meta.w, item.extra[1], p), item.parameters.z);
    if (additive)
        fill.a = 0;
    if (kind == Box && border.x > 0)
        return fill * coverage.y + premultiply(item.extra[0], coverage.x - coverage.y, additive);
    return fill * coverage.x;
#endif
}
#endif
