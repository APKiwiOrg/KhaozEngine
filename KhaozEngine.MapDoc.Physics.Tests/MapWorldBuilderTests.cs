using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Physics;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

public class MapWorldBuilderTests
{
    [Fact]
    public void TwoIndependentHeads_BuildIdenticalWorlds()
    {
        var a = NativeWorldFixtures.BuildStackedCave();
        var b = NativeWorldFixtures.BuildStackedCave();
        Assert.Equal(a.BuildHash, b.BuildHash);
        Assert.Equal(a.AuthoredHash, b.AuthoredHash);
        Assert.Equal(a.Statics.Select(s => (s.OwnerId, s.Digest, s.Position, s.Orientation)), b.Statics.Select(s => (s.OwnerId, s.Digest, s.Position, s.Orientation)));
    }

    [Fact]
    public void InvalidInputs_Refuse()
    {
        var partial = Assert.Throws<MapDocumentException>(() => NativeWorldFixtures.BuildPartialWindow());
        Assert.Equal(MapDocumentRefusal.CompleteDocumentRequired, partial.Reason);
        Assert.Equal("BuildWorld", partial.Operation);
        Assert.NotNull(partial.DocumentId);
        Assert.Equal(new[] { "crate", "far-crate" },
            NativeWorldFixtures.BuildPartialWindow(loadWholeWorld: true).Document.Placements.Select(p => p.PlacementId));

        var resolver = Assert.Throws<MapDocumentException>(() => NativeWorldFixtures.BuildWithResolverMismatch());
        Assert.Equal(MapDocumentRefusal.ResolverContractMismatch, resolver.Reason);
        Assert.Equal(1, resolver.PayloadVersion);
        Assert.Equal(2, resolver.ResolverVersion);
        Assert.Equal(1, resolver.OptionsResolverVersion);
        Assert.Equal(2, resolver.ExpectedResolverVersion);
        var matching = NativeWorldFixtures.Crate();
        MapBuiltWorld matched = MapWorldBuilder.Build(matching.Document, matching.Assets, NativeWorldFixtures.Options());
        Assert.True(matched.IsNative);
        Assert.Equal("crate", Assert.Single(matched.Document.Placements).PlacementId);

        var legacy = NativeWorldFixtures.LegacyCrate();
        string beforeLegacy = MapDocumentFile.SaveText(legacy.Document);
        var height = Assert.Throws<MapDocumentException>(() => MapWorldBuilder.Build(legacy.Document, legacy.Assets,
            NativeWorldFixtures.Options() with { Resolve = NativeWorldFixtures.LegacyResolveOptions }));
        Assert.Equal(MapDocumentRefusal.SupportLegacyHeightRequired, height.Reason);
        Assert.Equal(1, height.ResolverVersion);
        Assert.Equal("legacySupportHeight", height.FieldPath);
        Assert.Equal(beforeLegacy, MapDocumentFile.SaveText(legacy.Document));
        MapBuiltWorld supported = MapWorldBuilder.Build(legacy.Document, legacy.Assets,
            NativeWorldFixtures.Options() with { Resolve = NativeWorldFixtures.LegacyResolveOptions, LegacySupportHeight = (_, _) => 0f });
        Assert.False(supported.IsNative);
        Assert.Equal("crate", Assert.Single(supported.Document.Placements).PlacementId);

        Assert.Throws<MapDocumentException>(() => NativeWorldFixtures.BuildWithPlacementScale(float.NaN));
        Assert.Equal(1f, Assert.Single(NativeWorldFixtures.BuildWithPlacementScale(1f).Document.Placements).Transform.Scale);
        Assert.Throws<MapDocumentException>(() => NativeWorldFixtures.BuildWithPlacementScale(0f));
        Assert.Equal(0.5f, Assert.Single(NativeWorldFixtures.BuildWithPlacementScale(0.5f).Document.Placements).Transform.Scale);
        var outside = NativeWorldFixtures.LegacyCrate();
        outside.Document.Bounds = new() { MinX = -64, MinZ = -64, MaxX = 1_000_065f, MaxZ = 64 };
        outside.Document.Placements[0].X = 1_000_001f;
        string beforeLimit = MapDocumentFile.SaveText(outside.Document);
        var coordinate = Assert.Throws<MapDocumentException>(() => MapWorldBuilder.Build(outside.Document, outside.Assets,
            NativeWorldFixtures.Options() with { Resolve = NativeWorldFixtures.LegacyResolveOptions, LegacySupportHeight = (_, _) => 0f }));
        Assert.Equal(MapDocumentRefusal.PrefabWorldCoordinateLimitExceeded, coordinate.Reason);
        Assert.Equal("crate", coordinate.OwnerId);
        Assert.Equal(1_000_001d, coordinate.PositionX);
        Assert.Equal(0d, coordinate.PositionY);
        Assert.Equal(0d, coordinate.PositionZ);
        Assert.Equal(1_000_000L, coordinate.Limit);
        Assert.Equal(beforeLimit, MapDocumentFile.SaveText(outside.Document));
        Assert.Equal(1_000_000f,
            Assert.Single(NativeWorldFixtures.BuildWithPlacementAt(1_000_000f).Document.Placements).Transform.Position.X);
    }

