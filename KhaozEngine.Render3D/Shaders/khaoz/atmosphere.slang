module "khaoz.atmosphere";

public struct AtmosphereParameters
{
    public float4 Planet;
    public float4 Rayleigh;
    public float4 Mie;
    public float4 Ozone;
    public float4 GroundHaze;
    public float4 Sun;
    public float4 Moon;
    public float4 Tint;
    public float4 Floors;
    public float4 Camera;
    public float4 Origin;
    public float4 SunT;
    public float4 MoonT;
    public float4 Right;
    public float4 Up;
    public float4 Back;
    public float4 Ray;
    public float4 Res;
    public float4 Tone;
    public float4 NightTint;
    public float4 FogScatter;
    public float4 FogSource;
    public float4 FogHorizon;
    public float4 FogShadow;
};

public static const float AtmospherePi = 3.14159265358979323846;

float atmosphereSub(float x, float size)
{
    return (clamp(x, 0.0, 1.0) * (size - 1.0) + 0.5) / size;
}

float atmosphereUnsub(float x, float size)
{
    return clamp((x * size - 0.5) / (size - 1.0), 0.0, 1.0);
}

float atmosphereSphereOffsetSquared(float3 p, float radius)
{
    // Factor before taking a length to preserve low-altitude precision.
    return (p.y - radius) * (p.y + radius) + dot(p.xz, p.xz);
}

bool atmosphereSphereRoots(float3 p, float3 d, float radius, out float2 roots)
{
    float projection = dot(p, d);
    float c = atmosphereSphereOffsetSquared(p, radius);
    float discriminant = projection * projection - c;
    roots = float2(0.0);
    if (discriminant < 0.0) return false;
    float q = -projection - (projection < 0.0 ? -1.0 : 1.0) * sqrt(discriminant);
    float other = q == 0.0 ? 0.0 : c / q;
    roots = float2(min(q, other), max(q, other));
    return true;
}

public bool atmospherePlanetOccludes(AtmosphereParameters atmo, float3 p, float3 d)
{
    float r = length(p), projection = dot(p, d);
    float c = (r - atmo.Planet.x) * (r + atmo.Planet.x);
    float epsilon = (8.0 * 1.1920929e-7) * max(r * r, atmo.Planet.x * atmo.Planet.x);
    return projection < 0.0 && projection * projection - c > epsilon;
}

float3 atmosphereDensity(AtmosphereParameters atmo, float height)
{
    float h = max(height, 0.0);
    return float3(exp(-h / atmo.Rayleigh.w), exp(-h / atmo.Mie.z),
        max(0.0, 1.0 - abs(h - atmo.Ozone.w) / atmo.GroundHaze.w));
}

float2 atmosphereTransmittanceUv(AtmosphereParameters atmo, float radius, float mu)
{
    float bottom = atmo.Planet.x, top = atmo.Planet.y;
    float r = clamp(radius, bottom, top);
    mu = clamp(mu, -1.0, 1.0);
    float h = sqrt(max((top - bottom) * (top + bottom), 0.0));
    float rho = sqrt(max((r - bottom) * (r + bottom), 0.0));
    float d = -r * mu + sqrt(max((top - r) * (top + r) + r * r * mu * mu, 0.0));
    float minimum = top - r, range = rho + h - minimum;
    return float2(atmosphereSub(range > 0.0 ? (d - minimum) / range : 0.0, 256.0),
        atmosphereSub(h > 0.0 ? rho / h : 0.0, 64.0));
}

public float2 atmosphereTransmittanceParameters(AtmosphereParameters atmo, float2 uv)
{
    float bottom = atmo.Planet.x, top = atmo.Planet.y;
    float x = atmosphereUnsub(uv.x, 256.0), y = atmosphereUnsub(uv.y, 64.0);
    float h = sqrt(max((top - bottom) * (top + bottom), 0.0));
    float rho = h * y, r = sqrt(bottom * bottom + rho * rho);
    float minimum = top - r, d = minimum + x * (rho + h - minimum);
    float mu = d > 0.0 ? (h * h - rho * rho - d * d) / (2.0 * r * d) : 1.0;
    return float2(r, clamp(mu, -1.0, 1.0));
}

