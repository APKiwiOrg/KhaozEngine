using System.IO;
using System.Text;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.Tests.WorldData;

public sealed class TilePrefabAdmissionTests
{
    [NativeFact]
    public void PrefabAdmissionMeasuresCornersBeforeNarrowing()
    {
        using var fixture = Prefab("""{"name":"wide","width":65536,"height":65536,"planeCount":1,"planes":[null]}""");

        var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(fixture.Path));

        Assert.Equal(TileWorldRefusal.PrefabFootprintTooLarge, error.Reason);
        Assert.Equal((fixture.Path, "wide"), (error.SourceName, error.PrefabName));
        Assert.Equal(4_295_098_369L, error.Actual);
        Assert.Equal(16_777_216L, error.Limit);
    }

    [NativeFact]
    public void PrefabDtoConversionPrecedesLaterSyntaxFailure()
    {
        using var fixture = Prefab("""{"width":"wrong","height":}""");

        var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(fixture.Path));

        Assert.Equal(TileWorldRefusal.PrefabJsonMalformed, error.Reason);
        Assert.Equal("$.width", error.Field);
        Assert.IsType<JsonException>(error.InnerException);
    }

    [NativeFact]
    public void PrefabSyntaxFailureKeepsTheOriginalLineAndBytePosition()
    {
        using var fixture = Prefab("{\n  \"width\":1,\n  \"height\":@\n}");

        var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(fixture.Path));

        Assert.Equal(TileWorldRefusal.PrefabJsonMalformed, error.Reason);
        var json = Assert.IsType<JsonException>(error.InnerException);
        Assert.Equal((2L, 11L), (json.LineNumber, json.BytePositionInLine));
    }

    [NativeFact]
    public unsafe void PrefabRepairedAfterTheNativeReadStillReportsThatRefusal()
    {
        using var fixture = Prefab("{\n  \"width\":1,\n  \"height\":@\n}");
        khaoz_tiles_refusal refusal;
        int status;
        using var owner = new TileFileHandle();
        fixed (char* path = fixture.Path)
        {
            var input = TileFileHandle.PathView(path, fixture.Path.Length);
            ulong token;
            status = khaoz_tiles_open_prefab(&input, &token, &refusal);
            owner.Own(token);
        }
        Assert.Equal((int)KHAOZ_OK, status);
        File.WriteAllText(fixture.Path, """{"width":1,"height":1,"planeCount":1,"planes":[null]}""");

        var captured = refusal;
        var error = Assert.Throws<TileWorldException>(
            () => TileNativeRefusal.ThrowIfDetachedFileFailed(status, captured, fixture.Path, fixture.Path, KHAOZ_TILES_FILE_PREFAB_ROWS));

        Assert.Equal(TileWorldRefusal.PrefabJsonMalformed, error.Reason);
        Assert.Equal("$.height", error.Field);
        var json = Assert.IsType<JsonException>(error.InnerException);
        Assert.Null(json.LineNumber);
        Assert.Null(json.BytePositionInLine);
    }

    [NativeFact]
    public void PrefabObjectsPrecedeMarkersAndLayerDecoding()
    {
        using var fixture = Prefab("""
            {"name":"box","width":1,"height":1,"planeCount":1,"planes":[{"settings":"!"}],
             "objects":[{"archetypeId":"crate","x":-1,"plane":-1}],"markers":[null]}
            """);

        var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(fixture.Path));

        Assert.Equal(TileWorldRefusal.PrefabObjectOutsideBounds, error.Reason);
        Assert.Equal(("box", "crate"), (error.PrefabName, error.ArchetypeId));
        Assert.Equal(new TileCoord(-1, 0, -1), error.Tile);
    }

    [NativeTheory]
    [InlineData("objects")]
    [InlineData("markers")]
    public void NullPrefabPlacementKeepsTheLegacyCauseInsideTheFileRefusal(string member)
    {
        using var fixture = Prefab($$"""{"width":1,"height":1,"planeCount":1,"planes":[null],"{{member}}":[null]}""");

        var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(fixture.Path));

        Assert.Equal(TileWorldRefusal.PrefabJsonMalformed, error.Reason);
        Assert.Equal((fixture.Path, $"$.{member}[0]"), (error.SourceName, error.Field));
        Assert.IsType<System.NullReferenceException>(error.InnerException);
    }

    [NativeTheory]
    [InlineData(false, typeof(FileNotFoundException))]
    [InlineData(true, typeof(DirectoryNotFoundException))]
    public void PrefabReadFailureKeepsItsLogicalSourceAndIoCause(bool missingParent, System.Type cause)
    {
        using var fixture = Prefab("{}");
        string directory = missingParent ? Path.Combine(fixture.Directory, "missing") : fixture.Directory;
        string path = Path.Combine(directory, "prefab.json");

        var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Load(path));

        Assert.Equal(TileWorldRefusal.PrefabReadFailed, error.Reason);
        Assert.Equal(path, error.SourceName);
        Assert.IsType(cause, error.InnerException);
    }

    private static TileFormatParityTests.ManifestFile Prefab(string body) => new(Encoding.UTF8.GetBytes(body));
}
