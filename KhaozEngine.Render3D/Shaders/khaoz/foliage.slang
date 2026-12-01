module "khaoz.foliage";

import khaoz.motion;

public struct FoliageFrame
{
    public float4 FocusRadius;
    public float4 Density;
    public float4 FadeWind;
    public float4 WindTime;
    public float4 Interactors[4];
    public float4 Strengths;
    public float4 WindFade;
    public float4 Agitation;
    public float4 PrevFocus;
    public float4 PrevInteractors[4];
    public float4 PrevStrengths;
    public float4 PrevAgitation;
};

public struct FoliageVertex
{
    [[vk::location(0)]] public float3 position : TEXCOORD0;
    [[vk::location(1)]] public float3 normal : TEXCOORD1;
    [[vk::location(2)]] public float4 colour : TEXCOORD2;
    [[vk::location(3)]] public float2 uv : TEXCOORD3;
    [[vk::location(4)]] public float4 tangent : TEXCOORD4;
    [[vk::location(5)]] public float4 model0 : TEXCOORD5;
    [[vk::location(6)]] public float4 model1 : TEXCOORD6;
    [[vk::location(7)]] public float4 model2 : TEXCOORD7;
    [[vk::location(8)]] public float4 model3 : TEXCOORD8;
    [[vk::location(9)]] public float4 parameters : TEXCOORD9;
    [[vk::location(10)]] public float4 profile : TEXCOORD10;
};

public struct FoliagePose
{
    public float4 world;
    public float3x3 basis;
    public bool rejected;
};

public FoliagePose deformFoliage(FoliageVertex input, FoliageFrame foliage, float3 origin,
    float2 phaseOffset, float4x4 fadeViewProj, bool previous)
{
    float3 focus = previous ? foliage.PrevFocus.xyz : foliage.FocusRadius.xyz;
    float windTime = previous ? foliage.PrevFocus.w : foliage.WindTime.z;
    float metresPerPixel = previous ? foliage.WindFade.z : foliage.WindFade.y;
    float rank = input.parameters.x;
    float distanceToFocus = length(input.model3.xz - focus.xz);
    float cutoff = foliage.FocusRadius.w;
    float fadeStart = max(0.0, cutoff - foliage.WindTime.w);
    float inner = foliage.Density.z - foliage.Density.w;
    if (foliage.Density.x > foliage.Density.y && rank >= foliage.Density.y)
    {
        cutoff = inner + (foliage.Density.x - rank) / (foliage.Density.x - foliage.Density.y) * foliage.Density.w;
        fadeStart = max(inner, cutoff - min(foliage.FadeWind.x, foliage.Density.w));
    }
    float fade = cutoff > fadeStart ? saturate((distanceToFocus - fadeStart) / (cutoff - fadeStart)) : 0.0;
    float heightFade = 1.0 - fade * fade * (3.0 - 2.0 * fade);
    float4 translation = input.model3;
    translation.xyz -= origin;
    translation.xyz += input.model1.xyz * input.parameters.y * (1.0 - heightFade);
    float4 vertical = input.model1;
    vertical.xyz *= max(heightFade, 0.00001);
    float4x4 model = transpose(float4x4(input.model0, vertical, input.model2, translation));
    float4 world = mul(model, float4(input.position, 1.0));
    float invHeight = input.parameters.z;
    float bladeHeight = invHeight > 0.0 ? length(input.model1.xyz) / invHeight * heightFade : 0.0;
    float rootWeight = saturate((input.position.y - input.parameters.y) * invHeight);
    rootWeight *= rootWeight;
    float2 phasePosition = input.model3.xz + phaseOffset;
    float phase = dot(phasePosition, foliage.WindTime.xy) * foliage.FadeWind.w - windTime * foliage.FadeWind.z;
    float3 root = mul(model, float4(0.0, input.parameters.y, 0.0, 1.0)).xyz;
    float2 bend = foliage.WindTime.xy * (sin(phase) * 0.7 + sin(phase * 0.43 + 1.7) * 0.3)
        * foliage.FadeWind.y * bladeHeight * input.profile.z;
    if (foliage.WindFade.x > 0.0)
    {
        float fadeHeight = max(mul(fadeViewProj, float4(root, 1.0)).w, 0.0) * metresPerPixel * foliage.WindFade.x;
        bend *= fadeHeight > 0.0 ? smoothstep(1.0, 2.0, bladeHeight / fadeHeight) : 1.0;
    }
    float shiverIntensity = 0.0;
    for (int i = 0; i < 4; i++)
    {
        float4 interactor = previous ? foliage.PrevInteractors[i] : foliage.Interactors[i];
        float strength = previous ? foliage.PrevStrengths[i] : foliage.Strengths[i];
        if (interactor.w <= 0.0 || strength <= 0.0) continue;
        float3 delta = root - (interactor.xyz - origin);
        float falloff = 1.0 - smoothstep(0.0, interactor.w, length(delta));
        bend += delta.xz / max(length(delta.xz), 0.05) * falloff * strength * bladeHeight * input.profile.x;
        float agitation = previous ? foliage.PrevAgitation[i] : foliage.Agitation[i];
        shiverIntensity = max(shiverIntensity, falloff * strength * agitation);
    }
    float bendLength = length(bend);
    float cap = bladeHeight * input.profile.y;
    if (bendLength > cap && bendLength > 0.0) bend *= cap / bendLength;
    world.xz += bend * rootWeight;
    world.y -= (bladeHeight - sqrt(max(0.0, bladeHeight * bladeHeight - dot(bend, bend)))) * rootWeight;
    if (input.profile.w > 0.0 && shiverIntensity > 0.0)
    {
        float leafPhase = windTime * 14.0 + dot(phasePosition, float2(0.73, 1.17))
            + dot(input.position, float3(3.1, 2.7, 4.3));
        float2 shiver = float2(sin(leafPhase), cos(leafPhase)) * input.profile.w * bladeHeight * shiverIntensity;
        world.xz += shiver * rootWeight;
    }

    FoliagePose pose;
    pose.world = float4(world.xyz, 1.0);
    pose.basis = (float3x3)model;
    pose.rejected = rank >= foliage.Density.x || distanceToFocus > cutoff || heightFade <= 0.0001;
    return pose;
}

public struct FoliageClips
{
    public float4 current;
    public float4 previous;
};

public FoliageClips foliageClips(FoliageVertex input, FoliageFrame foliage,
    MotionFrameParameters motion, float3 origin, float2 phaseOffset, float4 world)
{
    FoliagePose previous = deformFoliage(input, foliage, origin, phaseOffset, motion.PrevViewProj, true);
    FoliageClips clips;
    clips.current = mul(motion.CurViewProj, world);
    clips.previous = previousMotionClip(motion, clips.current, previous.world);
    return clips;
}
