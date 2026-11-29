module "khaoz.shared";

public float4 sharedColor()
{
    // slangc hashes line endings inside raw strings, making normalization observable in the bundle.
    uint hash = getStringHash(R"(two
lines)");
    return float4(float(hash & 255u) / 255.0, 0.0, 0.0, 1.0);
}
