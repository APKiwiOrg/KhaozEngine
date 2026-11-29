module "khaoz.tonemap";

float luma(float3 c) { return dot(c, float3(0.299, 0.587, 0.114)); }

// Krzysztof Narkowicz's ACES filmic fit.
float3 acesFilm(float3 x)
{
    return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
}

float acesFilm(float x)
{
    return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
}

public float3 tonemapColour(float3 rgb, float3 toneParams)
{
    float3 c = max(rgb, float3(0.0)) * toneParams.x;
    int op = int(toneParams.y + 0.5);
    float3 perChannel;
    if (op == 0) perChannel = acesFilm(c);
    else if (op == 1) perChannel = c / (float3(1.0) + c);
    else perChannel = clamp(c, 0.0, 1.0);
    // Keep the zero-chroma result out of the blend so it retains the exact per-channel value.
    if (toneParams.z <= 0.0) {
        return perChannel;
    }
    float l = luma(c);
    float lm;
    if (op == 0) lm = acesFilm(l);
    else if (op == 1) lm = l / (1.0 + l);
    else lm = clamp(l, 0.0, 1.0);
    float3 huePreserving = c * (lm / max(l, 1e-5));
    huePreserving /= max(1.0, max(huePreserving.r, max(huePreserving.g, huePreserving.b)));
    float3 mapped = clamp(lerp(perChannel, huePreserving, toneParams.z), 0.0, 1.0);
    return mapped;
}
