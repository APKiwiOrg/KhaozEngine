struct CanvasView
{
    float2 inverseExtent;
    float2 origin;
};

struct CanvasFragment
{
    nointerpolation uint row : TEXCOORD0;
    float4 position : SV_Position;
};

[[vk::binding(0, 0)]] ByteAddressBuffer Instances;
[[vk::binding(1, 0)]] ConstantBuffer<CanvasView> View;

[shader("vertex")]
CanvasFragment vertexMain(uint vertex : SV_VertexID, uint row : SV_InstanceID)
{
    const float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(1, 1),
        float2(0, 0), float2(1, 1), float2(0, 1)
    };
    float4 bounds = asfloat(Instances.Load4(row * 32u));
    float2 point = lerp(floor(bounds.xy), ceil(bounds.zw), corners[vertex]);
    float2 device = (point - View.origin) * View.inverseExtent;
    CanvasFragment result;
    result.position = float4(device.x - 1, 1 - device.y, 0, 1);
    result.row = row;
    return result;
}

[shader("fragment")]
float4 fragmentMain(CanvasFragment input) : SV_Target0
{
    uint offset = input.row * 32u;
    float4 bounds = asfloat(Instances.Load4(offset));
    float4 color = asfloat(Instances.Load4(offset + 16u));
    float2 lo = max(bounds.xy, input.position.xy - 0.5);
    float2 hi = min(bounds.zw, input.position.xy + 0.5);
    float2 extent = max(hi - lo, 0);
    float alpha = saturate(color.a) * extent.x * extent.y;
    return float4(color.rgb * alpha, alpha);
}
