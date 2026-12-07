using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfObservedShaderRequests
{
    internal static T During<T>(Func<T> action, List<GpuShaderRequest> requests)
        => During(action, requests.Add);

    internal static T During<T>(Func<T> action, Action<GpuShaderRequest> observe)
    {
        var previous = GpuShaderRequestObservation.Observer;
        try
        {
            GpuShaderRequestObservation.Observer = observe;
            return action();
        }
        finally
        {
            GpuShaderRequestObservation.Observer = previous;
        }
    }

    internal static void Expect(IEnumerable<GpuShaderRequest> requests, string? programId, string variant = "")
    {
        var keys = requests.Select(r => (r.Route, r.ProgramId, r.Variant)).Distinct();
        if (programId is null) Assert.Empty(keys);
        else Assert.Equal((GpuShaderRequestRoute.Bundled, programId, variant), Assert.Single(keys));
    }
}