float2 atmosphereMultiUv(AtmosphereParameters atmo, float height, float mu)
{
    return float2(atmosphereSub((mu + 1.0) * 0.5, 32.0), atmosphereSub(height / (atmo.Planet.y - atmo.Planet.x), 32.0));
}

public float2 atmosphereMultiParameters(AtmosphereParameters atmo, float2 uv)
{
    return float2(atmosphereUnsub(uv.y, 32.0) * (atmo.Planet.y - atmo.Planet.x), atmosphereUnsub(uv.x, 32.0) * 2.0 - 1.0);
}

public float atmosphereHorizonAngle(AtmosphereParameters atmo, float radius)
{
    float r = max(radius, atmo.Planet.x);
    return acos(clamp(-sqrt(max((r - atmo.Planet.x) * (r + atmo.Planet.x), 0.0)) / r, -1.0, 1.0));
}

float2 atmosphereSkyUv(AtmosphereParameters atmo, float3 direction, float radius)
{
    float3 d = normalize(direction);
    float u = frac(atan2(d.z, d.x) / (2.0 * AtmospherePi));
    float theta = acos(clamp(d.y, -1.0, 1.0)), horizon = atmosphereHorizonAngle(atmo, radius);
    float v = theta <= horizon ? 0.5 * atmosphereSub(1.0 - sqrt(max(1.0 - theta / horizon, 0.0)), 54.0)
        : 0.5 + 0.5 * atmosphereSub(sqrt(clamp((theta - horizon) / (AtmospherePi - horizon), 0.0, 1.0)), 54.0);
    return float2(u, v);
}

public float3 atmosphereSkyDirection(AtmosphereParameters atmo, float2 uv, float radius)
{
    bool sky = uv.y <= 0.5;
    float u = frac(uv.x), v = atmosphereUnsub(sky ? uv.y * 2.0 : (uv.y - 0.5) * 2.0, 54.0);
    float horizon = atmosphereHorizonAngle(atmo, radius);
    float theta = sky ? horizon * (1.0 - (1.0 - v) * (1.0 - v))
        : horizon + (AtmospherePi - horizon) * v * v;
    float azimuth = 2.0 * AtmospherePi * u;
    // Both hemisphere endpoints are the same unblocked tangent. Cover coordinate float32 roundoff,
    // then bypass acos/cos so the lower endpoint cannot become a backend-dependent ground-hit ray.
    float endpointEpsilon = 8.0 * 1.1920929e-7;
    if ((sky && v >= 1.0 - endpointEpsilon) || (!sky && v <= endpointEpsilon))
    {
        float y = -sqrt(max((radius - atmo.Planet.x) * (radius + atmo.Planet.x), 0.0)) / radius;
        float horizontal = sqrt(max(1.0 - y * y, 0.0));
        return float3(horizontal * cos(azimuth), y, horizontal * sin(azimuth));
    }
    return float3(sin(theta) * cos(azimuth), cos(theta), sin(theta) * sin(azimuth));
}

float atmosphereRayleighPhase(float mu)
{
    return 3.0 * (1.0 + mu * mu) / (16.0 * AtmospherePi);
}

float atmosphereMiePhase(AtmosphereParameters atmo, float mu)
{
    float g = atmo.Mie.w, gg = g * g;
    mu = clamp(mu, -1.0, 1.0);
    return 3.0 * (1.0 - gg) * (1.0 + mu * mu)
        / (8.0 * AtmospherePi * (2.0 + gg) * pow(1.0 + gg - 2.0 * g * mu, 1.5));
}

float atmosphereSegmentWeight(float extinction, float width)
{
    float tau = extinction * width;
    if (tau < 1e-4) return width * (1.0 - tau * 0.5 + tau * tau / 6.0 - tau * tau * tau / 24.0);
    return (1.0 - exp(-tau)) / extinction;
}

float3 atmosphereSegmentIntegral(float3 source, float3 extinction, float width)
{
    return source * float3(atmosphereSegmentWeight(extinction.x, width), atmosphereSegmentWeight(extinction.y, width),
        atmosphereSegmentWeight(extinction.z, width));
}

float3 atmosphereSegmentTransmittance(float3 extinction, float width)
{
    return exp(-extinction * width);
}

