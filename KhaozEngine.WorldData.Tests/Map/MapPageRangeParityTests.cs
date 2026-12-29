using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Interop;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPageRangeParityTests
{
    [NativeTheory]
    [InlineData("directory")]
    [InlineData("index")]
    public void ReusedPageMustBelongToTheRequestedRange(string kind)
    {
        string source = MapPageTrace.Fixture("maps/shore");
        string folder = Directory.CreateTempSubdirectory("map-page-place-").FullName;
        try
        {
            MapSurfaceSessionFolder.Restore(folder, MapSurfaceSessionFolder.Snapshot(Path.Combine(source, "tiled")));
            var index = MapStoredSurfaceSource.Open(folder).Index;
            var first = index.Directory[0];
            var second = index.Directory.First(d => d.SurfaceId == first.SurfaceId && d.Covers != first.Covers);
            var expectedRange = kind == "index" ? ReadIndex(second).Covers : second.Covers;
            string reused = first.Sha256;
            string replacement = reused;
            if (kind == "index")
            {
                var original = ReadIndex(first);
                var originalAtOtherRange = ReadIndex(second);
                reused = original.Sha256;
                byte[] encoded = MapSurfacePages.EncodeDirectory(second.SurfaceId, second.Covers,
                    [originalAtOtherRange with { Sha256 = reused }]);
                replacement = MapSurfaceStorageLayout.Digest(encoded);
                string pagePath = MapSurfaceStorageLayout.PathOf(folder, 'd', replacement);
                Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
                File.WriteAllBytes(pagePath, encoded);
            }

            string manifestPath = Path.Combine(folder, "map.json");
            JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
            var references = manifest["surfaceStorage"]!.AsArray();
            foreach (JsonNode? candidate in references.ToArray())
                if ((string?)candidate!["sha256"] != first.Sha256 && (string?)candidate["sha256"] != second.Sha256)
                    references.Remove(candidate);
            var directory = references.Single(page => (string?)page!["sha256"] == second.Sha256);
            directory!["sha256"] = replacement;
            File.WriteAllText(manifestPath, manifest.ToJsonString());

            var managed = MapStoredSurfaceSource.Open(folder);
            var managedError = Assert.Throws<MapDocumentException>(() => managed.EnumeratePinnedEntries(null).ToArray());
            var assets = MapScenesStorage.ReadAssets(source, MapDocumentFile.Load(Path.Combine(source, "whole.json")));
            using var reader = MapReader.OpenFolder(folder);
            using var lease = reader.Lease();
            var nativeError = Assert.Throws<MapDocumentException>(() => lease.Identity(assets.Hash, MapScenesBuilder.Options));
            Assert.Equal(MapDocumentRefusal.PinnedContentUnavailable, managedError.Reason);
            Assert.Equal(MapPatchStatus.Corrupt, managedError.PatchStatus);
            Assert.Equal(kind, managedError.SubjectKind);
            Assert.Equal(reused, managedError.ExpectedHash);
            Assert.Equal(MapRefusalRow.Of(managedError), MapRefusalRow.Of(nativeError));

            foreach (var entry in managed.Index.Entries)
            {
                var read = managed.Payload(entry);
                Assert.Equal(MapPatchStatus.Present, read.Status);
                managed.Index.Loaded(read.Patch!);
            }
            Assert.Equal(MapPatchStatus.Unloaded, managed.Index.StatusOf(
                new(second.SurfaceId, expectedRange.MinX, expectedRange.MinZ)));
            Assert.Single(managed.Index.ReadIndexPages);
            Assert.Equal(kind == "index" ? 1 : 0, managed.Index.UnreadIndexPages);
            Assert.True(managed.Index.IsPartial);

            MapIndexPageRef ReadIndex(MapDirectoryPageRef page) => Assert.Single(MapSurfacePages.DecodeDirectory(
                File.ReadAllBytes(MapSurfaceStorageLayout.PathOf(folder, 'd', page.Sha256)), page));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
