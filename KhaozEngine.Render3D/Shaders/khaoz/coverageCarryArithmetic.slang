module "khaoz.coverageCarryArithmetic";

public float covNativeAdd(float a, float b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float result = a + b;
        return result;
    default:
        return a + b;
    }
}

public float3 covNativeAdd(float3 a, float3 b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float3 result = a + b;
        return result;
    default:
        return a + b;
    }
}

public float covNativeSub(float a, float b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float result = a - b;
        return result;
    default:
        return a - b;
    }
}

public float3 covNativeSub(float3 a, float3 b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float3 result = a - b;
        return result;
    default:
        return a - b;
    }
}

// Metal can contract a standalone multiply after inlining. FMA with negative zero rounds its product and keeps the zero sign.
public float covNativeMul(float a, float b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float result = a * b;
        return result;
    default:
        return fma(a, b, -0.0f);
    }
}

public float3 covNativeMul(float3 a, float3 b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float3 result = a * b;
        return result;
    default:
        return fma(a, b, float3(-0.0f, -0.0f, -0.0f));
    }
}

public float covNativeDiv(float a, float b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float result = a / b;
        return result;
    default:
        return a / b;
    }
}

public float3 covNativeDiv(float3 a, float3 b)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float3 result = a / b;
        return result;
    default:
        return a / b;
    }
}

public float covF(float value) {
    uint bits = asuint(value);
    uint magnitude = bits & 0x7fffffffu;
    return asfloat(magnitude <= 0x00800000u ? bits & 0x80000000u : bits);
}
public float covAdd(float a, float b) {
    a = covF(a); b = covF(b);
    float result = covNativeAdd(a, b);
    return covF(result);
}
public float covSub(float a, float b) {
    a = covF(a); b = covF(b);
    float result = covNativeSub(a, b);
    return covF(result);
}
public float covMul(float a, float b) {
    a = covF(a); b = covF(b);
    float result = covNativeMul(a, b);
    return covF(result);
}
public float covAbs(float a) {
    a = covF(a);
    float result = asfloat(asuint(a) & 0x7fffffffu);
    return covF(result);
}
public float covNeg(float a) {
    a = covF(a);
    float result = asfloat(asuint(a) ^ 0x80000000u);
    return covF(result);
}
public float covMin(float a, float b) {
    a = covF(a); b = covF(b);
    uint x = asuint(a), y = asuint(b);
    bool nanA = (x & 0x7fffffffu) > 0x7f800000u;
    bool nanB = (y & 0x7fffffffu) > 0x7f800000u;
    bool zeros = ((x | y) & 0x7fffffffu) == 0u;
    float result = nanA ? a : (nanB ? b :
        (zeros ? asfloat(x | y) : (a < b ? a : b)));
    return covF(result);
}
public float covMax(float a, float b) {
    a = covF(a); b = covF(b);
    uint x = asuint(a), y = asuint(b);
    bool nanA = (x & 0x7fffffffu) > 0x7f800000u;
    bool nanB = (y & 0x7fffffffu) > 0x7f800000u;
    bool zeros = ((x | y) & 0x7fffffffu) == 0u;
    float result = nanA ? a : (nanB ? b :
        (zeros ? asfloat(x & y) : (a > b ? a : b)));
    return covF(result);
}
public float covClamp(float value, float lo, float hi) {
    value = covF(value); lo = covF(lo); hi = covF(hi);
    float result = value < lo ? lo : (value > hi ? hi : value);
    return covF(result);
}
public float covRead(uint word) { return covF(asfloat(word)); }
public void covStore(out uint word, float value) { word = asuint(covF(value)); }
public bool covFinite(float value) {
    value = covF(value);
    return (asuint(value) & 0x7f800000u) != 0x7f800000u;
}
public bool covLess(float a, float b) { a = covF(a); b = covF(b); return a < b; }
public bool covLessOrEqual(float a, float b) { a = covF(a); b = covF(b); return a <= b; }
public bool covGreater(float a, float b) { a = covF(a); b = covF(b); return a > b; }
public bool covGreaterOrEqual(float a, float b) { a = covF(a); b = covF(b); return a >= b; }
public bool covEqual(float a, float b) { a = covF(a); b = covF(b); return a == b; }
public bool covNotEqual(float a, float b) { a = covF(a); b = covF(b); return !(a == b); }
public float covDot3(float3 a, float3 b) {
    float result = covAdd(covAdd(covMul(a.x, b.x), covMul(a.y, b.y)), covMul(a.z, b.z));
    return result;
}
public float covDot2(float2 a, float2 b) {
    float result = covAdd(covMul(a.x, b.x), covMul(a.y, b.y));
    return result;
}
public float3 covCross(float3 a, float3 b) {
    float3 result = float3(covSub(covMul(a.y, b.z), covMul(a.z, b.y)),
        covSub(covMul(a.z, b.x), covMul(a.x, b.z)), covSub(covMul(a.x, b.y), covMul(a.y, b.x)));
    return result;
}
public float3 covSub3(float3 a, float3 b) {
    float3 result = float3(covSub(a.x, b.x), covSub(a.y, b.y), covSub(a.z, b.z));
    return result;
}
// Matrix rows carry the serialized palette fields in their original order.
public float3 covPoint(float3 p, float4x4 m) {
    float3 result = float3(
        covAdd(covAdd(covAdd(covMul(p.x, m[0][0]), covMul(p.y, m[1][0])), covMul(p.z, m[2][0])), m[3][0]),
        covAdd(covAdd(covAdd(covMul(p.x, m[0][1]), covMul(p.y, m[1][1])), covMul(p.z, m[2][1])), m[3][1]),
        covAdd(covAdd(covAdd(covMul(p.x, m[0][2]), covMul(p.y, m[1][2])), covMul(p.z, m[2][2])), m[3][2]));
    return result;
}
public float3 covLinear(float3 p, float4x4 m) {
    float3 result = float3(
        covAdd(covAdd(covMul(p.x, m[0][0]), covMul(p.y, m[1][0])), covMul(p.z, m[2][0])),
        covAdd(covAdd(covMul(p.x, m[0][1]), covMul(p.y, m[1][1])), covMul(p.z, m[2][1])),
        covAdd(covAdd(covMul(p.x, m[0][2]), covMul(p.y, m[1][2])), covMul(p.z, m[2][2])));
    return result;
}
public bool covEqual3(float3 a, float3 b) { return covEqual(a.x, b.x) && covEqual(a.y, b.y) && covEqual(a.z, b.z); }
public bool covFinite3(float3 a) { return covFinite(a.x) && covFinite(a.y) && covFinite(a.z); }
