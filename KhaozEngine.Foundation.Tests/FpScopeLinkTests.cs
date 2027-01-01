using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using KhaozEngine.Determinism;
using Xunit;

namespace KhaozEngine.Tests;

[Collection("AllocSensitive")]
public sealed class FpScopeLinkTests
{
    [Fact]
    public void The_first_floating_point_scope_of_a_window_allocates_nothing()
    {
        // Another test may have linked the functions already, and a copy of the assembly has its own.
        string folder = Path.GetDirectoryName(typeof(FpScopeLinkTests).Assembly.Location)!;
        var context = new AssemblyLoadContext("floating point scope", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(Path.Combine(folder, "KhaozEngine.Determinism.dll"));
            Assembly copy = context.LoadFromAssemblyPath(typeof(FpScopeLinkTests).Assembly.Location);
            Assert.Equal(0L, copy.GetType(typeof(FpScopeLinkTests).FullName!)!.GetMethod(nameof(BytesOfAScope))!.Invoke(null, null));
        }
        finally { context.Unload(); }
    }

    public static long BytesOfAScope()
    {
        // The probe of the platform allocates once. It does not call every function that a scope calls.
        Assert.True(DeterministicFp.IsSupported);
        return AllocationMeasurement.Measure("a floating point scope", static () =>
        {
            using var scope = DeterministicFpScope.Enter();
        });
    }
}
