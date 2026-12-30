using System;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderResourcePlacementNestedTests : ShaderResourcePlacementCase
{
    [Theory]
    [InlineData("ParameterBlock<Container> Data;", "Data.Storage.Load(0)", "Data", "Data.Storage", ShaderBuildFailure.ManifestInvalid)]
    [InlineData("[[vk::binding(0, 0)]] ConstantBuffer<Container> Data;", "Data.Addend + Data.Storage.Load(0)", "Data", "Data.Storage", ShaderBuildFailure.ManifestInvalid)]
    [InlineData("[[vk::binding(0, 0)]] RESOURCE Storage[1];", "Storage[0].Load(0)", "Storage", "Storage", ShaderBuildFailure.ResourceKindUnsupported)]
    public void Nested_structured_storage_identifies_the_leaf_before_layout_validation(
        string declaration, string read, string root, string member, ShaderBuildFailure rawFailure)
    {
        var source = $$"""
            struct Container { uint Addend; RESOURCE Storage; };
            {{declaration}}
            [[vk::binding(0, 1)]] [[vk::image_format("r32ui")]] WTexture2D<uint> Result;
            [shader("compute")]
            [numthreads(1, 1, 1)]
            void computeMain(uint3 id : SV_DispatchThreadID) { Result.Store(id.xy, {{read}}); }
            """;

        AssertRefusal("compute", source.Replace("RESOURCE", "StructuredBuffer<uint>", StringComparison.Ordinal),
            ShaderBuildFailure.StructuredStorageUnsupported, member);
        AssertRefusal("compute", source.Replace("RESOURCE", "ByteAddressBuffer", StringComparison.Ordinal),
            rawFailure, root, rawFailure == ShaderBuildFailure.ResourceKindUnsupported ? "computeMain" : null);
    }

    [Fact]
    public void A_structured_resource_inside_an_entry_point_parameter_names_the_member()
    {
        var source = "struct Container { RESOURCE Storage; };\n" +
            EntryPointSource("compute", "uniform Container Data", "Data.Storage.Load(0)");

        AssertRefusal("compute", source.Replace("RESOURCE", "StructuredBuffer<uint>", StringComparison.Ordinal),
            ShaderBuildFailure.StructuredStorageUnsupported, "Data.Storage", "computeMain");
        AssertRefusal("compute", source.Replace("RESOURCE", "ByteAddressBuffer", StringComparison.Ordinal),
            ShaderBuildFailure.ResourcePlacementUnsupported, "Data.Storage", "computeMain");
    }
}
