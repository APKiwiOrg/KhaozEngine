using System;
using System.IO;
using System.Text;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileWorldFileCaptureTests
{
    [NativeFact]
    public void CapturedManifestSyntaxFailureKeepsTheOriginalLineAndBytePosition()
    {
        using var fixture = new TileFormatParityTests.ManifestFile(
            "{\n  \"formatVersion\":1,\n  \"id\":@\n}"u8.ToArray());

        var error = Assert.Throws<TileWorldException>(() => TileWorldFiles.Open(fixture.Directory));

        Assert.Equal(TileWorldRefusal.ManifestJsonMalformed, error.Reason);
        var json = Assert.IsType<JsonException>(error.InnerException);
        Assert.Equal((2L, 7L), (json.LineNumber, json.BytePositionInLine));
    }

    [NativeFact]
    public void RawViewRetainsOriginalTextAndManifestOrderAcrossMigration()
    {
        const string text = "{\r\n // original\r\n \"formatVersion\":0, \"id\":\"original\", \"regions\":[{\"rx\":2,\"hash\":\"SECOND\"},{\"rx\":-1,\"hash\":\"FIRST\"}]\r\n}";
        var encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        using var fixture = new TileFormatParityTests.ManifestFile([.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
        var options = new TileWorldLoadOptions();
        options.RegisterMigration(0, root =>
        {
            File.WriteAllText(fixture.Path, """{"formatVersion":1,"id":"new"}""");
            root["id"] = "migrated";
            return root;
        });

        var view = TileWorldFiles.Open(fixture.Directory, options);

        Assert.Equal(text, view.ManifestText);
        Assert.Equal(new TileWorldFileRegion[] { new(new(2, 0), "SECOND"), new(new(-1, 0), "FIRST") }, view.Regions);
        Assert.Throws<NotSupportedException>(() => ((System.Collections.ICollection)view.Regions).SyncRoot);
        Assert.Equal("new", TileWorldSource.Open(fixture.Directory).Document.Id);
    }

    [Fact]
    public void FileExportCheckRefusesAMatchingAbiWithoutTheRegionReader()
    {
        const uint abi = KhaozNative.KHAOZ_NATIVE_ABI_VERSION;
        var ready = new NativeProbeResult(NativeProbeStatus.Ready, "test-rid", abi, abi);
        var failure = Assert.Throws<NativeLibraryUnavailableException>(() =>
            TileFileHandle.CheckRequiredExports(ready, symbol => symbol != nameof(KhaozNative.khaoz_tiles_read_region_file)));

        Assert.Equal(NativeProbeStatus.MissingExport, failure.Reason);
        Assert.Equal(abi, failure.ActualAbi);
    }

    [NativeTheory]
    [InlineData(null)]
    [InlineData("")]
    public void RawViewExposesTheManifestHashBeforeItVerifiesTheFile(string? hash)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        TileWorldStreamingTests.MakeWorld(fixture.Directory, "original");
        File.WriteAllText(fixture.Path, $$"""{"formatVersion":1,"id":"original","planeCount":1,"regions":[{"rx":0,"hash":{{JsonSerializer.Serialize(hash)}}}]}""");

        var view = TileWorldFiles.Open(fixture.Directory);
        var row = Assert.Single(view.Regions);
        Assert.Equal(hash, row.Hash);
        var failure = Assert.Throws<TileWorldException>(() => view.ReadRegionFile(row.Region));
        Assert.Equal(TileWorldRefusal.RegionHashMismatch, failure.Reason);
        Assert.Equal(hash, failure.ExpectedHash);
    }

    [NativeTheory]
    [InlineData("changed", TileWorldRefusal.RegionReadFailed)]
    [InlineData("changed", TileWorldRefusal.RegionHashMismatch)]
    [InlineData("unreadable", TileWorldRefusal.RegionReadFailed)]
    [InlineData("same", TileWorldRefusal.RegionReadFailed)]
    [InlineData("changes twice", TileWorldRefusal.RegionReadFailed)]
    public void FullLoadRestartsOnlyOnceAndOnlyForANewManifestRevision(string scenario, TileWorldRefusal reason)
    {
        const string first = """{"formatVersion":1,"id":"first","planeCount":1,"regions":[{"rx":-1,"hash":"first-only"},{"rx":0,"hash":"first"}]}""";
        const string next = """{"formatVersion":1,"id":"next","planeCount":1,"regions":[{"rx":1,"hash":"next"}]}""";
        using var fixture = new TileFormatParityTests.ManifestFile(Encoding.UTF8.GetBytes(first));
        var refused = new TileWorldException(reason, "First revision refused.");
        var refusedAgain = new TileWorldException(TileWorldRefusal.RegionHashMismatch, "Second region refused.");
        bool firstRegionRepaired = false;

        TileRegionFileRead Read(string _, string __, RegionCoord coord, string? hash, int planes)
        {
            if (hash == "first" && !firstRegionRepaired)
            {
                firstRegionRepaired = true;
                if (scenario == "unreadable") File.Delete(fixture.Path);
                if (scenario is "changed" or "changes twice") File.WriteAllText(fixture.Path, next);
                throw refused;
            }
            if (hash == "next" && scenario == "changes twice")
            {
                File.WriteAllText(fixture.Path, first);
                throw refusedAgain;
            }
            return new(new TileRegion(coord, planes), false);
        }

        if (scenario == "changed")
        {
            var world = TileWorldFile.LoadWithRegionReader(fixture.Directory, null, Read);
            Assert.Equal("next", world.Id);
            Assert.Equal(new RegionCoord(1, 0), Assert.Single(world.Regions).Key);
        }
        else
        {
            var failure = Assert.Throws<TileWorldException>(() => TileWorldFile.LoadWithRegionReader(fixture.Directory, null, Read));
            Assert.Same(scenario == "changes twice" ? refusedAgain : refused, failure);
        }
    }

    [NativeTheory]
    [InlineData("""{"formatVersion":1,"id":"valid","ID":"duplicate"}""", typeof(ArgumentException))]
    [InlineData("""{"formatVersion":1,"id":"valid","regions":[null]}""", typeof(NullReferenceException))]
    [InlineData("""{"formatVersion":1,"id":"valid","\uD800":1}""", typeof(InvalidOperationException))]
    [InlineData("""{"formatVersion":1,"id":"valid","markers":[{"name":null}]}""", typeof(ArgumentNullException))]
    public void BrokenManifestRetainsItsLegacyCauseInsideTheFileRefusal(string text, Type cause)
    {
        using var fixture = new TileFormatParityTests.ManifestFile(Encoding.UTF8.GetBytes(text));
        string supplied = Path.Combine(fixture.Directory, ".");
        var failure = Assert.Throws<TileWorldException>(() => TileWorldSource.Open(supplied));
        Assert.Equal(TileWorldRefusal.ManifestJsonMalformed, failure.Reason);
        Assert.Equal(TileWorldFile.ManifestPath(supplied), failure.SourceName);
        Assert.Null(failure.Region);
        Assert.IsType(cause, failure.InnerException);
        if (failure.InnerException is ArgumentException argument) Assert.Equal("key", argument.ParamName);
    }
}
