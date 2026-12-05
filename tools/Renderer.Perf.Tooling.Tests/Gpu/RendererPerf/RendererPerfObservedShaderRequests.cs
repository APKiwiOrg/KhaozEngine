using System;
using System.Collections.Generic;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal static class RendererPerfObservedShaderRequests
{
    internal static T During<T>(Func<T> action, List<GpuShaderRequest> requests)
    {
        var previous = GpuShaderRequestObservation.Observer;
        try
        {
            GpuShaderRequestObservation.Observer = requests.Add;
            return action();
        }
        finally
        {
            GpuShaderRequestObservation.Observer = previous;
        }
    }
}
