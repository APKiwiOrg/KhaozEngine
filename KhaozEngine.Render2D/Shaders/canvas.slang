import khaoz.canvas_shapes;
import khaoz.canvas_fill;

struct CanvasInstance
{
    float4 bounds;
    float4 geometry;
    float4 radii;
    float4 color;
    float4 parameters;
    float4 extra[3];
    uint4 meta;
};

struct CanvasView
{
    float2 inverseExtent;
    float2 origin;
};

struct CanvasFragment
{
    nointerpolation uint row : TEXCOORD0;
    float2 uv : TEXCOORD1;
    float4 color : TEXCOORD2;
    float4 position : SV_Position;
};

[[vk::binding(0, 0)]] ByteAddressBuffer Instances;
[[vk::binding(1, 0)]] ConstantBuffer<CanvasView> View;
[[vk::binding(2, 0)]] ByteAddressBuffer Fills;
[[vk::binding(0, 1)]] Texture2D<float4> Picture;
[[vk::binding(1, 1)]] SamplerState PictureSampler;

static const uint Box = 1;
static const uint Image = 2;
static const uint Frame = 3;
static const uint Arc = 4;
static const uint Triangles = 5;

CanvasInstance readInstance(uint row)
{
    uint offset = row * 144u;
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
    return item;
}

[shader("vertex")]
CanvasFragment vertexMain(uint vertex : SV_VertexID)
{
    const float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(1, 1),
        float2(0, 0), float2(1, 1), float2(0, 1)
    };
    uint row = vertex / 6u;
    vertex %= 6u;
    CanvasInstance item = readInstance(row);
    CanvasFragment result;
    result.uv = 0;
    result.color = 0;
    float2 point;
    if (item.meta.x == Triangles)
    {
        uint corner = vertex < 3 ? vertex : 0;
        point = corner == 0 ? item.bounds.xy : (corner == 1 ? item.bounds.zw : item.radii.xy);
        result.uv = corner == 0 ? item.radii.zw : (corner == 1 ? item.parameters.xy : item.parameters.zw);
        result.color = corner == 0 ? item.color : item.extra[corner - 1];
    }
    else
    {
        point = lerp(floor(item.geometry.xy), ceil(item.geometry.zw), corners[vertex]);
    }
    float2 device = (point - View.origin) * View.inverseExtent;
    result.position = float4(device.x - 1, 1 - device.y, 0, 1);
    result.row = row;
    return result;
}

float4 getFill(CanvasInstance item, float2 p)
{
    if (item.meta.z == 0)
        return item.color;
    uint offset = (item.meta.z - 1u) * 208u;
    uint4 meta = Fills.Load4(offset);
    float4 color = fillColor(Fills, offset, meta, p);
    if (meta.z != 0)
    {
        float4 tile = asfloat(Fills.Load4(offset + 32u));
        float2 uv = (p - tile.xy) / tile.zw;
        color *= Picture.SampleLevel(PictureSampler, uv, 0);
    }
    return color;
}

[shader("fragment")]
float4 fragmentMain(CanvasFragment input) : SV_Target0
{
    CanvasInstance item = readInstance(input.row);
    float2 p = input.position.xy;
    uint kind = item.meta.x;
    bool additive = (item.meta.y & 1u) != 0;
    if (kind == Triangles)
    {
        float4 color = input.color;
        if (item.meta.w != 0)
            color *= Picture.SampleLevel(PictureSampler, input.uv, 0);
        return premultiply(color, 1, additive);
    }
    if (kind == Arc)
        return premultiply(getFill(item, p), arcCoverage(item.bounds.xy, item.parameters, p), additive);

    float outer = roundedCoverage(item.bounds, item.radii, p);
    if (kind == Image || kind == Frame)
    {
        float2 extent = item.bounds.zw - item.bounds.xy;
        float2 relative = clamp(p - item.bounds.xy, 0, extent);
        float2 location = kind == Frame
            ? frameUv(relative, extent, item.extra[0], item.extra[1], item.extra[2].xy, item.meta.y)
            : relative / extent;
        return premultiply(item.color * Picture.SampleLevel(PictureSampler,
            item.parameters.xy + item.parameters.zw * location, 0), outer, additive);
    }

    float borderWidth = item.parameters.x;
    if (borderWidth <= 0)
        return premultiply(getFill(item, p), outer, additive);
    float4 innerBounds = item.bounds + float4(borderWidth, borderWidth, -borderWidth, -borderWidth);
    float inner = all(innerBounds.zw > innerBounds.xy)
        ? roundedCoverage(innerBounds, max(item.radii - borderWidth, 0), p)
        : 0;
    inner = min(inner, outer);
    return premultiply(getFill(item, p), inner, additive) + premultiply(item.extra[0], outer - inner, additive);
}