    [Fact]
    public void BuildHash_FollowsPolicyIdentityAndChunkPolicy()
    {
        var f = NativeWorldFixtures.StackedCave();
        string baseline = MapWorldBuilder.Build(f.Document, f.Assets, NativeWorldFixtures.Options()).BuildHash;
        Assert.NotEqual(baseline, MapWorldBuilder.Build(f.Document, f.Assets, NativeWorldFixtures.Options() with { ConsumerPolicyIdentity = "other" }).BuildHash);
        Assert.NotEqual(baseline, MapWorldBuilder.Build(f.Document, f.Assets, NativeWorldFixtures.Options() with { Chunks = new MapTerrainChunkPolicy(512) }).BuildHash);
    }

    [Theory]
    [InlineData("BuilderVersion", 0, 1)]
    [InlineData("Chunks.MaxTrianglesPerChunk", 63, 64)]
    [InlineData("Chunks.MaxTrianglesPerChunk", 1025, 1024)]
    public void InvalidPolicyNumbers_IdentifyTheFieldAndAdmitItsBoundary(string field, int invalid, int valid)
    {
        var f = NativeWorldFixtures.Crate();
        var options = NativeWorldFixtures.Options();
        MapWorldBuildOptions WithValue(int value) => field == "BuilderVersion"
            ? options with { BuilderVersion = value } : options with { Chunks = new(value) };
        string before = MapDocumentFile.SaveText(f.Document);
        var error = Assert.Throws<MapWorldBuildRangeException>(() => MapWorldBuilder.Build(f.Document, f.Assets, WithValue(invalid)));
        Assert.IsAssignableFrom<ArgumentOutOfRangeException>(error);
        Assert.Equal("options", error.ParamName);
        Assert.Null(error.ActualValue);
        Assert.Equal(MapDocumentRefusal.ValueOutsideRange, error.Reason);
        Assert.Equal(field, error.FieldPath);
        Assert.Equal(invalid, error.ActualInteger);
        Assert.Equal(field == "BuilderVersion" ? 1 : 64, error.MinimumInteger);
        Assert.Equal(field == "BuilderVersion" ? (long?)null : 1024, error.MaximumInteger);
        Assert.Equal(before, MapDocumentFile.SaveText(f.Document));
        Assert.NotEmpty(MapWorldBuilder.Build(f.Document, f.Assets, WithValue(valid)).Statics);
    }

    [Fact]
    public void BlankConsumerPolicy_IdentifiesTheRequiredIdentity()
    {
        var f = NativeWorldFixtures.Crate();
        var options = NativeWorldFixtures.Options();
        var error = Assert.Throws<MapWorldBuildArgumentException>(() =>
            MapWorldBuilder.Build(f.Document, f.Assets, options with { ConsumerPolicyIdentity = " " }));
        Assert.IsAssignableFrom<ArgumentException>(error);
        Assert.Equal("options", error.ParamName);
        Assert.Equal(MapDocumentRefusal.SchemaValueRequired, error.Reason);
        Assert.Equal("ConsumerPolicyIdentity", error.FieldPath);
        Assert.Equal(" ", error.ActualText);
        Assert.NotEmpty(MapWorldBuilder.Build(f.Document, f.Assets, options).Statics);
    }

