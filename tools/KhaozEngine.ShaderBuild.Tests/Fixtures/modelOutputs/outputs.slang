#ifndef MODEL_MOTION
#define MODEL_MOTION 0
#endif
#ifndef KHAOZ_VISIBILITY_SLOT
#define KHAOZ_VISIBILITY_SLOT -1
#endif
#ifndef KHAOZ_AMBIENT_SLOT
#define KHAOZ_AMBIENT_SLOT -1
#endif

[shader("vertex")]
float4 vertexMain([[vk::location(0)]] float2 position : TEXCOORD0) : SV_Position
{
    return float4(position, 0.0, 1.0);
}

struct ModelOutputs
{
    float4 color : SV_Target0;
    float4 normal : SV_Target1;
    float depth : SV_Target2;
#if MODEL_MOTION
    float2 motion : SV_Target3;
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

[shader("fragment")]
ModelOutputs fragmentMain()
{
    ModelOutputs outputs;
    outputs.color = float4(0.0, 1.0, 0.0, 1.0);
    outputs.normal = float4(0.0, 0.0, 1.0, 1.0);
    outputs.depth = 0.5;
#if MODEL_MOTION
    outputs.motion = float2(0.125, 0.25);
#endif
#if KHAOZ_VISIBILITY_SLOT >= 0
    outputs.visibility = 1.0;
#endif
#if KHAOZ_AMBIENT_SLOT >= 0
    outputs.ambient = float4(0.25, 0.5, 0.75, 1.0);
#endif
    return outputs;
}
