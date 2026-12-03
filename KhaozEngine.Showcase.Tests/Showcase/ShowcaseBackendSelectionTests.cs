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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BepuIsTheDefaultAndCanBeSelectedExplicitly(bool explicitlySelected)
    {
        using IPhysicsWorld world = ShowcasePhysicsBackend.Parse(explicitlySelected ? ["--physics", "bepu"] : [])
            .CreateWorld();

        Assert.IsType<BepuPhysicsWorld>(world);
    }

    [PhysicsNativeAssetFact(staged: true)]
    [Trait("Category", "Native")]
    public void ExplicitJoltSelectionConstructsAJoltWorld()
    {
        using IPhysicsWorld world = ShowcasePhysicsBackend.Parse(["--physics", "jolt"]).CreateWorld();

        Assert.IsType<JoltPhysicsWorld>(world);
    }

    [PhysicsNativeAssetFact(staged: false)]
    public void ExplicitJoltSelectionRefusesAMissingLibrary()
    {
        var backend = ShowcasePhysicsBackend.Parse(["--physics", "jolt"]);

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
