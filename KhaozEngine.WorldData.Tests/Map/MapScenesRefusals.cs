using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesRefusals
{
    internal const string DirectoryName = "refusals";
    static readonly string[] WholeFaults = ["cut-off", "duplicate-member", "unknown-format"];
    static readonly MapPatchKey Patch = new("floor", -1, -1);

    internal static void Write(string directory)
    {
        string target = Path.Combine(directory, DirectoryName);
        Directory.CreateDirectory(target);
        string whole = File.ReadAllText(Path.Combine(directory, "river", MapScenesStorage.Monolithic));
        File.WriteAllText(Path.Combine(target, "cut-off.json"), whole[..whole.LastIndexOf('}')]);
        int first = whole.IndexOf('{');
        File.WriteAllText(Path.Combine(target, "duplicate-member.json"), whole.Insert(first + 1, "\"formatVersion\":9,"));
        JsonObject unknown = JsonNode.Parse(whole)!.AsObject();
        unknown["formatVersion"] = 99;
        File.WriteAllText(Path.Combine(target, "unknown-format.json"), unknown.ToJsonString());
        string tiled = Path.Combine(directory, "river", MapScenesStorage.Tiled);
        var entry = Target(tiled);
        byte[] payload = File.ReadAllBytes(MapSurfaceStorageLayout.PathOf(tiled, 'p', entry.PayloadSha256));
        payload[0] ^= 1;
        File.WriteAllBytes(Path.Combine(target, "wrong-hash.json"), payload);
    }

    internal static IEnumerable<MapScenesPart> Read(string directory)
    {
        string damaged = Path.Combine(directory, DirectoryName);
        foreach (string fault in WholeFaults)
        {
            string filename = fault + ".json";
            string json = File.ReadAllText(Path.Combine(damaged, filename));
            yield return Describe(fault, Capture(() => MapDocumentFile.LoadText(json, sourcePath: filename)), damaged);
        }

        string tiled = Path.Combine(directory, "river", MapScenesStorage.Tiled);
        var entry = Target(tiled);
        DirectoryInfo copy = Directory.CreateTempSubdirectory("map-scenes-refusals-");
        try
        {
            foreach (string file in MapScenesStorage.Files(tiled))
            {
                string destination = Path.Combine(copy.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(tiled, file), destination);
            }

            string path = MapSurfaceStorageLayout.PathOf(copy.FullName, 'p', entry.PayloadSha256);
            File.Copy(Path.Combine(damaged, "wrong-hash.json"), path, overwrite: true);
            yield return Describe("wrong-hash", Capture(ReadPatch), copy.FullName);
            File.Delete(path);
            yield return Describe("missing-payload", Capture(ReadPatch), copy.FullName);

            void ReadPatch() => MapStoredSurfaceSource.Open(copy.FullName).IdentityPatchDigest(entry, null);
        }
        finally { copy.Delete(recursive: true); }
    }

    static MapSurfaceIndexEntry Target(string tiled) =>
        MapStoredSurfaceSource.Open(tiled).EnumeratePinnedEntries(null).Single(entry => entry.Key == Patch);

    static MapDocumentException Capture(Action read)
    {
        try { read(); }
        catch (MapDocumentException error) when (error.Reason.HasValue) { return error; }
        throw new InvalidOperationException("The damaged file produced no structured refusal.");
    }

    static MapScenesPart Describe(string fault, MapDocumentException error, string root)
    {
        var identifiers = new List<string> { "reason=" + error.Reason };
        if (error.SourceName is { } source) identifiers.Add("source=" + Relative(root, source));
        if (error.Path is { } path) identifiers.Add("path=" + Relative(root, path));
        if (error.FieldPath is { } field) identifiers.Add("field=" + field);
        if (error.LineNumber is { } line) identifiers.Add(FormattableString.Invariant($"line={line}"));
        if (error.BytePositionInLine is { } position) identifiers.Add(FormattableString.Invariant($"byte-in-line={position}"));
        if (error.Patch is { } patch) identifiers.Add("patch=" + MapScenesProducts.PatchId(patch));
        if (error.PatchStatus is { } status) identifiers.Add("status=" + status);
        if (error.SubjectKind is { } subject) identifiers.Add("subject=" + subject);
        if (error.ExpectedHash is { } expected) identifiers.Add("expected=" + expected);
        if (error.ActualHash is { } actual) identifiers.Add("actual=" + actual);
        if (error.ExpectedByteCount is { } expectedBytes) identifiers.Add(FormattableString.Invariant($"expected-bytes={expectedBytes}"));
        if (error.ActualByteCount is { } actualBytes) identifiers.Add(FormattableString.Invariant($"actual-bytes={actualBytes}"));
        if (error.ActualVersion is { } version) identifiers.Add(FormattableString.Invariant($"version={version}"));
        if (error.SupportedVersions is { Count: > 0 } supported)
            identifiers.Add("supported=" + string.Join(',', supported.Select(v => FormattableString.Invariant($"{v}"))));
        return new("refusal", fault, string.Join('\t', identifiers));
    }

    static string Relative(string root, string path) =>
        (Path.IsPathRooted(path) ? Path.GetRelativePath(root, path) : path).Replace(Path.DirectorySeparatorChar, '/');
}
