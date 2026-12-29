using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileSaveDocumentAdmissionTests(ITestOutputHelper output)
{
    private static readonly RegionCoord Home = new(0, 0);

    [NativeTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Save_requires_the_source_to_preserve_unloaded_markers_when_the_manifest_cannot_be_used(bool hasSource, bool nullMarkers)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string folder = fixture.Directory;
        var world = new TileWorldDocument { Id = "markers", PlaneCount = 1 };
        world.GetOrCreateRegion(Home);
        var carried = new RegionCoord(1, 0);
        world.GetOrCreateRegion(carried);
        world.SetMarker("spawn", carried.OriginX, 2, 0, ["entry"]);
        TileWorldFile.Save(world, folder);

        var source = TileWorldSource.Open(folder);
        source.EnsureLoaded(Home);
        source.Document.SetUnderlay(1, 1, 0, 2);
        TileSaveFault fault = nullMarkers ? default : new(TileSaveStep.PreviousManifest);
        if (nullMarkers)
        {
            var root = JsonNode.Parse(File.ReadAllText(fixture.Path))!;
            root["markers"] = null;
            File.WriteAllText(fixture.Path, root.ToJsonString());
        }
        if (!hasSource)
        {
            source.Document.Source = null;
            byte[] manifest = File.ReadAllBytes(fixture.Path);
            var error = Assert.Throws<TileWorldException>(() =>
                TileWorldFile.SaveWithLock(source.Document, folder, force: false, fault));
            Assert.Equal(TileWorldRefusal.ManifestReadFailed, error.Reason);
            Assert.Equal(fixture.Path, error.SourceName);
            Assert.Equal(manifest, File.ReadAllBytes(fixture.Path));
            return;
        }
        TileWorldFile.SaveWithLock(source.Document, folder, force: false, fault);

        var reopened = TileWorldSource.Open(folder);
        Assert.False(source.IsLoaded(carried));
        Assert.False(reopened.IsLoaded(carried));
        var before = Assert.IsType<TileMarker>(source.FindMarker("spawn"));
        var after = Assert.IsType<TileMarker>(reopened.FindMarker("spawn"));
        Assert.Equal(before.Coord, after.Coord);
        Assert.Equal(before.Tags, after.Tags);
    }

    [NativeFact]
    public void Validator_reports_header_and_region_values_that_cannot_be_saved()
    {
        var world = new TileWorldDocument { TileSize = float.PositiveInfinity, PlaneHeight = float.PositiveInfinity };
        world.GetOrCreateRegion(Home).Markers.Add(new TileMarker { Name = null!, X = 1, Z = 2 });

        IReadOnlyList<TileWorldIssue> issues = TileWorldValidator.Validate(world, new TileWorldCatalogs());

        Assert.Equal(["header.tileSize", "header.planeHeight", "marker.name"], issues.Select(issue => issue.Code));
        Assert.Equal(Home, issues[2].Region);
        Assert.Equal(new TileCoord(1, 2, 0), issues[2].Tile);
    }

    [NativeFact]
    public void Every_admitted_value_can_be_saved_or_refused_without_changing_the_world()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string folder = fixture.Directory;
        string regionPath = TileWorldFile.RegionPath(folder, Home);
        var world = new TileWorldDocument { Id = "sample", DisplayName = "Sample", PlaneCount = 1 };
        world.GetOrCreateRegion(Home);
        world.CatalogPaths.Add("catalog.json");
        world.SetMarker("spawn", 1, 1, 0, ["fixture"]);
        world.SetClearance(new TileClearanceSettings("models", 0.25f, "waived",
            [new("paths", ["subject"], ["obstacle"], 0.125f)]));
        world.SetFoliageLayer(new TileFoliageLayer("grass", 0, 1, 1, 2, 1, 1, [128], 5,
            1, 1, 2, 0.5f, [new("grass", 1)], [1], doorClearance: 0.25f, edgeFade: 0.25f));
        TileWorldFile.Save(world, folder);
        string oldHash = TileWorldHash.OfRegionBytes(File.ReadAllBytes(regionPath));
        byte[] region = """
            {"rx":0,"rz":0,"planes":[{"heights":null,"underlay":null,"overlay":null,"overlayShape":null,"overlayRotation":null,"settings":null}],
             "objects":[{"id":1,"archetypeId":"crate","x":1,"z":1,"plane":0,"rotation":1,"tags":["fixture"]}],
             "markers":[{"name":"spawn","x":1,"z":1,"plane":0,"tags":["fixture"]}]}
            """u8.ToArray();
        string regionHash = TileWorldHash.OfRegionBytes(region);
        string manifestText = File.ReadAllText(fixture.Path).Replace(oldHash, regionHash, StringComparison.Ordinal);
        byte[] manifest = Encoding.UTF8.GetBytes(manifestText);
        byte[] lockFile = File.ReadAllBytes(Path.Combine(folder, ".tileworld-save.lock"));
        string[] replacements = ["null", "1e999", "-1", "0", "9223372036854775808", "\"\"", "\"\\uD800\"", "[]", "{}"];
        var failures = new List<string>();
        int loaded = 0, refusedLoad = 0, refusedSave = 0;
        byte[]? currentRegion = null;

        foreach (bool editRegion in new[] { false, true })
        {
            byte[] original = editRegion ? region : manifest;
            var fields = Values(original);
            Assert.NotEmpty(fields);
            foreach (var field in fields)
            foreach (string replacement in replacements)
            {
                byte[] changed = Replace(original, field.Start, field.End, replacement);
                byte[] beforeRegion = editRegion ? changed : region;
                byte[] beforeManifest = editRegion
                    ? Encoding.UTF8.GetBytes(manifestText.Replace(regionHash, TileWorldHash.OfRegionBytes(changed), StringComparison.Ordinal))
                    : changed;
                if (!ReferenceEquals(currentRegion, beforeRegion)) File.WriteAllBytes(regionPath, beforeRegion);
                currentRegion = beforeRegion;
                File.WriteAllBytes(fixture.Path, beforeManifest);
                string subject = $"{(editRegion ? "region" : "manifest")} {field.Name} = {replacement}";
                TileWorldDocument admitted;
                try { admitted = TileWorldFile.Load(folder); }
                catch (Exception ex) when (ex is TileWorldException or ArgumentException or InvalidOperationException or NullReferenceException)
                {
                    refusedLoad++;
                    continue;
                }

                loaded++;
                TileWorldDocument expected = TileWorldFile.Load(folder);
                foreach (TileWorldDocument document in new[] { admitted, expected })
                {
                    document.GetOrCreateRegion(Home);
                    document.SetUnderlay(2, 2, 0, 4);
                }
                try { TileWorldFile.Save(admitted, folder); }
                catch (Exception ex) when (ex is TileWorldException or ArgumentException or InvalidOperationException or NullReferenceException)
                {
                    refusedSave++;
                    if (!beforeRegion.AsSpan().SequenceEqual(File.ReadAllBytes(regionPath)) ||
                        !beforeManifest.AsSpan().SequenceEqual(File.ReadAllBytes(fixture.Path)) ||
                        !lockFile.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(folder, ".tileworld-save.lock"))) ||
                        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length != 3)
                    {
                        currentRegion = null;
                        failures.Add($"{subject}: {ex.GetType().Name} changed the saved files.");
                    }
                    continue;
                }

                try
                {
                    currentRegion = null;
                    TileWorldDocument reloaded = TileWorldFile.Load(folder);
                    if (!SameContent(expected, reloaded))
                        failures.Add($"{subject}: saved content changed.");
                    TileWorldSource source = TileWorldSource.Open(folder);
                    if (reloaded.Regions[Home].Markers.Any(marker => source.FindMarker(marker.Name)?.Coord != marker.Coord))
                        failures.Add($"{subject}: the saved marker index is incomplete.");
                }
                catch (Exception ex) when (ex is TileWorldException or ArgumentException or InvalidOperationException or NullReferenceException)
                {
                    failures.Add($"{subject}: saved world refused as {ex.GetType().Name}.");
                }
            }
        }

        output.WriteLine($"Loaded {loaded}, refused at load {refusedLoad}, refused at save {refusedSave}.");
        Assert.InRange(refusedSave, 3, loaded / 4);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static bool SameContent(TileWorldDocument before, TileWorldDocument after)
    {
        foreach (TileObject item in before.AllObjects())
            if (item.ArchetypeId is null) item.ArchetypeId = "";
        return before.Id == after.Id && (before.DisplayName ?? "") == after.DisplayName &&
            before.NextObjectId == after.NextObjectId && before.CatalogPaths.SequenceEqual(after.CatalogPaths) &&
            JsonSerializer.Serialize(before.Clearance) == JsonSerializer.Serialize(after.Clearance) &&
            TileWorldHash.OfWorld(before) == TileWorldHash.OfWorld(after);
    }

    private static byte[] Replace(byte[] source, int start, int end, string replacement)
    {
        byte[] value = Encoding.UTF8.GetBytes(replacement);
        var changed = new byte[source.Length - (end - start) + value.Length];
        source.AsSpan(0, start).CopyTo(changed);
        value.CopyTo(changed.AsSpan(start));
        source.AsSpan(end).CopyTo(changed.AsSpan(start + value.Length));
        return changed;
    }

    private static List<(int Start, int End, string Name)> Values(byte[] json)
    {
        var reader = new Utf8JsonReader(json);
        var fields = new List<(int, int, string)>();
        string? name = null;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                name = reader.GetString();
                continue;
            }
            if (reader.TokenType is JsonTokenType.EndArray or JsonTokenType.EndObject) continue;
            var value = reader;
            value.Skip();
            fields.Add(((int)reader.TokenStartIndex, (int)value.BytesConsumed, name ?? $"value at {reader.TokenStartIndex}"));
            name = null;
        }
        return fields;
    }
}
