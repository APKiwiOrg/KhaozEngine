struct PreservedModelOutputs
{
    float4 oColor : SV_Target0;
    float4 oNormal : SV_Target1;
    float4 oDepth : SV_Target2;
#if defined(KHAOZ_MOTION_OUTPUT)
    float4 oMotion : SV_Target3;
#endif
#if defined(KHAOZ_VISIBILITY_SLOT)
#if KHAOZ_VISIBILITY_SLOT == 3
    float oKeyVisibility : SV_Target3;
#elif KHAOZ_VISIBILITY_SLOT == 4
    float oKeyVisibility : SV_Target4;
#endif
#endif
};

PreservedModelOutputs preserveModelOutputs(float4 color)
{
    PreservedModelOutputs o = {};
    o.oColor = color;
    return o;
}