public bool atmosphereScatteringInterval(AtmosphereParameters atmo, float3 p, float3 d, out float start, out float end, out bool groundHit)
{
    start = 0.0;
    end = 0.0;
    groundHit = false;
    float groundOffset = atmosphereSphereOffsetSquared(p, atmo.Planet.x);
    if (groundOffset < 0.0) return false;
    float2 topRoots, groundRoots;
    if (!atmosphereSphereRoots(p, d, atmo.Planet.y, topRoots) || topRoots.y <= 0.0) return false;
    start = max(topRoots.x, 0.0);
    end = topRoots.y;
    // The view interval needs a tighter margin than source shadows to avoid integrating through the planet.
    float projection = dot(p, d);
    float tangentProjection = -sqrt(max(groundOffset, 0.0));
    float projectionMargin = (8.0 * 1.1920929e-7) * max(abs(tangentProjection), 1.0);
    if (projection < tangentProjection - projectionMargin
        && atmosphereSphereRoots(p, d, atmo.Planet.x, groundRoots)
        && groundRoots.x >= start && groundRoots.x <= end && groundRoots.y > groundRoots.x)
    {
        end = groundRoots.x;
        groundHit = true;
    }
    return true;
}

public float3 atmosphereTransmittanceIntegral(AtmosphereParameters atmo, float3 p, float3 d)
{
    // Callers clip ground hits. Retesting here can reject the unoccluded tangent in float32.
    float2 topRoots;
    if (!atmosphereSphereRoots(p, d, atmo.Planet.y, topRoots) || topRoots.y <= 0.0) return float3(1.0);
    float start = max(topRoots.x, 0.0), end = topRoots.y;
    float3 depth = float3(0.0);
    float previous = start;
    for (int i = 0; i < 256; i++)
    {
        float fraction = float(i + 1) / 256.0;
        float next = start + (end - start) * fraction * fraction;
        float3 point = p + d * ((previous + next) * 0.5);
        depth += atmosphereDensity(atmo, length(point) - atmo.Planet.x) * (next - previous);
        previous = next;
    }
    return exp(-(atmo.Rayleigh.xyz * depth.x + float3(atmo.Mie.y * depth.y) + atmo.Ozone.xyz * depth.z));
}

public float3 atmosphereUnoccludedTransmittanceDirection(AtmosphereParameters atmo, float r, float mu)
{
    float horizon = -sqrt(max((r - atmo.Planet.x) * (r + atmo.Planet.x), 0.0)) / r;
    mu = max(mu, horizon);
    return normalize(float3(sqrt(max(1.0 - mu * mu, 0.0)), mu, 0.0));
}

float3 atmosphereSampleTransmittance(AtmosphereParameters atmo, Texture2D<float4> transmittance,
    SamplerState clampSampler, float radius, float mu)
{
    return transmittance.SampleLevel(clampSampler, atmosphereTransmittanceUv(atmo, radius, mu), 0.0).xyz;
}

float3 atmosphereSourceTransmittance(AtmosphereParameters atmo, Texture2D<float4> transmittance, SamplerState clampSampler,
    float3 p, float3 light)
{
    float r = length(p), projection = dot(p, light);
    if (atmospherePlanetOccludes(atmo, p, light)) return float3(0.0);
    return atmosphereSampleTransmittance(atmo, transmittance, clampSampler, r, projection / r);
}

float3 atmosphereDirectGroundBounce(AtmosphereParameters atmo, Texture2D<float4> transmittance, SamplerState clampSampler,
    float3 point, float3 light, float3 throughput)
{
    float mu = max(dot(point, light) / length(point), 0.0);
    return throughput * atmosphereSampleTransmittance(atmo, transmittance, clampSampler, atmo.Planet.x, mu)
        * (mu * atmo.GroundHaze.x / AtmospherePi);
}

