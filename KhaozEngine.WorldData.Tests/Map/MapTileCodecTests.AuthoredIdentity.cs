using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapTileCodecTests
{
    static readonly MapResolveOptions IdentityOptions = new("headless", 3, "options", 2);

    [Fact]
    public void Whole_identity_refuses_unloaded_tiles_before_resolver_validation()
    {
        var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory));
        var doc = new MapDocument { Id = "partial" };
        doc.Tiles = new MapTileIndex(doc.TileSize, MapDocumentHash.SchemeVersion, null,
            [new(new(0, 0), new string('a', 64), Loaded: false)]);
        var refused = Assert.Throws<MapDocumentException>(() =>
            MapAuthoredIdentityV2.Compute(doc, closure, new("", 0, null!, 1)));

        Assert.Equal(MapDocumentRefusal.CompleteDocumentRequired, refused.Reason);
        Assert.Equal("partial", refused.DocumentId);
        Assert.Equal("ComputeWholeAuthoredIdentity", refused.Operation);
        Assert.Null(refused.FieldPath);
        Assert.Equal(MapDocumentHash.Compose(MapDocumentHash.OfManifest(doc), doc.Tiles.Entries), MapDocumentHash.OfWorld(doc));
        Assert.Equal(MapAuthoredContentDigest.Compute(new MapDocument()), MapAuthoredContentDigest.Compute(doc));

        doc = MapDocumentFile.LoadText("""
            {"formatVersion":9,"id":"partial","bounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
             "playableBounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
             "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2"}
            """);
        string whole = MapAuthoredIdentityV2.Compute(doc, closure, IdentityOptions);
        doc.Tiles = new MapTileIndex(doc.TileSize, MapDocumentHash.SchemeVersion, null, []);
        Assert.Equal(whole, MapAuthoredIdentityV2.Compute(doc, closure, IdentityOptions));
    }

    [Fact]
    public void Authored_identity_projection_orders_keys_by_UTF16_then_Z_then_X()
    {
        KeyValuePair<MapPatchKey, string>[] patches =
        [
            new(new("\uE000", 0, 0), "c"),
            new(new("\U00010000", -2, 1), "b"),
            new(new("\U00010000", 2, -1), "a"),
        ];
        var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory));
        Assert.Equal("48229ce49cde13e951788753cc2c6e7696babc6512e86ceaf6afb5bd7f3d3329",
            MapAuthoredIdentityProjection.Compute("root", "content", patches, closure, IdentityOptions));
    }

    [Fact]
    public void Authored_identity_takes_embedded_patches_by_surface_Z_then_X()
    {
        const string patch = """
            "slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==",
            "cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]}
            """;
        var doc = MapDocumentFile.LoadText("""
            {"formatVersion":9,"id":"test","tileSize":17,
             "bounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
             "playableBounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
             "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2",
             "surfaces":[{"id":"a","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},
             "heightUnitMetres":{"numerator":1,"denominator":1},"rowDirection":"PositiveZ","datum":"WorldY0"},
             "role":"SupportFloor","presencePolicy":"Native",
             "semanticSha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}],
             "surfacePatches":[{"key":{"surfaceId":"a","slotX":"1",
            """ + patch + """,{"key":{"surfaceId":"a","slotX":"0",""" + patch + "]}");
        var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory));
        Assert.Equal("3b75199a93090895668aee04788b68e6a5232bf091c7ad1ac3da8afb03fccd25",
            MapAuthoredIdentityV2.Compute(doc, closure, IdentityOptions));
    }

    [Fact]
    public void Authored_identity_of_one_map_agrees_across_whole_loaded_and_pinned_storage()
    {
        var document = MapDocumentFile.LoadText("""
            {"formatVersion":9,"id":"test","tileSize":17,
             "bounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
             "playableBounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
             "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2",
             "playerSpawns":[{"id":"a","x":-1}]}
            """);
        string directory = Path.Combine(Path.GetTempPath(), "khaoz-map-authored-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(directory));
            string expected = MapAuthoredIdentityV2.Compute(document, closure, IdentityOptions);
            Assert.Equal(expected, MapAuthoredIdentityProjection.Compute(MapSurfaceSemantics.RootDigest(document),
                MapAuthoredContentDigest.Compute(document), [], closure, IdentityOptions));
            MapDocumentFile.SaveTiled(document, directory);
            Assert.Equal(expected, MapAuthoredIdentityV2.Compute(MapStoredSurfaceSource.Open(directory), closure, IdentityOptions));
            Assert.Equal(expected, MapAuthoredIdentityV2.Compute(MapDocumentFile.LoadTiled(directory), closure, IdentityOptions));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Authored_identity_checks_the_resolver_before_options()
    {
        var closure = MapAssetClosure.Load([], new MapDirectoryAssetSource(AppContext.BaseDirectory));
        var doc = new MapDocument();
        var bad = new MapResolveOptions("", 0, null!, 1);
        var noResolver = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(doc, closure, bad));
        Assert.Equal(MapDocumentRefusal.ResolverContractMismatch, noResolver.Reason);
        Assert.Equal("resolverIdentity", noResolver.FieldPath);
        Assert.Null(noResolver.PayloadVersion);
        Assert.Equal(MapSupportRecipe.LegacyXzCallbackV1, noResolver.SupportRecipe);
        Assert.Equal(MapSupportRecipe.AuthoredBindingsV2, noResolver.ExpectedSupportRecipe);
        doc.ResolverIdentity = new(1, 2);
        var recipe = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(doc, closure, bad));
        Assert.Equal("supportRecipe", recipe.FieldPath);
        Assert.Equal(1, recipe.PayloadVersion);
        Assert.Equal(2, recipe.ResolverVersion);
        doc.SupportRecipe = MapSupportRecipe.AuthoredBindingsV2;
        var resolver = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(doc, closure, bad));
        Assert.Equal("ResolverVersion", resolver.FieldPath);
        Assert.Equal(1, resolver.OptionsResolverVersion);
        Assert.Equal(2, resolver.ExpectedResolverVersion);
        bad = bad with { ResolverVersion = 2 };
        var builder = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(doc, closure, bad));
        Assert.Equal("BuilderId", builder.FieldPath);
        Assert.Equal("", builder.ActualText);
        bad = bad with { BuilderId = "builder" };
        var version = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(doc, closure, bad));
        Assert.Equal(MapDocumentRefusal.ValueOutsideRange, version.Reason);
        Assert.Equal("BuilderVersion", version.FieldPath);
        Assert.Equal(0, version.ActualInteger);
        Assert.Equal(1, version.MinimumInteger);
        bad = bad with { BuilderVersion = 1 };
        var hash = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(doc, closure, bad));
        Assert.Equal("OptionsHash", hash.FieldPath);
        Assert.Null(hash.ActualText);
    }
}
