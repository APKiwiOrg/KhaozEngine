using System;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderResourcePlacementTests : ShaderResourcePlacementCase
{
    [Theory]
    [InlineData("compute", false)]
    [InlineData("compute", true)]
    [InlineData("vertex", false)]
    [InlineData("vertex", true)]
    [InlineData("fragment", false)]
    [InlineData("fragment", true)]
    public void Entry_point_storage_is_refused_before_it_can_disappear_from_the_bundle(string stage, bool writable)
    {
        var source = EntryPointSource(stage, "uniform RESOURCE Storage", "Storage.Load(0)");
        var structured = writable ? "RWStructuredBuffer<uint>" : "StructuredBuffer<uint>";
        var raw = writable ? "RWByteAddressBuffer" : "ByteAddressBuffer";

        AssertRefusal(stage, source.Replace("RESOURCE", structured, StringComparison.Ordinal),
            ShaderBuildFailure.StructuredStorageUnsupported, "Storage", stage + "Main");
        AssertRefusal(stage, source.Replace("RESOURCE", raw, StringComparison.Ordinal),
            ShaderBuildFailure.ResourcePlacementUnsupported, "Storage", stage + "Main");
    }

    [Theory]
    [InlineData("uniform Texture2D<uint> Storage", "Storage.Load(int3(0, 0, 0))")]
    [InlineData("uniform uint Storage", "Storage")]
    public void Entry_point_bindings_are_refused_even_without_a_storage_buffer(string declaration, string read)
    {
        var source = EntryPointSource("compute", declaration, read);

        AssertRefusal("compute", source, ShaderBuildFailure.ResourcePlacementUnsupported, "Storage", "computeMain");
    }
}
