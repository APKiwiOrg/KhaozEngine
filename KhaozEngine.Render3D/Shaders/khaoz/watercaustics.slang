module "khaoz.watercaustics";

public struct CausticBodyParameters
{
    public float4 CausticWindow;
    public float4 CausticAtlas;
    public float4 CausticRect;
    public float4 SunTravel;
    public float4 StillRay;
    public float4 WaveParams;
    public float4 DetailParams;
    public float4 SwellParams;
    public float4 SwellShape;
    public float4 RippleSpectrum;
    public float4 FootprintParams;
    public float4 RenderOrigin;
};

public static const float CausticFieldTexels = 512.0;

public float4 causticClip(float2 uv, float4 atlas)
{
    float atlasU = (atlas.x + uv.x) / atlas.y;
    return float4(2.0 * atlasU - 1.0, (1.0 - 2.0 * uv.y) * atlas.z, 0.0, 1.0);
}

public float2 causticQuadCorner(uint vertex)
{
    return float2((0x32u >> vertex) & 1u, (0x2Cu >> vertex) & 1u);
}
