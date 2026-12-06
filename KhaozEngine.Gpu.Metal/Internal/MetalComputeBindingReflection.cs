using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal;

internal static class MetalComputeBindingReflection
{
    [SupportedOSPlatform("macos")]
    internal static MetalShaderIndexTable SelectActive(MetalShaderIndexTable declared, IntPtr reflection)
    {
        var bindings = new NSArray(ObjCMsgSend.Send(reflection, ObjCRuntime.Sel("bindings")));
        var active = new HashSet<MetalIndexTableEntry>();
        IntPtr usedSelector = ObjCRuntime.Sel("isUsed");
        IntPtr argumentSelector = ObjCRuntime.Sel("isArgument");
        IntPtr indexSelector = ObjCRuntime.Sel("index");
        IntPtr typeSelector = ObjCRuntime.Sel("type");
        nuint count = bindings.Count();
        for (nuint i = 0; i < count; i++)
        {
            IntPtr binding = bindings.ObjectAt(i);
            if (ObjCMsgSend.SendBool(binding, usedSelector) == 0 ||
                ObjCMsgSend.SendBool(binding, argumentSelector) == 0) continue;

            uint index = checked((uint)ObjCMsgSend.SendNUInt(binding, indexSelector));
            var space = ((BindingType)ObjCMsgSend.SendNInt(binding, typeSelector)) switch
            {
                BindingType.Buffer => MetalIndexSpace.Buffer,
                BindingType.Texture => MetalIndexSpace.Texture,
                BindingType.Sampler => MetalIndexSpace.Sampler,
                _ => throw UnknownArgument(index, uint.MaxValue),
            };
            active.Add(new(space, checked((int)index)));
        }

        return declared.WithActiveComputeArguments(active);
    }

    enum BindingType : long
    {
        Buffer = 0,
        Texture = 2,
        Sampler = 3,
    }

    internal static ShaderValidationArgumentException UnknownArgument(uint index, uint space)
        => new(ShaderValidationRefusal.MetalBindingIndexInvalid,
            "An active Metal compute argument has no logical binding.", "description")
        {
            Stage = GpuShaderStages.Compute,
            MetalIndex = index,
            MetalNamespace = space,
        };
}
