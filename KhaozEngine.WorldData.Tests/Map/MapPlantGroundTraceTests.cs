using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPlantGroundTraceTests
{
    private const int Cases = 160;
    private static readonly string[] Themes = ["plain", "legacy", "paint", "layered", "limits", "spaces", "budget", "posed-legacy", "freeze-y", "freeze-halo", "freeze-bound", "posed-with-paint"];
    private const int Posed = 7;

    [Fact]
    public void SupportPointsOfAChunkMatchTheNativeSupport()
    {
        var scopes = new List<string> { "theme\tcase\tframe-x\tframe-z\tx0\tz0\tx1\tz1" };
        var rows = new List<string> { "theme\tcase\tstatus\tpoints\tsha256" };
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        string? dump = Environment.GetEnvironmentVariable("KE_MAP_PLANTS_DUMP");
        var details = new List<string>();
        var words = new MapGroundWords();
        var one = new MapGroundWords();
        var cellRows = new List<string> { MapPlantCellTrace.Header };
        for (int theme = 0; theme < Themes.Length; theme++)
        {
            var cellWork = new MapFoliageEvaluationWork { EveryCellForTests = !MapPlantCellTrace.Enabled };
            using var cells = cellWork.ObserveForTests();
            var group = new MapGroundGroup();
            long points = 0;
            bool posedPaint = theme == Themes.Length - 1;
            bool posed = theme == Posed || posedPaint;
            var freeze = theme > Posed && !posedPaint ? (MapPlantFreeze)(theme - Posed) : MapPlantFreeze.None;
            for (int index = freeze != 0 ? 1 : 0; index < (freeze != 0 ? 2 : posed ? 32 : Cases); index++)
            {
                var made = MapPlantGroundCase.Make(freeze == MapPlantFreeze.Shared ? MapPlantGroundTheme.Spaces : freeze != MapPlantFreeze.None ? MapPlantGroundTheme.Plain
                    : posedPaint ? MapPlantGroundTheme.Paint : posed ? MapPlantGroundTheme.Legacy : (MapPlantGroundTheme)theme, index, posed, freeze);
                var scope = made.View.Scope;
                scopes.Add(FormattableString.Invariant(
                    $"{Themes[theme]}\t{index}\t{scope.Frame.X}\t{scope.Frame.Z}\t{Bits(scope.LocalMin.X)}\t{Bits(scope.LocalMin.Y)}\t{Bits(scope.LocalMax.X)}\t{Bits(scope.LocalMax.Y)}"));
                var chunk = new MapFoliageChunkKey(0, 0);
                // The public entry checks the prepare scopes before it acquires the view.
                var prepared = made.Limits.MaxPrepareScopes < 1 ? null
                    : MapFoliageSupport.Prepare(made.View, made.Paint, made.Declared, made.Layer, chunk, made.Limits);
                var status = prepared?.Status ?? MapFoliageStatus.CapacityExceeded;
                words.Clear();
                words.Add((int)status);
                long asked = 0;
                if (status != MapFoliageStatus.Complete) group.Tally(100 + (int)status);
                else
                {
                    var clip = MapFoliageDistribution.Rectangle(made.Layer, chunk);
                    var range = MapFoliageLatticeRange.Of(clip.MinX, clip.MinZ, clip.MaxX, clip.MaxZ, made.Layer.Spacing);
                    var evaluator = MapPlantScanCase.Evaluator(made.Layer);
                    for (long z = range.MinZ; z <= range.MaxZ; z++)
                        for (long x = range.MinX; x <= range.MaxX; x++)
                        {
                            var c = evaluator.Candidate((int)x, (int)z);
                            if (!OnRaster(made.Layer, clip, c)) continue;
                            var answer = Sample(prepared!, c.WorldX, c.WorldZ);
                            group.Tally(answer.Status == MapFoliageStatus.Complete ? (int)answer.Reason : 100 + (int)answer.Status);
                            one.Clear();
                            one.Add(c.WorldX);
                            one.Add(c.WorldZ);
                            Write(one, answer);
                            one.Add(prepared!.Indoor(answer.OccupiedSpaceId) ? 1 : 0);
                            words.Add(one.Digest());
                            asked++;
                            if (dump is not null)
                                details.Add(FormattableString.Invariant(
                                    $"{Themes[theme]}\t{index}\t{Bits(c.WorldX)}\t{Bits(c.WorldZ)}\t{(int)answer.Status}\t{(int)answer.Reason}\t{answer.SupportOwnerId ?? "-"}\t{answer.Face?.Primitive ?? -1}\t{Bits(answer.Height)}\t{Bits(answer.Normal.X)}\t{Bits(answer.Density)}\t{answer.VisibleMaterial}"));
                        }
                }
                string digest = words.Digest();
                group.Add(digest);
                points += asked;
                rows.Add(FormattableString.Invariant($"{Themes[theme]}\t{index}\t{(int)status}\t{asked}\t{digest}"));
                cellWork.Neighbours.Clear();
            }
            cellRows.Add(MapPlantCellTrace.Row(Themes[theme], cellWork));
            groups.Add(group.Row(Themes[theme], points));
        }
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "ground.managed.tsv"), details);
        Fixture("plant-ground-scopes.tsv", scopes);
        Fixture("plant-ground-cases.tsv", rows);
        Fixture("plant-ground-groups.tsv", groups);
        if (MapPlantCellTrace.Enabled)
            MapPlantGroundTraceTests.Fixture("plant-cell-ground.tsv", cellRows);
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    internal static bool OnRaster(MapFoliageLayer layer, RectArea clip, in GroundCoverCandidate c)
    {
        if (c.WorldX < clip.MinX || c.WorldX >= clip.MaxX || c.WorldZ < clip.MinZ || c.WorldZ >= clip.MaxZ) return false;
        float u = MapFoliageSupport.RasterCoordinate(c.WorldX, layer.OriginX, layer.CellSize);
        float v = MapFoliageSupport.RasterCoordinate(c.WorldZ, layer.OriginZ, layer.CellSize);
        return !(u < 0 || v < 0 || u > layer.Width - 1 || v > layer.Depth - 1);
    }

    internal static MapFoliageSurfacePoint Sample(MapPreparedFoliageSupport prepared, float x, float z)
    {
        try { return prepared.Sample(x, z); }
        catch (MapFoliageRefusal refusal)
        { return new(refusal.Status, MapFoliageReason.Refused, null, null, null, 0, System.Numerics.Vector3.UnitY, 0, 0); }
    }

    internal static void Write(MapGroundWords words, MapFoliageSurfacePoint answer)
    {
        words.Add((int)answer.Status);
        words.Add((int)answer.Reason);
        Text(words, answer.SupportOwnerId ?? "-");
        words.Add(answer.Face is null ? 0 : 1);
        if (answer.Face is { } face)
        {
            Text(words, face.Patch!.Value.SurfaceId);
            words.Add(face.Patch.Value.SlotX);
            words.Add(face.Patch.Value.SlotZ);
            words.Add(face.Primitive);
            words.Add(face.ParentTriangle);
            words.Add(face.Child);
        }
        words.Add(answer.Height);
        words.Add(answer.Normal);
        words.Add(answer.Density);
        words.Add(answer.VisibleMaterial);
        Text(words, answer.OccupiedSpaceId ?? "-");
    }

    internal static void Text(MapGroundWords words, string value)
    {
        words.Add(System.Text.Encoding.UTF8.GetByteCount(value));
        words.Add(value);
    }

    internal static void Fixture(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_PLANTS_UPDATE");
        if (update is not null)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
