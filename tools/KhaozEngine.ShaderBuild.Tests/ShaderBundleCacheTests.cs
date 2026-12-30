using System;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderBundleCacheTests : ShaderBundleCacheCase
{
    [Theory]
    [InlineData("")]
    [InlineData("compute")]
    [InlineData("fragmentTargets")]
    public void Warm_cache_matches_clean_serial_bundle_bytes(string fixture)
    {
        var manifest = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture, "programs.json");
        var serial = BuildUncached(manifest, degree: "1");
        var parallel = BuildUncached(manifest, degree: "4");
        var cold = BuildCached(manifest);
        Assert.NotEmpty(Directory.GetFiles(Cache, "*.stage"));
        var warm = BuildCached(manifest);

        Assert.Equal(serial, parallel);
        Assert.Equal(serial, cold);
        Assert.Equal(serial, warm);
    }
}
