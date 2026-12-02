using System;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class GpuDispatchLimitTests
{
    static readonly GpuDispatchLimits Limits = new(32, 16, 8);

    [Theory]
    [InlineData(33u, 17u, 9u, "groupCountX", 33u)]
    [InlineData(32u, 17u, 9u, "groupCountY", 17u)]
    [InlineData(32u, 16u, 9u, "groupCountZ", 9u)]
    public void FirstOverLimitAxisDeterminesTheRefusal(uint x, uint y, uint z, string axis, uint rejected)
    {
        var refusal = Assert.Throws<ArgumentOutOfRangeException>(() => Limits.Validate(x, y, z));
        Assert.Equal(axis, refusal.ParamName);
        Assert.Equal(rejected, refusal.ActualValue);
    }

    [Theory]
    [InlineData(32u, 16u, 8u)]
    [InlineData(0u, 0u, 0u)]
    public void InclusiveLimitsAndZeroAreLegal(uint x, uint y, uint z)
        => Assert.Null(Record.Exception(() => Limits.Validate(x, y, z)));
}
