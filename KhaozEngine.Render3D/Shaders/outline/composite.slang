import khaoz.fullscreen;

struct CompositeParameters
{
    float4 OutlineColor;
    float4 Params;
    float4 Mode;
};

[[vk::binding(0, 0)]] Texture2D<float> FullCoverage;
[[vk::binding(1, 0)]] Texture2D<float> VisibleCoverage;
[[vk::binding(2, 0)]] Texture2D<float> VisibleDepth;
[[vk::binding(3, 0)]] Texture2D<float> SceneDepth;
[[vk::binding(4, 0)]] SamplerState PointSamp;
[[vk::binding(5, 0)]] SamplerState LinearSamp;
[[vk::binding(6, 0)]] ConstantBuffer<CompositeParameters> Composite;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 inputUv : TEXCOORD0) : SV_Target0
{
    float2 uv = float2(inputUv.x, 1.0 - inputUv.y);
    bool pixelated = Composite.Mode.x > 0.5;
    float centerCoverage = pixelated
        ? FullCoverage.SampleLevel(PointSamp, uv, 0.0)
        : FullCoverage.Sample(LinearSamp, uv);
    if (centerCoverage > 0.001) return 0.0;

    float2 pixel = Composite.Params.xy;
    float width = Composite.Params.z + Composite.Mode.y;
    float backgroundDepth = Composite.Params.w;
    bool throughGeometry = Composite.Mode.w > 0.5;
    float sceneAtDestination = SceneDepth.SampleLevel(PointSamp, uv, 0.0);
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
                float full = pixelated
                    ? FullCoverage.SampleLevel(PointSamp, sourceUv, 0.0)
                    : FullCoverage.SampleLevel(LinearSamp, sourceUv, Composite.Mode.z);
                coverage = max(coverage, sqrt(full) * radial);
                continue;
            }

            float visible = pixelated
                ? VisibleCoverage.SampleLevel(PointSamp, sourceUv, 0.0)
                : VisibleCoverage.SampleLevel(LinearSamp, sourceUv, Composite.Mode.z);
            if (visible <= 0.001) continue;
            float pointVisible = VisibleCoverage.SampleLevel(PointSamp, sourceUv, 0.0);
            if (pointVisible <= 0.001) continue;
            float resolvedDepth = VisibleDepth.SampleLevel(PointSamp, sourceUv, 0.0);
            float targetDepth = (resolvedDepth - (1.0 - pointVisible) * backgroundDepth) / pointVisible;
            if (!destinationIsBackground && targetDepth > sceneAtDestination + 0.0000002) continue;
            coverage = max(coverage, sqrt(visible) * radial);
        }
    }
    return float4(Composite.OutlineColor.rgb, Composite.OutlineColor.a * coverage);
}
