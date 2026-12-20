using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal;

internal static class MetalPipelineBindingReflection
{
    [SupportedOSPlatform("macos")]
    internal static MetalShaderIndexTable SelectCompute(MetalShaderIndexTable declared, IntPtr reflection)
    {
        var active = new HashSet<(MetalShaderStage, MetalIndexTableEntry)>();
        Collect(reflection, "bindings", MetalShaderStage.Compute, active);
        return declared.WithActiveArguments(active);
    }

    [SupportedOSPlatform("macos")]
    internal static MetalShaderIndexTable SelectGraphics(MetalShaderIndexTable declared, IntPtr reflection)
    {
        var active = new HashSet<(MetalShaderStage, MetalIndexTableEntry)>();
        Collect(reflection, "vertexBindings", MetalShaderStage.Vertex, active);
        Collect(reflection, "fragmentBindings", MetalShaderStage.Fragment, active);
        return declared.WithActiveArguments(active);
    }

    [SupportedOSPlatform("macos")]
    static void Collect(IntPtr reflection, string selector, MetalShaderStage stage,
        HashSet<(MetalShaderStage, MetalIndexTableEntry)> active)
    {
        var bindings = new NSArray(ObjCMsgSend.Send(reflection, ObjCRuntime.Sel(selector)));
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
                _ => throw UnknownArgument(stage, index, uint.MaxValue),
            };
            active.Add((stage, new(space, checked((int)index))));
        }
    }

    enum BindingType : long
    {
        Buffer = 0,
        Texture = 2,
        Sampler = 3,
    }

    internal static ShaderValidationArgumentException UnknownArgument(MetalShaderStage stage, uint index, uint space)
        => new(ShaderValidationRefusal.MetalBindingIndexInvalid,
            "An active Metal shader argument has no logical binding.", "description")
        {
            Stage = stage.ToGpu(),
            MetalIndex = index,
            MetalNamespace = space,
        };
}
