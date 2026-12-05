struct CompositeParameters
{
    float4 OutlineColor;
    float4 Params;
    float4 Mode;
};

[[vk::binding(0, 0)]] Texture2D<float4> FullCoverage;
[[vk::binding(1, 0)]] Texture2D<float4> VisibleCoverage;
[[vk::binding(2, 0)]] Texture2D<float4> VisibleDepth;
[[vk::binding(3, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(4, 0)]] SamplerState PointSamp;
[[vk::binding(5, 0)]] SamplerState LinearSamp;
[[vk::binding(6, 0)]] ConstantBuffer<CompositeParameters> Composite;

struct ReferenceVaryings
{
    [[vk::location(0)]] float2 coordinate : TEXCOORD0;
    float4 clipPosition : SV_Position;
};

// Reading VertexIndex directly avoids Slang's DrawParameters capability on Vulkan.
[ForceInline]
uint referenceVertexIndex(uint vertexId)
{
    __target_switch
    {
    case spirv:
        return spirv_asm { result:$$uint = OpLoad builtin(VertexIndex:uint); };
    default:
        return vertexId;
    }
}

[shader("vertex")]
ReferenceVaryings referenceVertex(uint vertexId : SV_VertexID)
{
    uint index = referenceVertexIndex(vertexId);
    float2 p = float2(uint2(index << 1u, index) & 2u);
    ReferenceVaryings output;
    output.coordinate = p;
    output.clipPosition = float4(p * 2.0 - 1.0, 0.0, 1.0);
    return output;
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 inputUv : TEXCOORD0) : SV_Target0
{
    float2 uv = float2(inputUv.x, 1.0 - inputUv.y);
    float centerCoverage = Composite.Mode.x > 0.5
        ? FullCoverage.SampleLevel(PointSamp, uv, 0.0).r
        : FullCoverage.Sample(LinearSamp, uv).r;
    if (centerCoverage > 0.001) return 0.0;

    float2 pixel = Composite.Params.xy;
    float width = Composite.Params.z + Composite.Mode.y;
    float backgroundDepth = Composite.Params.w;
    bool throughGeometry = Composite.Mode.w > 0.5;
    float sceneAtDestination = SceneDepth.SampleLevel(PointSamp, uv, 0.0).r;
    bool destinationIsBackground = abs(sceneAtDestination - backgroundDepth) < 0.00001;
    float coverage = 0.0;
    int radius = int(ceil(width + 0.5));
    for (int y = -radius; y <= radius; y++)
    {
        for (int x = -radius; x <= radius; x++)
        {
            if (x == 0 && y == 0) continue;
            float2 pixelDistance = max(abs(float2(x, y)) - 0.5, 0.0);
            float radial = clamp(width + 0.5 - length(pixelDistance), 0.0, 1.0);
            if (radial <= 0.0) continue;
            float2 sourceUv = uv + float2(x, y) * pixel;
            if (throughGeometry)
            {
                float full = Composite.Mode.x > 0.5
                    ? FullCoverage.SampleLevel(PointSamp, sourceUv, 0.0).r
                    : FullCoverage.SampleLevel(LinearSamp, sourceUv, Composite.Mode.z).r;
                coverage = max(coverage, sqrt(full) * radial);
                continue;
            }
            float visible = Composite.Mode.x > 0.5
                ? VisibleCoverage.SampleLevel(PointSamp, sourceUv, 0.0).r
                : VisibleCoverage.SampleLevel(LinearSamp, sourceUv, Composite.Mode.z).r;
            if (visible <= 0.001) continue;
            float pointVisible = VisibleCoverage.SampleLevel(PointSamp, sourceUv, 0.0).r;
            if (pointVisible <= 0.001) continue;
            float resolvedDepth = VisibleDepth.SampleLevel(PointSamp, sourceUv, 0.0).r;
            float targetDepth = (resolvedDepth - (1.0 - pointVisible) * backgroundDepth) / pointVisible;
            if (!destinationIsBackground && targetDepth > sceneAtDestination + 0.0000002) continue;
            coverage = max(coverage, sqrt(visible) * radial);
        }
    }
    return float4(Composite.OutlineColor.rgb, Composite.OutlineColor.a * coverage);
}
