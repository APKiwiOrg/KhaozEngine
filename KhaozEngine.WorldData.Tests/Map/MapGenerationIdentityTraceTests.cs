using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapGenerationIdentityTraceTests
{
    const string Kinds = "dipt", Operations = "mbs";
    const int IndexEdits = 7;

    [Fact]
    public void WholeIdentitiesMatchNativeFixture()
    {
        string work = Directory.CreateTempSubdirectory("map-identity-").FullName;
        var rows = new StringBuilder();
        try
        {
            foreach (string map in new[] { "cave", "river", "rooms", "shore", "stacked" })
            {
                string folder = Path.Combine(work, map), source = MapPageTrace.Fixture("maps/" + map);
                var files = MapSurfaceSessionFolder.Snapshot(Path.Combine(source, "tiled"));
                MapDocument document = MapDocumentFile.Load(Path.Combine(source, "whole.json"));
                MapAssetClosure assets = MapScenesStorage.ReadAssets(source, document);
                Row(map + "-file", "-", () => MapAuthoredIdentityV2.Compute(document, assets, MapScenesBuilder.Options));
                MapSurfaceSessionFolder.Restore(folder, files);
                var known = new MapSurfaceSessionKnown(folder);
                for (int index = 0; index <= Kinds.Length * Operations.Length + IndexEdits + 1; index++)
                {
                    string damage = Damage(known, document, index);
                    if (MapSurfaceSessionFolder.Files(folder, damage == "-" ? 'm' : damage[1]).Length == 0) continue;
                    MapSurfaceSessionFolder.Damage(folder, damage == "-" ? "" : damage);
                    Row(map, damage, () => MapAuthoredIdentityV2.Compute(MapStoredSurfaceSource.Open(folder), assets, MapScenesBuilder.Options));
                    if (damage != "-") MapSurfaceSessionFolder.Restore(folder, files);
                }

                void Row(string name, string damage, Func<string> compute) =>
                    rows.Append(name).Append('\t').Append(damage).Append('\t').Append(assets.Hash).Append('\t').Append(Answer(compute)).Append('\n');
            }
        }
        finally { Directory.Delete(work, recursive: true); }
        string? output = Environment.GetEnvironmentVariable("KE_MAP_SESSION_OUTPUT");
        if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, "generation-identities.tsv"), rows.ToString());
        else Assert.Equal(File.ReadAllText(MapPageTrace.Fixture("generation-identities.tsv")).ReplaceLineEndings("\n"), rows.ToString());
    }

    // Nothing, then every operation on a file of every kind, then every edit of an index, then another digest of a surface.
    static string Damage(MapSurfaceSessionKnown known, MapDocument document, int index)
    {
        if (index == 0) return "-";
        var dice = new MapGroundRandom(0x6964656e74697479UL, index);
        int file = index - 1;
        if (file < Kinds.Length * Operations.Length)
            return FormattableString.Invariant($"{Operations[file % Operations.Length]}{Kinds[file / Operations.Length]}{dice.Below(50)}~{1 + dice.Below(5000)}");
        int edit = file - Kinds.Length * Operations.Length;
        if (edit < IndexEdits) return known.Edit(ref dice, dice.Below(known.Pages.Length), edit);
        string digest = document.Surfaces.Refs[^1].SemanticSha256;
        return "jm0~" + digest + "~" + (digest[0] == '0' ? '1' : '0') + digest[1..];
    }

    static string Answer(Func<string> compute)
    {
        try { return compute(); }
        catch (MapDocumentException ex)
        {
            string tile = ex.Tile is { } t ? FormattableString.Invariant($"{t.X},{t.Z}") : "-";
            return string.Join('|', MapPageTrace.Failure(ex), ex.PatchStatus is { } status ? ((int)status).ToString(CultureInfo.InvariantCulture) : "-",
                tile, ex.DigestKind ?? "-", ex.EntityId ?? "-");
        }
    }
}
