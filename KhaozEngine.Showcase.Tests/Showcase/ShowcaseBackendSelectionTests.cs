using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Showcase;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Showcase;

public sealed class ShowcaseBackendSelectionTests
{
    [Fact]
    [Trait("Category", "Native")]
    public void DefaultSelectionConstructsAJoltWorld()
    {
        using IPhysicsWorld world = ShowcasePhysics.CreateWorld();

        Assert.IsType<JoltPhysicsWorld>(world);
    }

    [MissingPhysicsLibraryFact]
    public void DefaultSelectionRefusesAMissingLibrary()
    {
        var refusal = Assert.Throws<PhysicsBackendUnavailableException>(() =>
        {
            using IPhysicsWorld world = ShowcasePhysics.CreateWorld();
        });
        Assert.Equal(PhysicsBackendUnavailableReason.LoadFailed, refusal.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, refusal.RuntimeIdentifier);
        Assert.Equal(NativeTestAbi.Current, refusal.ExpectedAbi);
        Assert.Null(refusal.ActualAbi);
    }
}

internal sealed class MissingPhysicsLibraryFactAttribute : FactAttribute
{
    public MissingPhysicsLibraryFactAttribute()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string? library = rid switch
        {
            "win-x64" => "khaoz_native.dll",
            "linux-x64" or "linux-arm64" => "libkhaoz_native.so",
            "osx-arm64" => "libkhaoz_native.dylib",
            _ => null,
        };
        string output = AppContext.BaseDirectory;
        if (library is null || File.Exists(Path.Combine(output, library))
            || File.Exists(Path.Combine(output, "runtimes", rid, "native", library)))
            Skip = "Requires a supported RID with no staged native library.";
    }
}
