import khaoz.fullscreen;
import khaoz.watercaustics;
import khaoz.waterrefraction;

[[vk::binding(0, 0)]] ConstantBuffer<CausticBodyParameters> CausticBody;
[[vk::binding(1, 0)]] Texture2D<float4> SurfaceField;
[[vk::binding(2, 0)]] SamplerState SurfaceFieldSampler;

struct SheetVertex
{
    [[vk::location(0)]] float3 instance : TEXCOORD0;
};

struct SheetVaryings
{
    [[vk::location(0)]] nointerpolation float4 density : TEXCOORD0;
    float4 position : SV_Position;
};

float2 causticCorner(float2 lattice, float sliceDepth, out float2 still)
{
    float cell = CausticBody.CausticWindow.w;
    float2 windowMin = CausticBody.CausticWindow.xy;
    still = clamp(windowMin + lattice * cell, CausticBody.CausticRect.xy, CausticBody.CausticRect.zw);

    // The last of the 513 lattice points must sample within its layer's 512 texels.
    float2 texel = clamp(((still - windowMin) / cell + 0.5) / CausticFieldTexels,
        0.5 / CausticFieldTexels, (CausticFieldTexels - 0.5) / CausticFieldTexels);
    float4 atlas = CausticBody.CausticAtlas;
    float4 field = SurfaceField.SampleLevel(SurfaceFieldSampler, float2((atlas.x + texel.x) / atlas.y, texel.y), 0.0);

    float3 normal = normalize(float3(field.z, 1.0, field.w));
    float3 travel = refract(CausticBody.SunTravel.xyz, normal, 1.0 / UnderwaterRefractiveIndex);
    float3 stillRay = CausticBody.StillRay.xyz;
    return field.xy + CausticBody.SunTravel.w * sliceDepth
        * (travel.xz / max(-travel.y, 0.1) - stillRay.xz / max(-stillRay.y, 0.1));
}

float causticCross(float2 a, float2 b)
{
    return a.x * b.y - a.y * b.x;
}

[shader("vertex")]
SheetVaryings vertexMain(SheetVertex input, uint vertexId : SV_VertexID)
{
    uint vertex = proceduralVertexIndex(vertexId);
    uint cell = vertex / 6u;
    uint role = vertex - cell * 6u;
    float2 lattice = input.instance.xy + float2(cell % 32u, cell / 32u);
    bool second = role >= 3u;
    float2 cornerA = lattice + (second ? float2(1.0, 0.0) : float2(0.0, 0.0));
    float2 cornerB = lattice + float2(0.0, 1.0);
    float2 cornerC = lattice + (second ? float2(1.0, 1.0) : float2(1.0, 0.0));

    float4 sliceMask = float4(int4(int(input.instance.z + 0.5)) == int4(0, 1, 2, 3));
    float sliceDepth = CausticBody.StillRay.w * dot(sliceMask, float4(0.125, 0.25, 0.5, 1.0));
    float2 sa, sb, sc;
    float2 da = causticCorner(cornerA, sliceDepth, sa);
    float2 db = causticCorner(cornerB, sliceDepth, sb);
    float2 dc = causticCorner(cornerC, sliceDepth, sc);

    // Landed area uses clamped local edges so it does not subtract large landed positions.
    float2 stillB = sb - sa, stillC = sc - sa;
    float oldArea = abs(causticCross(stillB, stillC)) * 0.5;
    float newArea = abs(causticCross(stillB + (db - da), stillC + (dc - da))) * 0.5;
    // Metal fast math leaves division by zero undefined for a collapsed landing.
    float density = oldArea > 0.0 ? min(oldArea / max(newArea, oldArea * (1.0 / 16.0)), 16.0) : 0.0;

    uint corner = role - (second ? 3u : 0u);
    float2 land = corner == 0u ? sa + da : (corner == 1u ? sb + db : sc + dc);
    SheetVaryings output;
    output.density = sliceMask * density;
    output.position = causticClip((land - CausticBody.CausticWindow.xy) * CausticBody.CausticWindow.z, CausticBody.CausticAtlas);
    return output;
}

[shader("fragment")]
float4 fragmentMain(SheetVaryings input) : SV_Target0
{
    return input.density;
}
