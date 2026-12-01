module "khaoz.waterrefraction";

public static const float UnderwaterRefractiveIndex = 1.333;

public float3 waterSunTravel(float3 lightDirection)

{
    return refract(normalize(lightDirection), float3(0.0, 1.0, 0.0), 1.0 / UnderwaterRefractiveIndex);
}
