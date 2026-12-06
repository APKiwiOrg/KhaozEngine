using System;
using System.Buffers.Binary;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class ShaderValidationStructuredTests
{
    [Fact]
    public void EngineCallersAlwaysSupplyAReason()
    {
        var constructors = new[]
        {
            typeof(ShaderValidationException).GetConstructor([typeof(string)])!,
            typeof(ShaderValidationException).GetConstructor([typeof(string), typeof(Exception)])!,
        };
        Assert.Empty(RefusalConstructorFence.EngineCallers(
            [typeof(ShaderValidationException).Assembly, typeof(KhaozEngineD3D11).Assembly,
                typeof(KhaozEngineMetal).Assembly, typeof(KhaozEngineVulkan).Assembly], constructors));
        Assert.Null(new ShaderValidationException("consumer").Reason);
        var inner = new InvalidOperationException();
        var consumer = new ShaderValidationException("consumer", inner);
        Assert.Null(consumer.Reason);
        Assert.Same(inner, consumer.InnerException);
    }

}
