using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.Native;

public static unsafe class NativeGpuRecording
{
    public static void BindFramebufferAndSetScissor(ulong device, ulong commands, ulong framebuffer,
        (uint X, uint Y, uint Width, uint Height) rect)
    {
        khaoz_gpu_refusal refusal;
        if (khaoz_gpu_commands_set_framebuffer(device, commands, framebuffer, null, &refusal) != 0)
            throw new InvalidOperationException(NativeGpuApi.Message(nameof(khaoz_gpu_commands_set_framebuffer)));

        var scissor = new khaoz_gpu_scissor_desc
        {
            size = (uint)sizeof(khaoz_gpu_scissor_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            x = rect.X,
            y = rect.Y,
            width = rect.Width,
            height = rect.Height,
        };
        if (khaoz_gpu_commands_set_scissor(device, commands, &scissor, &refusal) != 0)
            throw new InvalidOperationException(NativeGpuApi.Message(nameof(khaoz_gpu_commands_set_scissor)));
    }
}