float3 integrateScattering<let WithMultipleScattering : bool>(AtmosphereParameters atmo,
    Texture2D<float4> transmittance, Texture2D<float4> multipleScattering, SamplerState clampSampler,
    float3 p, float3 view, float3 light, int steps, out float3 response)
{
    response = float3(0.0);
    float start, end;
    bool groundHit;
    if (!atmosphereScatteringInterval(atmo, p, view, start, end, groundHit)) return float3(0.0);
    float mu = clamp(dot(view, light), -1.0, 1.0);
    float rp = WithMultipleScattering ? atmosphereRayleighPhase(mu) : 1.0 / (4.0 * AtmospherePi);
    float mp = WithMultipleScattering ? atmosphereMiePhase(atmo, mu) : rp;
    float3 radiance = float3(0.0), throughput = float3(1.0);
    float previous = start;
    for (int i = 0; i < steps; i++)
    {
        float fraction = float(i + 1) / float(steps);
        float next = start + (end - start) * fraction * fraction;
        float3 point = p + view * ((previous + next) * 0.5);
        float r = length(point), height = r - atmo.Planet.x;
        float3 density = atmosphereDensity(atmo, height), rayleigh = atmo.Rayleigh.xyz * density.x;
        float mie = atmo.Mie.x * density.y;
        float3 scattering = rayleigh + float3(mie);
        float3 extinction = rayleigh + float3(atmo.Mie.y * density.y) + atmo.Ozone.xyz * density.z;
        float3 source = atmosphereSourceTransmittance(atmo, transmittance, clampSampler, point, light)
            * (rayleigh * rp + float3(mie * mp));
        if (WithMultipleScattering)
        {
            float lightMu = clamp(dot(point, light) / r, -1.0, 1.0);
            source += multipleScattering.SampleLevel(clampSampler, atmosphereMultiUv(atmo, height, lightMu), 0.0).xyz * scattering;
        }
        float width = next - previous;
        radiance += throughput * atmosphereSegmentIntegral(source, extinction, width);
        response += throughput * atmosphereSegmentIntegral(scattering, extinction, width);
        throughput *= atmosphereSegmentTransmittance(extinction, width);
        previous = next;
    }
    if (groundHit)
        radiance += atmosphereDirectGroundBounce(atmo, transmittance, clampSampler, p + view * end, light, throughput);
    return radiance;
}

public float3 atmosphereEqualSolidAngleDirection(int zCell, int azimuthCell)
{
    float z = -1.0 + 2.0 * (float(zCell) + 0.5) / 8.0;
    float azimuth = 2.0 * AtmospherePi * (float(azimuthCell) + 0.5) / 8.0;
    float horizontal = sqrt(1.0 - z * z);
    return float3(horizontal * cos(azimuth), z, horizontal * sin(azimuth));
}

public float3 atmosphereMultiScatteringSeries(float3 radiance, float3 response)
{
    return radiance / (float3(1.0) - min(response, float3(0.999)));
}

public float3 atmosphereIntegrateSingleScattering(AtmosphereParameters atmo, Texture2D<float4> transmittance,
    SamplerState clampSampler, float3 p, float3 view, float3 light, out float3 response)
{
    // The single-scattering specialization never samples its second texture.
    return integrateScattering<false>(atmo, transmittance, transmittance, clampSampler, p, view, light, 20, response);
}

public float3 atmosphereIntegrateSkyScattering(AtmosphereParameters atmo, Texture2D<float4> transmittance,
    Texture2D<float4> multipleScattering, SamplerState clampSampler, float3 p, float3 view, float3 light)
{
    float3 response;
    return integrateScattering<true>(atmo, transmittance, multipleScattering, clampSampler, p, view, light, 32, response);
}

public float3 atmosphereSkyValue(AtmosphereParameters atmo, Texture2D<float4> skyView,
    SamplerState skySampler, float3 direction)
{
    float radius = atmo.Planet.x + max(atmo.Camera.w, 0.0);
    float3 radiance = skyView.SampleLevel(skySampler, atmosphereSkyUv(atmo, direction, radius), 0.0).xyz;
    return max(radiance * (atmo.Sun.w * AtmospherePi) * atmo.Tint.xyz, atmo.Floors.w * atmo.NightTint.xyz);
}

public float atmosphereSunAngle(AtmosphereParameters atmo, float3 direction)
{
    float3 d = normalize(direction), sun = normalize(atmo.Sun.xyz);
    return atan2(length(cross(d, sun)), clamp(dot(d, sun), -1.0, 1.0));
}

