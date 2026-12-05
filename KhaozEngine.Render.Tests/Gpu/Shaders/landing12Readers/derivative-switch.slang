[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float x = position.x;
    float result = 0;
#if defined(FIND_LSB)
    result = fwidth(x);
    switch (firstbitlow(int(x)))
    {
        case 0: result += 1; break;
        default: result += 2; break;
    }
#elif defined(SHARED_CASE)
#if defined(CONSTANT_SELECTOR)
    int selector = 0;
    __target_switch
    {
    case spirv:
        // Keep both case edges present for the constant-selector control.
        selector = spirv_asm { result:$$int = OpCopyObject $selector; };
        break;
    default:
        break;
    }
#else
    int selector = int(x) & 1;
#endif
    switch (selector)
    {
        case 0:
        default: result = fwidth(x); break;
    }
#elif defined(LOCAL_EXIT)
    do {
        if (x < 4.0) break;
#if defined(AFTER_MERGE)
        result = 1.0;
#else
        result = fwidth(x);
#endif
    } while (false);
#if defined(AFTER_MERGE)
    result += fwidth(x);
#endif
#else
    __target_switch
    {
    case hlsl:
        if ((int(x) & 1) == 0) result = 1;
#if defined(AFTER_MERGE)
        result += 2;
#else
        result += fwidth(x);
#endif
        break;
    default:
        switch (int(x) & 1)
        {
            case 0: result = 1;
#if defined(AFTER_MERGE)
            default: result += 2; break;
#else
            default: result += fwidth(x); break;
#endif
        }
    }
#if defined(AFTER_MERGE)
    result += fwidth(x);
#endif
#endif
    return result;
}
