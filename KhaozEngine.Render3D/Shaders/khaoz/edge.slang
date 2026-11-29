module "khaoz.edge";

public struct EdgeParams
{
    public float4 OutlineColor;
    public float4 Texel;
    public float4 Thresh;
    public float4 Fade;
};

// Mirrors OutlineMath.LinearizeDepth.
public float linearizeDepth(float d, float near, float far)
{
    return (near * far) / (far - d * (far - near));
}

public float edgeWeight(Texture2D normalTex, Texture2D depthTex, SamplerState samp,
                        float2 nuv, float4 texel, float4 thresh, float4 fade, float3 n0, float d0)
{
    bool persp = texel.z > 0.5;
    float near = thresh.z, far = thresh.w;
    float2 ex = float2(texel.x, 0.0), ey = float2(0.0, texel.y);

    float3 nL = normalTex.Sample(samp, nuv - ex).rgb * 2.0 - 1.0;
    float3 nR = normalTex.Sample(samp, nuv + ex).rgb * 2.0 - 1.0;
    float3 nU = normalTex.Sample(samp, nuv + ey).rgb * 2.0 - 1.0;
    float3 nD = normalTex.Sample(samp, nuv - ey).rgb * 2.0 - 1.0;
    float dL = depthTex.Sample(samp, nuv - ex).r;
    float dR = depthTex.Sample(samp, nuv + ex).r;
    float dU = depthTex.Sample(samp, nuv + ey).r;
    float dD = depthTex.Sample(samp, nuv - ey).r;

    float edge = 0.0;
    if ((1.0 - dot(nL, n0)) > thresh.y || (1.0 - dot(nR, n0)) > thresh.y ||
        (1.0 - dot(nU, n0)) > thresh.y || (1.0 - dot(nD, n0)) > thresh.y)
        edge = 1.0;

    float lin0 = persp ? linearizeDepth(d0, near, far) : d0;
    if (persp)
    {
        // Relative view-depth curvature catches silhouettes without outlining a smooth grazing plane.
        float lL = linearizeDepth(dL, near, far), lR = linearizeDepth(dR, near, far);
        float lU = linearizeDepth(dU, near, far), lD = linearizeDepth(dD, near, far);
        float lap = max(abs(lL + lR - 2.0 * lin0), abs(lU + lD - 2.0 * lin0));
        if (lap > thresh.x * lin0) edge = 1.0;
        if (texel.w > 0.5) edge *= 1.0 - smoothstep(fade.x, fade.y, lin0);
    }
    else
    {
        if (abs(dL - d0) > thresh.x || abs(dR - d0) > thresh.x ||
            abs(dU - d0) > thresh.x || abs(dD - d0) > thresh.x)
            edge = 1.0;
    }
    return edge;
}
