using System.Collections.Generic;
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
            var request = Assert.Single(requests);
            Assert.Equal(GpuShaderRequestRoute.Bundled, request.Route);
            Assert.NotNull(request.ProgramId);
            Assert.NotNull(request.Variant);
            key = (request.ProgramId, request.Variant);
            return shaders;
        }
        catch
        {
            shaders.Dispose();
            throw;
        }
    }
}
