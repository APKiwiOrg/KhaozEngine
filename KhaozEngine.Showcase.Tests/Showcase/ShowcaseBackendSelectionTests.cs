using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Showcase;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Showcase;

public sealed class ShowcaseBackendSelectionTests
{
    [Fact]
    public void ExplicitBepuSelectionConstructsABepuWorld()
    {
        using IPhysicsWorld world = ShowcasePhysicsBackend.Parse(["--physics", "bepu"]).CreateWorld();

        Assert.IsType<BepuPhysicsWorld>(world);
    }

    [PhysicsNativeAssetFact(staged: true)]
    [Trait("Category", "Native")]
    public void DefaultSelectionConstructsAJoltWorld()
    {
        using IPhysicsWorld world = ShowcasePhysicsBackend.Parse([]).CreateWorld();

        Assert.IsType<JoltPhysicsWorld>(world);
    }

    [PhysicsNativeAssetFact(staged: true)]
    [Trait("Category", "Native")]
    public void ExplicitJoltSelectionConstructsAJoltWorld()
    {
        using IPhysicsWorld world = ShowcasePhysicsBackend.Parse(["--physics", "jolt"]).CreateWorld();

        Assert.IsType<JoltPhysicsWorld>(world);
    }

    [PhysicsNativeAssetFact(staged: false)]
    public void DefaultSelectionRefusesAMissingLibrary()
        => AssertSelectionRefusesAMissingLibrary(ShowcasePhysicsBackend.Parse([]));

    [PhysicsNativeAssetFact(staged: false)]
    public void ExplicitJoltSelectionRefusesAMissingLibrary()
        => AssertSelectionRefusesAMissingLibrary(ShowcasePhysicsBackend.Parse(["--physics", "jolt"]));

    private static void AssertSelectionRefusesAMissingLibrary(ShowcasePhysicsBackend backend)
    {
        var refusal = Assert.Throws<PhysicsBackendUnavailableException>(() =>
        {
            using IPhysicsWorld world = backend.CreateWorld();
        });
        Assert.Equal(PhysicsBackendUnavailableReason.LoadFailed, refusal.Reason);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, refusal.RuntimeIdentifier);
        Assert.Equal(NativeTestAbi.Current, refusal.ExpectedAbi);
        Assert.Null(refusal.ActualAbi);
    }

    [Theory]
    [InlineData("--physics")]
    [InlineData("--physics", "unknown")]
    [InlineData("--physics", "bepu", "--physics", "jolt")]
    public void InvalidPhysicsOptionsAreRejected(params string[] args)
    {
        Assert.Throws<ArgumentException>(() => ShowcasePhysicsBackend.Parse(args));
    }
}

internal sealed class PhysicsNativeAssetFactAttribute : FactAttribute
{
    public PhysicsNativeAssetFactAttribute(bool staged)
    {
        if (staged)
        {
            if (Environment.GetEnvironmentVariable("KE_NATIVE_PHYSICS") != "1")
                Skip = "Set KE_NATIVE_PHYSICS=1 with a staged physics library.";
            return;
        }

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
