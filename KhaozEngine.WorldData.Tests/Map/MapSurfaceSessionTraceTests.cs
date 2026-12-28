using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSurfaceSessionTraceTests
{
    static readonly string[] Maps = ["dense", "cave", "river", "rooms", "shore", "stacked"];
    const int DenseCases = 90;
    const int IndexEdits = 7;
    const int DirectedCases = IndexEdits + 3;
    const int MapCases = 8;
    const int ScopeCases = 60;
    const int DocumentCases = 6;
    const int IncidenceCases = 48;

    [Fact]
    public void SessionAnswersMatchNativeFixtures()
    {
        string work = Directory.CreateTempSubdirectory("map-session-").FullName;
        try
        {
            string dense = Path.Combine(work, "made");
            MapTiledFile.Save(MapSurfaceSessionFolder.Dense(), dense, MapDocRegistry.CreateDefault(), null, new(2, 2));
            string lines = MapSurfaceSessionFolder.Lines(dense);
            Compare("session-folder.tsv", lines);

            var questions = new StringBuilder();
            var answers = new StringBuilder();
            var known = new Known[Maps.Length];
            for (int map = 0; map < Maps.Length; map++)
            {
                string folder = Path.Combine(work, Maps[map]);
                string files = map == 0 ? lines : MapSurfaceSessionFolder.Lines(MapPageTrace.Fixture("maps/" + Maps[map] + "/tiled"));
                MapSurfaceSessionFolder.Restore(folder, files);
                known[map] = new Known(folder);
                for (int index = 0; index < (map == 0 ? DenseCases : MapCases); index++)
                {
                    Question question = map == 0 && index < DirectedCases ? Question.Directed(known[map], index) : Question.Make(known[map], map, index);
                    questions.Append(question).Append('\n');
                    MapSurfaceSessionFolder.Damage(folder, question.Damages);
                    foreach (string row in Answer(MapStoredSurfaceSource.Open(folder), question)) answers.Append(map).Append('-').Append(index).Append('\t').Append(row).Append('\n');
                    if (question.Damages.Length != 0) MapSurfaceSessionFolder.Restore(folder, files);
                }
            }
            string document = MapSurfaceIncidenceCase.Text(MapSurfaceSessionFolder.Dense());
            Compare("session-document.json", document);
            for (int map = 0; map < Maps.Length; map++)
            {
                // The same maps as one file, where nothing can be missing.
                MapDocumentSurfaceSource source = MapDocumentSurfaceSource.Capture(map == 0 ? MapDocumentFile.LoadText(document)
                    : MapDocumentFile.Load(MapPageTrace.Fixture("maps/" + Maps[map] + "/whole.json")));
                int place = Maps.Length + map;
                for (int index = 0; index < (map == 0 ? DocumentCases * DocumentCases : DocumentCases); index++)
                {
                    Question question = Question.Make(known[map], place, index) with { Damages = "" };
                    questions.Append(question).Append('\n');
                    foreach (string row in Answer(source, question)) answers.Append(place).Append('-').Append(index).Append('\t').Append(row).Append('\n');
                }
            }
            Compare("session-questions.tsv", questions.ToString());
            Compare("session-answers.tsv", answers.ToString());
        }
        finally { Directory.Delete(work, recursive: true); }
    }

    [Fact]
    public void ScopeAnswersMatchNativeFixture()
    {
        var rows = new StringBuilder();
        for (int index = 0; index < ScopeCases; index++)
        {
            ScopeText scope = ScopeText.Damaged(index);
            string answer;
            try { answer = scope.Make().Digest; }
            catch (MapSurfaceScopeArgumentException ex)
            {
                answer = string.Join('|', "E", ((int)ex.Reason).ToString(CultureInfo.InvariantCulture), ex.FieldPath, Double(ex.ActualNumber),
                    Double(ex.MinimumNumber), Whole(ex.ActualInteger), Whole(ex.MinimumInteger), ex.EnumType?.Name ?? "-",
                    ex.ActualText is { } text ? Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text)) : "-");
            }
            rows.Append(scope).Append('\t').Append(answer).Append('\n');
        }
        Compare("session-scopes.tsv", rows.ToString());
        static string Double(double? value) => value is { } number ? BitConverter.DoubleToInt64Bits(number).ToString(CultureInfo.InvariantCulture) : "-";
        static string Whole(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";
    }

    [Fact]
    public void RecordsBesideAPatchMatchNativeFixture()
    {
        var rows = new StringBuilder();
        for (int index = 0; index < IncidenceCases; index++)
        {
            MapDocument document = MapSurfaceIncidenceCase.Make(index);
            rows.Append(MapSurfaceIncidenceCase.Text(document, backwards: index % 2 == 1)).Append('\t').Append(MapSurfaceIncidenceCase.Answer(document)).Append('\n');
        }
        Compare("session-incidence.tsv", rows.ToString());
    }

    static void Compare(string name, string text)
    {
        string? output = Environment.GetEnvironmentVariable("KE_MAP_SESSION_OUTPUT");
        if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, name), text);
        else Assert.Equal(File.ReadAllText(MapPageTrace.Fixture(name)).ReplaceLineEndings("\n"), text);
    }

    static IEnumerable<string> Answer(IMapSurfaceAcquisitionSource source, Question question)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            using IMapSurfaceAcquisitionSession session = source.OpenAcquisition(question.Scope.Make());
            yield return "find" + pass + "|" + Exact(() => Found(session.FindPatches()));
            foreach (MapPatchKey key in pass == 0 ? question.Reads : [])
            {
                yield return "read|" + Exact(() =>
                {
                    MapPatchRead read = session.ReadPatch(key);
                    string incidents = session.TryGetIncidentRecords(key, out var records)
                        ? string.Join(' ', records!.Select(r => r.Id + "@" + Key(r.Anchor))) : "-";
                    return Patch(read) + "|" + read.PagesRead + "|" + incidents;
                });
            }
            yield return "end|" + session.PagesRead + "|" + string.Join(' ', session.ReservedPatchKeys.Select(Key));
        }
    }

    static string Exact(Func<string> ask)
    {
        try { return ask(); }
        catch (MapSurfaceCapacityException ex) { return FormattableString.Invariant($"limit|{ex.Capacity!.LimitName}|{ex.Capacity.Requested}|{ex.Capacity.Allowance}"); }
        catch (MapExactOverflowException) { return "overflow"; }
    }

    static string Found(MapPatchFindResult found) => string.Join('|', (int)found.Status, found.PagesRead,
        found.Capacity is { } limit ? FormattableString.Invariant($"{limit.LimitName},{limit.Requested},{limit.Allowance}") : "-",
        string.Join(' ', found.Patches.Select(Patch)),
        string.Join(' ', found.KnownEmpty.Select(r => FormattableString.Invariant($"{r.SurfaceId}:{r.Slots.MinX},{r.Slots.MinZ},{r.Slots.MaxXExclusive},{r.Slots.MaxZExclusive}"))),
        string.Join(' ', found.Unavailable.Select(Patch)));

    static string Patch(MapPatchRead read) => FormattableString.Invariant($"{Key(read.Key)}={(int)read.Status}") +
        (read.SemanticSha256 is { } hash ? "/" + hash[..12] : "") + (read.Patch is { } patch ? "/" + MapSurfaceSemantics.PatchDigest(patch)[..12] : "") +
        (read.Cause is MapDocumentException cause ? "/" + MapPageTrace.Failure(cause) : read.Cause is null ? "" : "/E");

    static string Key(MapPatchKey key) => FormattableString.Invariant($"{key.SurfaceId},{key.SlotX},{key.SlotZ}");

    /// <summary>One request as text, so that both sides build the same one.</summary>
    internal sealed record ScopeText(int[] Frame, float[] Corners, float? MinY, float? MaxY, int[] Roles, string[]? Spaces, int[] Limits, int[]? Refinement)
    {
        internal MapSurfaceScope Make() => new(new((short)Frame[0], (short)Frame[1]), new(Corners[0], Corners[1]), new(Corners[2], Corners[3]),
            MinY, MaxY, Roles.Select(r => (MapSurfaceRole)r).ToArray(), Spaces,
            new(Limits[0], Limits[1], Limits[2], Limits[3], Limits[4], Limits[5])
            {
                Refinement = Refinement is { } r ? new(r[0], r[1], r[2], r[3], r[4], r[5]) : null,
            });

        internal static ScopeText Random(ref MapGroundRandom dice, string[] spaces, Vector2 near)
        {
            int[] frame = [dice.Below(5) - 2, dice.Below(5) - 2];
            int size = dice.Below(4) switch { 0 => 0, 1 => 40, 2 => 260, _ => 900 };
            Vector2 middle = near - new Vector2(frame[0], frame[1]) * WorldFrame.Grid;
            float[] corners = [middle.X - dice.Below(size + 1) / 2f, middle.Y - dice.Below(size + 1) / 2f,
                middle.X + dice.Below(size + 1) / 2f, middle.Y + dice.Below(size + 1) / 2f];
            if (dice.Chance(12)) corners[dice.Below(2)] = -float.MaxValue;
            if (dice.Chance(12)) corners[2 + dice.Below(2)] = dice.Chance(2) ? 1e17f : 3e14f;
            int[] roles = dice.Below(8) switch { 0 => [0], 1 => [1, 1], 2 => [], _ => [2, 0, 1] };
            string[]? wanted = dice.Below(3) != 0 ? null : dice.Chance(5) ? [] : [.. spaces.Where((_, i) => i % 2 == 0), "nowhere", "hall"];
            int[] limits = [dice.Chance(4) ? dice.Below(6) : 256, 4096, 64, dice.Chance(3) ? dice.Below(14) : 32, 64, 8];
            return new(frame, corners, dice.Chance(3) ? dice.Below(8) - 1.5f : null, dice.Chance(3) ? 6.5f + dice.Below(6) : null, roles, wanted, limits,
                dice.Chance(3) ? [1, 2, 3, 4, 5, dice.Below(99)] : null);
        }

        internal static ScopeText Damaged(int index)
        {
            var dice = new MapGroundRandom(0x73636f7065UL, index);
            ScopeText scope = Random(ref dice, ["b", "a", "b", "\ud83d\ude00", "\uff5e"], default);
            for (int left = index % 4; left > 0; left--)
            {
                int at = dice.Below(14);
                if (at < 4) scope.Corners[at] = dice.Below(3) switch { 0 => float.NaN, 1 => float.PositiveInfinity, _ => at < 2 ? 5000 : -5000 };
                else if (at == 4) scope = scope with { MinY = dice.Chance(2) ? float.NaN : 900 };
                else if (at == 5) scope = scope with { MaxY = dice.Chance(2) ? float.NegativeInfinity : -900 };
                else if (at == 6) scope = scope with { Roles = [0, 3 + dice.Below(9), 77] };
                else if (at == 7) scope = scope with { Spaces = ["a", dice.Chance(2) ? "" : " \u00a0"] };
                else if (at < 12) scope.Limits[dice.Below(6)] = -1 - dice.Below(3);
                else if (scope.Refinement is { } reads) reads[dice.Below(6)] = -4;
            }
            return scope;
        }

        static string Bits(float? value) => value is { } number ? BitConverter.SingleToInt32Bits(number).ToString(CultureInfo.InvariantCulture) : "-";

        public override string ToString() => string.Join('\t', string.Join(',', Frame), string.Join(',', Corners.Select(c => Bits(c))), Bits(MinY), Bits(MaxY),
            string.Join(',', Roles), Spaces is null ? "-" : string.Join(',', Spaces.Select(s => "x" + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(s)))),
            string.Join(',', Limits), Refinement is null ? "-" : string.Join(',', Refinement));
    }

    /// <summary>What the questions of a map can name.</summary>
    sealed class Known
    {
        internal readonly Dictionary<char, int> Files;
        internal readonly string[] Pages, Spaces;
        internal readonly (MapSurfaceIndexEntry Entry, MapExactRect World)[] Entries;

        internal Known(string folder)
        {
            Files = "dip".ToDictionary(kind => kind, kind => MapSurfaceSessionFolder.Files(folder, kind).Length);
            Pages = MapSurfaceSessionFolder.Files(folder, 'i').Select(File.ReadAllText).ToArray();
            MapStoredSurfaceSource source = MapStoredSurfaceSource.Open(folder);
            using IMapSurfaceAcquisitionSession all = source.OpenAcquisition(new(default, new(-5000, -5000), new(5000, 5000), null, null,
                [MapSurfaceRole.SupportFloor, MapSurfaceRole.Ceiling, MapSurfaceRole.PaintOverride], null, new(1000, MaxPageReads: 1000)));
            Assert.Equal(MapFindStatus.Complete, all.FindPatches().Status);
            Entries = source.Index.Entries.Select(e => (e, MapSurfaceRanges.World(e.Cells, source.Surfaces.Single(s => s.Id == e.Key.SurfaceId).Frame))).ToArray();
            Spaces = Entries.SelectMany(e => e.Entry.SpaceIds).Distinct().Order(StringComparer.Ordinal).ToArray();
        }
    }

    sealed record Question(int Map, int Index, ScopeText Scope, MapPatchKey[] Reads, string Damages)
    {
        /// <summary>The whole map with one field of the index changed, then with a height bound exactly on a patch.</summary>
        internal static Question Directed(Known known, int index)
        {
            var dice = new MapGroundRandom(0x6469726563746564UL, index);
            var all = new ScopeText([0, 0], [-2000, -2000, 2000, 2000], null, null, [0, 1, 2], null, [256, 4096, 64, 1000, 64, 8], null);
            if (index < IndexEdits) return new(0, index, all, [], Edit(ref dice, known, dice.Below(known.Pages.Length), index));
            MapSurfaceIndexEntry[] roofs = known.Entries.Select(e => e.Entry).Where(e => e.Key.SurfaceId == "roof").OrderBy(e => e.MinHeightUnits).ToArray();
            MapSurfaceIndexEntry middle = roofs[roofs.Length / 2];
            float low = middle.MinHeightUnits / 64f, high = middle.MaxHeightUnits / 64f;
            return new(0, index, (index - IndexEdits) switch
            {
                0 => all with { MaxY = low },
                1 => all with { MinY = high },
                _ => all with { MaxY = MathF.BitDecrement(low) },
            }, [], "");
        }

        internal static Question Make(Known known, int map, int index)
        {
            var dice = new MapGroundRandom(0x7175657374UL + (ulong)map, index);
            var entries = known.Entries;
            var reads = new List<MapPatchKey>();
            for (int i = dice.Below(4); i > 0; i--)
            {
                MapPatchKey key = entries[dice.Below(entries.Length)].Entry.Key;
                reads.Add(dice.Below(6) switch
                {
                    0 => key with { SlotX = key.SlotX + dice.Below(5) - 2 },
                    1 => key with { SurfaceId = "unknown" },
                    2 when dice.Chance(3) => key with { SlotZ = long.MaxValue },
                    _ => key,
                });
            }
            // Rewriting a page needs its first text, so it comes before every other damage.
            string damages = index % 3 == 0 ? "" : string.Join(' ', new[] { Damage(ref dice, known), Damage(ref dice, known) }
                .Take(1 + index % 2).OrderBy(d => d[0] == 'e' ? 0 : 1).Where((d, i) => i == 0 || d[0] != 'e'));
            MapExactRect near = entries[dice.Below(entries.Length)].World;
            return new(map, index, ScopeText.Random(ref dice, known.Spaces, new(near.MinX.ToSingle(), near.MinZ.ToSingle())), [.. reads], damages);
        }

        static string Damage(ref MapGroundRandom dice, Known known)
        {
            char kind = "pppiid"[dice.Below(6)];
            int count = known.Files[kind];
            int file = dice.Below(count);
            switch (dice.Below(8))
            {
                case 0: return FormattableString.Invariant($"m{kind}{file}");
                case 1: return FormattableString.Invariant($"b{kind}{file}~{dice.Below(5000)}");
                case 2: return FormattableString.Invariant($"t{kind}{file}~{dice.Below(3) * 20}");
                case 3: return FormattableString.Invariant($"s{kind}{file}~{dice.Below(count)}");
            }
            return Edit(ref dice, known, dice.Below(known.Pages.Length), dice.Below(IndexEdits));
        }

        static string Edit(ref MapGroundRandom dice, Known known, int page, int wrong)
        {
            MapSurfaceIndexEntry entry = known.Entries.First(e => known.Pages[page].Contains(e.Entry.PayloadSha256, StringComparison.Ordinal)).Entry;
            string hash = wrong == 0 ? entry.SemanticSha256 : entry.PayloadSha256;
            (string before, string after) = wrong switch
            {
                0 => (hash, (hash[0] == '0' ? '1' : '0') + hash[1..]),
                1 => (hash, known.Entries[dice.Below(known.Entries.Length)].Entry.PayloadSha256),
                2 => (FormattableString.Invariant($"\"minHeightUnits\":{entry.MinHeightUnits}"), FormattableString.Invariant($"\"minHeightUnits\":{entry.MinHeightUnits - 1}")),
                3 => (FormattableString.Invariant($"\"maxHeightUnits\":{entry.MaxHeightUnits}"), FormattableString.Invariant($"\"maxHeightUnits\":{entry.MaxHeightUnits + 1}")),
                4 => ("\"recordIds\":[", entry.RecordIds.Count == 0 ? "\"recordIds\":[\"!\"" : "\"recordIds\":[\"!\","),
                5 => ("\"dependencies\":[]", "\"dependencies\":[{\"surfaceId\":\"" + entry.Key.SurfaceId + "\",\"slotX\":\"77\",\"slotZ\":\"77\"}]"),
                _ => (FormattableString.Invariant($"\"cells\":{{\"minX\":{entry.Cells.MinX},"), FormattableString.Invariant($"\"cells\":{{\"minX\":{entry.Cells.MinX - (MapSurfaceRanges.Floor(entry.Cells.MinX, 64) * 64 == entry.Cells.MinX ? 0 : 1)},")),
            };
            return FormattableString.Invariant($"ei{page}~{before}~{after}");
        }

        public override string ToString() => string.Join('\t', Map < Maps.Length ? Maps[Map] : Maps[Map - Maps.Length] + "-file", Scope, Reads.Length == 0 ? "-" : string.Join(' ', Reads.Select(Key)), Damages.Length == 0 ? "-" : Damages);
    }
}
