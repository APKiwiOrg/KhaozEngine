using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal static class ObservedGraphicsShaderSet
{
    internal static IGpuShaderSet Create(IGpuResourceFactory factory, GpuShaderProgram program,
        out (string Id, string Variant) key)
    {
        var requests = new List<GpuShaderRequest>();
        var previous = GpuShaderRequestObservation.Observer;
        GpuShaderRequestObservation.Observer = requests.Add;
        IGpuShaderSet shaders;
        try
        {
            shaders = factory.CreateShaders(program);
        }
        finally
        {
            GpuShaderRequestObservation.Observer = previous;
        }

        try
        {
            key = RequireKey(requests);
            return shaders;
        }
        catch
        {
            shaders.Dispose();
            throw;
        }
    }

    internal static (string Id, string Variant) RequireKey(IEnumerable<GpuShaderRequest> requests)
    {
        var request = Assert.Single(requests.Select(item => (item.Route, item.ProgramId, item.Variant)).Distinct());
        Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
        Assert.NotNull(request.ProgramId);
        Assert.NotNull(request.Variant);
        return (request.ProgramId, request.Variant);
    }
}