public float3 atmosphereSunDisc(AtmosphereParameters atmo, float3 direction, float angle, float feather)
{
    float3 d = normalize(direction);
    float radius = atmo.Res.w;
    feather = max(feather, 1e-6);
    float edge = 1.0 - smoothstep(radius - feather * 0.5, radius + feather * 0.5, angle);
    float cameraRadius = atmo.Planet.x + max(atmo.Camera.w, 0.0);
    float planetRatio = atmo.Planet.x / cameraRadius;
    float horizonCosine = -sqrt(max(0.0, 1.0 - planetRatio * planetRatio));
    if (edge <= 0.0 || d.y <= horizonCosine) return float3(0.0);
    float3 p = float3(0.0, cameraRadius, 0.0);
    float relative = angle / radius;
    float limb = (0.4 + 0.6 * sqrt(max(0.0, 1.0 - relative * relative))) / 0.8;
    float discScale = atmo.Sun.w / (sin(radius) * sin(radius));
    // The upper limb can still be visible when the disc centre has set.
    return atmosphereTransmittanceIntegral(atmo, p, d) * atmo.Tint.xyz
        * (discScale * limb * edge * clamp(atmo.SunT.w, 0.0, 1.0));
}

public float3 atmosphereSunDisc(AtmosphereParameters atmo, float3 direction)
{
    float angle = atmosphereSunAngle(atmo, direction);
    float feather = fwidth(angle);
    return atmosphereSunDisc(atmo, direction, angle, feather);
}

float atmosphereSegmentAverage(float heightChange)
{
    return heightChange < 1e-4
        ? 1.0 - heightChange / 2.0 + heightChange * heightChange / 6.0
        : (1.0 - exp(-heightChange)) / heightChange;
}

float atmosphereOpticalDepthTerm(float distanceKm, float startHeightKm, float endHeightKm, float scaleHeightKm)
{
    if (distanceKm == 0.0) return 0.0;
    if (isinf(distanceKm)) return distanceKm;
    float start = max(startHeightKm, 0.0), end = max(endHeightKm, 0.0);
    float heightChange = (end - start) / scaleHeightKm;
    // Integrating from the lower endpoint avoids overflow on descending rays.
    float lowerHeight = heightChange < 0.0 ? end : start;
    float lowerEndpointDensity = exp(-lowerHeight / scaleHeightKm);
    return (distanceKm * lowerEndpointDensity) * atmosphereSegmentAverage(abs(heightChange));
}

float atmosphereCoefficientDepth(float coefficient, float depth)
{
    // Vacuum stays at zero optical depth even for an infinite segment.
    return coefficient == 0.0 ? 0.0 : coefficient * depth;
}

public float3 atmosphereSegmentView(AtmosphereParameters atmo, float3 fragmentRelative, out float distanceWorld)
{
    float3 displacement = fragmentRelative - atmo.Camera.xyz;
    // Scale before taking the length to avoid squaring a large world displacement.
    float scale = max(max(abs(displacement.x), abs(displacement.y)), abs(displacement.z));
    if (scale == 0.0)
    {
        distanceWorld = 0.0;
        return float3(1.0, 0.0, 0.0);
    }
    float3 scaled = displacement / scale;
    float scaledLength = length(scaled);
    distanceWorld = scale * scaledLength;
    return scaled / scaledLength;
}

public float atmosphereOnsetDistance(float distanceWorld, float onsetWorld)
{
    return onsetWorld == 0.0 || isinf(distanceWorld) ? distanceWorld
        : distanceWorld * (distanceWorld / (distanceWorld + onsetWorld));
}