    [Fact]
    public void DuplicateStaticOwners_IdentifyTheSharedOwner()
    {
        var f = NativeWorldFixtures.Crate();
        var options = NativeWorldFixtures.Options();
        string terrainOwner = MapWorldBuilder.Build(f.Document, f.Assets, options).Statics.First(s => s.Kind == MapStaticKind.TerrainChunk).OwnerId;
        f.Document.Placements[0].Id = terrainOwner;
        string before = MapDocumentFile.SaveText(f.Document);
        var error = Assert.Throws<MapDocumentException>(() => MapWorldBuilder.Build(f.Document, f.Assets, options));
        Assert.Equal(MapDocumentRefusal.IdentityDuplicate, error.Reason);
        Assert.Equal(terrainOwner, error.OwnerId);
        Assert.Equal(before, MapDocumentFile.SaveText(f.Document));
        f.Document.Placements[0].Id = "crate";
        var control = MapWorldBuilder.Build(f.Document, f.Assets, options);
        Assert.NotEmpty(control.Statics);
        Assert.Equal(control.Statics.Count, control.Statics.Select(s => s.OwnerId).Distinct().Count());
    }

    [Fact]
    public void FeatureQueryLimits_AreReportedNotRefused()
    {
        var world = NativeWorldFixtures.BuildTreeAndWideCompound();
        Assert.Contains(new MapStaticDiagnostic("tree", MapFeatureQuerySupport.CurvedLeaf), world.Diagnostics);
        Assert.Contains(new MapStaticDiagnostic("parapet-70", MapFeatureQuerySupport.LeafCapacity), world.Diagnostics);
        Assert.Contains(new MapStaticDiagnostic("long-wall", MapFeatureQuerySupport.LocalExtent), world.Diagnostics);
        Assert.DoesNotContain(world.Diagnostics, d => d.OwnerId == "crate");
        Assert.DoesNotContain(world.Diagnostics, d => d.OwnerId == "spread-boxes");
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    [Trait("Issue", "2131")]
    public void LegacyTerrainSupport_PinsGroundSnappedColliderPose()
    {
        const uint ridgeSampleZBits = 0x3B7F7FFBu;
        // The legacy ridge exponential rounds differently in the macOS math library.
        uint expectedYBits = OperatingSystem.IsMacOS() ? 0x3F7FFF80u : 0x3F7FFF81u;
        var fixture = NativeWorldFixtures.LegacyCrate();
        var placement = Assert.Single(fixture.Document.Placements);
        placement.Y = null;
        placement.Z = BitConverter.UInt32BitsToSingle(ridgeSampleZBits);
        fixture.Document.Terrain.GentleAmplitude = 0f;
        fixture.Document.Terrain.Features.Add(new RidgeFeatureDoc { Height = 1f, Width = 1f });
        var field = MapRuntime.BuildField(fixture.Document, MapDocRegistry.CreateDefault());

        var world = MapWorldBuilder.Build(fixture.Document, fixture.Assets, NativeWorldFixtures.Options() with
        {
            Resolve = NativeWorldFixtures.LegacyResolveOptions,
            LegacySupportHeight = field.SampleHeight,
        });

        var collider = Assert.Single(world.Statics);
        Assert.Equal(MapStaticKind.Placement, collider.Kind);
        Assert.Equal("crate", collider.OwnerId);
        Assert.Equal(0u, BitConverter.SingleToUInt32Bits(collider.Position.X));
        Assert.Equal(expectedYBits, BitConverter.SingleToUInt32Bits(collider.Position.Y));
        Assert.Equal(ridgeSampleZBits, BitConverter.SingleToUInt32Bits(collider.Position.Z));
        Assert.Equal((0u, 0u, 0u, 0x3F800000u),
            (BitConverter.SingleToUInt32Bits(collider.Orientation.X), BitConverter.SingleToUInt32Bits(collider.Orientation.Y),
                BitConverter.SingleToUInt32Bits(collider.Orientation.Z), BitConverter.SingleToUInt32Bits(collider.Orientation.W)));
    }

    [Fact]
    public void LegacyWorld_KeepsAnalyticTerrainAndIdentifiesItsSculpt()
    {
        Func<float, float, float> height = (_, _) => 0f;
        MapBuiltWorld world = NativeWorldFixtures.BuildLegacyCrateWithSculpt(1.5f, height);
        Assert.False(world.IsNative);
        Assert.Empty(world.Terrain.Chunks);
        Assert.Same(height, world.LegacySupportHeight);
        // Tile (0, 0) at 0.5 m cells reaches one cell past its first and last cell centres.
        Assert.Equal(new MapResolvedBounds(-0.5f, -0.5f, 16f, 16f), world.LegacySculptTiles[0].Footprint);

        MapBuiltWorld edited = NativeWorldFixtures.BuildLegacyCrateWithSculpt(2f, height);
        Assert.NotEqual(world.LegacyTerrainIdentity, edited.LegacyTerrainIdentity);
        Assert.Equal(world.LegacyTerrainBlockDigest, edited.LegacyTerrainBlockDigest);
    }
}
