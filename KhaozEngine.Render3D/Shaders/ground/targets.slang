#ifndef KHAOZ_VISIBILITY_SLOT
#define KHAOZ_VISIBILITY_SLOT -1
#endif
#ifndef KHAOZ_AMBIENT_SLOT
#define KHAOZ_AMBIENT_SLOT -1
#endif

struct GroundTargets
{
    float4 colour : SV_Target0;
    float4 normal : SV_Target1;
    float4 depth : SV_Target2;
#ifdef KHAOZ_MOTION
    float4 motion : SV_Target3;
#endif
#if KHAOZ_VISIBILITY_SLOT == 3
    float visibility : SV_Target3;
#elif KHAOZ_VISIBILITY_SLOT == 4
    float visibility : SV_Target4;
#endif
#if KHAOZ_AMBIENT_SLOT == 3
    float4 ambient : SV_Target3;
#elif KHAOZ_AMBIENT_SLOT == 4
    float4 ambient : SV_Target4;
#elif KHAOZ_AMBIENT_SLOT == 5
    float4 ambient : SV_Target5;
#endif
};