public float3 atmosphereTransmittance(AtmosphereParameters atmo, float3 fragmentRelative)
{
    if (atmo.Tint.w < 0.5 || atmo.Planet.w == 0.0) return float3(1.0);
    float distanceWorld;
    atmosphereSegmentView(atmo, fragmentRelative, distanceWorld);
    if (distanceWorld == 0.0) return float3(1.0);
    float k = atmo.Planet.w / atmo.Planet.z;
    float distanceKm = atmosphereOnsetDistance(distanceWorld, atmo.FogSource.w) * k;
    float startHeightKm = max(atmo.Camera.y + atmo.Origin.y, 0.0) * k;
    float endHeightKm = max(fragmentRelative.y + atmo.Origin.y, 0.0) * k;
    float rayleighDepth = all(atmo.Rayleigh.xyz == float3(0.0)) ? 0.0
        : atmosphereOpticalDepthTerm(distanceKm, startHeightKm, endHeightKm, atmo.Rayleigh.w);
    float mieDepth = atmo.Mie.y == 0.0 ? 0.0
        : atmosphereOpticalDepthTerm(distanceKm, startHeightKm, endHeightKm, atmo.Mie.z);
    float hazeDepth = atmo.GroundHaze.y == 0.0 ? 0.0
        : atmosphereOpticalDepthTerm(distanceKm, startHeightKm, endHeightKm, atmo.GroundHaze.z);
    float greyDepth = atmosphereCoefficientDepth(atmo.Mie.y, mieDepth)
        + atmosphereCoefficientDepth(atmo.GroundHaze.y, hazeDepth);
    float3 tau = float3(atmosphereCoefficientDepth(atmo.Rayleigh.x, rayleighDepth) + greyDepth,
        atmosphereCoefficientDepth(atmo.Rayleigh.y, rayleighDepth) + greyDepth,
        atmosphereCoefficientDepth(atmo.Rayleigh.z, rayleighDepth) + greyDepth);
    return exp(-tau);
}

float2 atmosphereFogSkyUv(AtmosphereParameters atmo, float3 view, float radius)
{
    float horizon = atmosphereHorizonAngle(atmo, radius);
    float theta = acos(clamp(view.y, -1.0, 1.0));
    float t = max(horizon - theta, 0.0) * (53.0 * 53.0) / horizon;
    // The final sky texel joins the horizon with zero slope.
    float weight = t < 1.0 ? t * t * t * (3.5 - 2.5 * t) : sqrt(t);
    float u = all(view.xz == float2(0.0)) ? 0.0 : frac(atan2(view.z, view.x) / (2.0 * AtmospherePi));
    return float2(u, (53.5 - weight) / 108.0);
}

void atmosphereFogDirectSources(AtmosphereParameters atmo, float3 direction, out float3 sun, out float3 moon)
{
    float sunMu = dot(direction, atmo.Sun.xyz);
    sun = atmo.SunT.xyz * (atmo.FogScatter.xyz * atmosphereRayleighPhase(sunMu)
        + float3(atmo.FogScatter.w * atmosphereMiePhase(atmo, sunMu)));
    moon = float3(0.0);
    if (atmo.Moon.w > 0.0)
    {
        float moonMu = dot(direction, atmo.Moon.xyz);
        moon = atmo.MoonT.xyz * ((atmo.FogScatter.xyz * atmosphereRayleighPhase(moonMu)
            + float3(atmo.FogScatter.w * atmosphereMiePhase(atmo, moonMu))) * atmo.Moon.w);
    }
}

float3 atmosphereFogSource(AtmosphereParameters atmo, float3 direction)
{
    float3 sun, moon;
    atmosphereFogDirectSources(atmo, direction, sun, moon);
    return sun + moon + atmo.FogSource.xyz;
}

float2 atmosphereFogAzimuth(float3 view)
{
    return all(view.xz == float2(0.0)) ? float2(1.0, 0.0) : normalize(view.xz);
}

float3 atmosphereFogBelowHorizon(float2 planar, float horizon, float theta)
{
    // Ease the phase correction in over the final sky texel to retain the zero-slope join.
    float cell = horizon / (53.0 * 53.0);
    float t = (theta - horizon) / cell;
    float zenith = t < 1.0 ? horizon + cell * t * t * t * (3.0 - 2.0 * t) : theta;
    return float3(planar.x * sin(zenith), cos(zenith), planar.y * sin(zenith));
}

float3 atmosphereFogSourceRatio(float3 sampleSource, float3 referenceSource)
{
    return float3(
        referenceSource.x > 0.0 ? sampleSource.x / referenceSource.x : 1.0,
        referenceSource.y > 0.0 ? sampleSource.y / referenceSource.y : 1.0,
        referenceSource.z > 0.0 ? sampleSource.z / referenceSource.z : 1.0);
}

