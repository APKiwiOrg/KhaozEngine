[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

#if defined(CALLEE)
[noinline]
#else
[ForceInline]
#endif
void route(float x)
{
    if (x < 4)
    {
#if defined(INFINITE)
        discard;
#else
        __target_switch
        {
        case spirv:
            bool enter = false;
            // Keep the false loop visible to the reader while its body remains unreachable.
            enter = spirv_asm { result:$$bool = OpCopyObject $enter; };
            [loop]
            while (enter)
            {
                if (x < 0.0) discard;
            }
            break;
        default:
            while (false) {}
        }
#endif
    }
}

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float x = position.x;
    route(x);
    return fwidth(x);
}
