using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>What the default Metal device answers when a test asks Metal itself.</summary>
[SupportedOSPlatform("macos")]
sealed record PinnedMetalAdapter(bool TakesTimestamps, ImmutableArray<string> Counters)
{
    static readonly string[] SamplingPoints =
    [
        "MTLCounterSamplingPointAtStageBoundary",
        "MTLCounterSamplingPointAtDrawBoundary",
        "MTLCounterSamplingPointAtDispatchBoundary",
        "MTLCounterSamplingPointAtTileDispatchBoundary",
        "MTLCounterSamplingPointAtBlitBoundary",
    ];

    /// <summary>Every advertised set with its counters, then the sampling points. A timestamp needs the set, a boundary and a buffer.</summary>
    internal static PinnedMetalAdapter Read() => Ask(static device =>
    {
        var names = ImmutableArray.CreateBuilder<string>();
        nint timestamps = 0;
        foreach (nint set in Items(Get(device, "counterSets")))
        {
            names.Add(Name(set));
            foreach (nint counter in Items(Get(set, "counters")))
            {
                names.Add(Name(counter));
                if (Name(set) == "timestamp" && Name(counter) == "GPUTimestamp") timestamps = set;
            }
        }

        var sampled = new bool[SamplingPoints.Length];
        for (int point = 0; point < sampled.Length; point++)
        {
            sampled[point] = ObjCMsgSend.SendBoolNUInt(device, ObjCRuntime.Sel("supportsCounterSampling:"), (nuint)point) != 0;
            if (sampled[point]) names.Add(SamplingPoints[point]);
        }

        bool takes = timestamps != 0 && (sampled[0] || sampled[^1]) && TakesSampleBuffer(device, timestamps);
        return new PinnedMetalAdapter(takes, names.ToImmutable());
    });

    /// <summary>The limits of a pipeline this method compiles from the program's own Metal source.</summary>
    internal static (ulong ExecutionWidth, ulong MaximumThreads) ReadLimits(GpuComputeProgram program) => Ask(device =>
    {
        nint options = New("MTLCompileOptions");
        ObjCMsgSend.SendVoidBool(options, ObjCRuntime.Sel("setFastMathEnabled:"), program.PreciseMath ? (byte)0 : (byte)1);
        nint library = ObjCMsgSend.SendPtrPtrPtrOutPtr(device, ObjCRuntime.Sel("newLibraryWithSource:options:error:"),
            NSString.FromManaged(program.Compute.Msl).Handle, options, out _);
        nint function = ObjCMsgSend.SendPtr(library, ObjCRuntime.Sel("newFunctionWithName:"),
            NSString.FromManaged(program.Compute.EntryPoint).Handle);
        nint pipeline = ObjCMsgSend.SendPtrPtrOutPtr(device,
            ObjCRuntime.Sel("newComputePipelineStateWithFunction:error:"), function, out _);
        Assert.NotEqual(0, pipeline);
        var limits = ((ulong)ObjCMsgSend.SendNUInt(pipeline, ObjCRuntime.Sel("threadExecutionWidth")),
            (ulong)ObjCMsgSend.SendNUInt(pipeline, ObjCRuntime.Sel("maxTotalThreadsPerThreadgroup")));
        foreach (nint owned in (nint[])[pipeline, function, library, options]) ObjCRuntime.ObjcRelease(owned);
        return limits;
    });

    internal static bool SharesMemoryWithTheCpu()
        => Ask(static device => ObjCMsgSend.SendBool(device, ObjCRuntime.Sel("hasUnifiedMemory")) != 0);

    static T Ask<T>(Func<nint, T> question)
    {
        using var pool = ObjCAutoreleasePool.Enter();
        var device = new MTLDevice(MTLDevice.CreateSystemDefault());
        Assert.False(device.IsNull);
        try { return question(device.Handle); }
        finally { device.Release(); }
    }

    static bool TakesSampleBuffer(nint device, nint set)
    {
        nint description = New("MTLCounterSampleBufferDescriptor");
        ObjCMsgSend.SendVoidPtr(description, ObjCRuntime.Sel("setCounterSet:"), set);
        ObjCMsgSend.SendVoidNUInt(description, ObjCRuntime.Sel("setStorageMode:"), 0);
        ObjCMsgSend.SendVoidNUInt(description, ObjCRuntime.Sel("setSampleCount:"), 1);
        nint buffer = ObjCMsgSend.SendPtrPtrOutPtr(device,
            ObjCRuntime.Sel("newCounterSampleBufferWithDescriptor:error:"), description, out _);
        ObjCRuntime.ObjcRelease(description);
        if (buffer == 0) return false;
        ObjCRuntime.ObjcRelease(buffer);
        return true;
    }

    static nint New(string type) => Get(Get(ObjCRuntime.ClassNamed(type), "alloc"), "init");

    static nint Get(nint receiver, string selector) => ObjCMsgSend.Send(receiver, ObjCRuntime.Sel(selector));

    static string Name(nint counter) => new NSString(Get(counter, "name")).ToManaged();

    static IEnumerable<nint> Items(nint array)
    {
        var items = new NSArray(array);
        for (nuint i = 0; i < items.Count(); i++) yield return items.ObjectAt(i);
    }
}