float3 atmosphereFogPhaseRatio(AtmosphereParameters atmo, float3 view, float radius)
{
    float horizon = atmosphereHorizonAngle(atmo, radius);
    float theta = acos(clamp(view.y, -1.0, 1.0));
    if (theta <= horizon) return float3(1.0);
    float2 planar = atmosphereFogAzimuth(view);
    float3 actual = atmosphereFogSource(atmo, atmosphereFogBelowHorizon(planar, horizon, theta));
    float3 horizonView = float3(planar.x * atmo.FogHorizon.x, atmo.FogHorizon.y, planar.y * atmo.FogHorizon.x);
    return atmosphereFogSourceRatio(actual, atmosphereFogSource(atmo, horizonView));
}

float3 atmosphereFogKeyOcclusion(AtmosphereParameters atmo, float3 view, float radius, float visibility)
{
    if (visibility >= 1.0 || atmo.FogShadow.x + atmo.FogShadow.y == 0.0) return float3(1.0);
    float horizon = atmosphereHorizonAngle(atmo, radius);
    float theta = acos(clamp(view.y, -1.0, 1.0));
    if (theta > horizon)
        view = atmosphereFogBelowHorizon(atmosphereFogAzimuth(view), horizon, theta);
    float3 sun, moon;
    atmosphereFogDirectSources(atmo, view, sun, moon);
    float3 total = sun + moon + atmo.FogSource.xyz;
    float3 keySource = atmo.FogShadow.x * sun + atmo.FogShadow.y * moon;
    return atmosphereFogSourceRatio(total - (1.0 - visibility) * keySource, total);
}

public float3 atmosphereFogColour(AtmosphereParameters atmo, Texture2D<float4> skyView, SamplerState skySampler,
    float3 fragmentRelative, float keyVisibility)
{
    float distanceWorld;
    float3 view = atmosphereSegmentView(atmo, fragmentRelative, distanceWorld);
    float cameraHeightKm = max((atmo.Camera.y + atmo.Origin.y) / atmo.Planet.z, 0.0);
    float radius = atmo.Planet.x + cameraHeightKm;
    float3 radiance = skyView.SampleLevel(skySampler, atmosphereFogSkyUv(atmo, view, radius), 0.0).xyz
        * atmosphereFogPhaseRatio(atmo, view, radius);
    radiance *= atmosphereFogKeyOcclusion(atmo, view, radius, keyVisibility);
    return max(radiance * (atmo.Sun.w * AtmospherePi) * atmo.Tint.xyz, atmo.Floors.w * atmo.NightTint.xyz);
}

public float3 atmosphereFogColour(AtmosphereParameters atmo, Texture2D<float4> skyView, SamplerState skySampler,
    float3 fragmentRelative)
{
    return atmosphereFogColour(atmo, skyView, skySampler, fragmentRelative, 1.0);
}

public float3 shadeAtmosphereFog(AtmosphereParameters atmo, Texture2D<float4> skyView, SamplerState skySampler,
    float3 color, float3 fragmentRelative, bool additive, bool enabled, out float3 transmission)
{
    transmission = float3(1.0);
    if (!enabled) return color;
    transmission = atmosphereTransmittance(atmo, fragmentRelative);
    if (additive) return color * transmission;
    if (all(transmission == float3(1.0))) return color;
    float3 haze = atmosphereFogColour(atmo, skyView, skySampler, fragmentRelative);
    return color * transmission + haze * (float3(1.0) - transmission);
}

public float3 shadeAtmosphereFogPremultiplied(AtmosphereParameters atmo, Texture2D<float4> skyView,
    SamplerState skySampler, float3 color, float coverage, float3 fragmentRelative, float additivity, bool enabled)
{
    if (!enabled) return color;
    float3 transmission = atmosphereTransmittance(atmo, fragmentRelative);
    if (all(transmission == float3(1.0))) return color;
    if (coverage == 0.0 || additivity == 1.0) return color * transmission;
    float3 haze = atmosphereFogColour(atmo, skyView, skySampler, fragmentRelative);
    return color * transmission + coverage * (1.0 - additivity) * haze * (float3(1.0) - transmission);
}
