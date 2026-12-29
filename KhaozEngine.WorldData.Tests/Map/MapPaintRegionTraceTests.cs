using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPaintRegionTraceTests
{
    sealed record PaintCase(string Name, MapSurfaceSet Set, string Target,
        IReadOnlyDictionary<string, MapEffectiveTransform>? Poses = null);
    static readonly MapRefinementLimits Default = new();
    static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Painted_regions_and_first_refusals_match_the_native_compiler()
    {
        var text = new StringBuilder();
        var hole = Scene("hole", 0);
        var single = Scene("single", 8);
        Write(text, single, Default);
        Write(text, single with { Name = "roles-exclude-paint", Target = "missing" }, Default,
            scoped: Restricted(single, stop: false));
        Write(text, single with { Name = "status-before-roles", Target = "missing" }, Default,
            scoped: Restricted(single, stop: true));
        Write(text, hole, Default);
        Write(text, Scene("turned", 1), Default);
        Write(text, Scene("posed-target", 2), Default);
        Write(text, Scene("touch", 3), Default);
        Write(text, Scene("hidden-conflict", 4), Default);
        Write(text, Scene("same-material", 5), Default);
        Write(text, Scene("priority", 6), Default);
        Write(text, Scene("wide-lattice", 7), Default);
        Write(text, Scene("materials-at-junction", 9), Default);
        Write(text, Scene("target-copy-budget", 11), Default, "seeds");
        Write(text, Scene("scaled-quarter-turn", 10), Default);
        Write(text, Scene("missing-target", 0) with { Target = "missing" }, Default);
        Write(text, Scene("paint-target", 0) with { Target = "a" }, Default);
        Write(text, Scene("posed-budget", 2), Default with { MaxContextPatches = 1 });
        Write(text, hole with { Name = "both-patch-pair" }, Default with { MaxContextPatches = 0, MaxPairChecks = 0 });
        Write(text, hole with { Name = "both-pair-vertices" }, Default with { MaxPairChecks = 0, MaxRefinementVertices = 0 });
        var discarded = PairDiscard();
        var pairDemand = LastRequired(discarded, n => Default with { MaxPairChecks = n });
        Write(text, discarded with { Name = "discarded-pair-exact" }, Default with { MaxPairChecks = pairDemand });
        Write(text, discarded with { Name = "discarded-pair-excess" }, Default with { MaxPairChecks = pairDemand - 1 });
        foreach (var (name, set) in Limits())
        {
            var bound = LastRequired(hole, set);
            Write(text, hole with { Name = name + "-exact" }, set(bound));
            Write(text, hole with { Name = name + "-excess" }, set(bound - 1));
        }
        foreach (var directory in Directory.GetDirectories(Path.Combine(Fixtures, "maps"))
            .Where(path => File.Exists(Path.Combine(path, "whole.json"))).Order(StringComparer.Ordinal))
            Write(text, SceneFromMap(directory), Default);
        for (int seed = 1; seed <= 12; ++seed)
        {
            var scene = Scene("seed-" + seed.ToString(CultureInfo.InvariantCulture), seed % 8, seed);
            Write(text, scene, Default, "seeds");
            var random = new Dice((uint)seed);
            var budget = Default with { MaxPairChecks = 1 + random.Below(180), MaxRefinementVertices = 6 + random.Below(80) };
            Write(text, scene with { Name = scene.Name + "-limits" }, budget, "seeds");
        }
        const string file = "paint-regions.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_PAINT_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), text.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixtures, file)).ReplaceLineEndings("\n"), text.ToString());
    }

    [Fact]
    public void Prepared_paint_bytes_match_native_peaks_and_first_refusals()
    {
        var text = new StringBuilder();
        foreach (var row in new[] { Scene("single", 8), Scene("scaled-quarter-turn", 10), Scene("priority", 6) })
        {
            var view = View(row);
            var admission = new MapSceneAdmission(new());
            using (admission.Enter())
            {
                var result = MapPartialPaintCompiler.Compile(view, row.Target);
                text.AppendLine(FormattableString.Invariant(
                    $"P\t{row.Name}\t{admission.PeakBytes}\t{admission.RetainedBytes}"));
                result.PreparationOwnership?.Dispose();
            }
            foreach (long limit in new[] { 0L, admission.PeakBytes - 1 })
            {
                using var capped = new MapSceneAdmission(new(MaxPreparedBytes: limit)).Enter();
                var error = Assert.Throws<MapSceneCapacityException>(() => MapPartialPaintCompiler.Compile(view, row.Target));
                text.AppendLine(FormattableString.Invariant(
                    $"E\t{row.Name}\t{error.Capacity.LimitName}\t{error.Capacity.Requested}\t{error.Capacity.Allowance}"));
            }
        }
        const string file = "paint-prepared-bytes.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_PAINT_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), text.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixtures, file)).ReplaceLineEndings("\n"), text.ToString());
    }

    static IEnumerable<(string Name, Func<int, MapRefinementLimits> Set)> Limits()
    {
        yield return ("context-patches", n => Default with { MaxContextPatches = n });
        yield return ("context-faces", n => Default with { MaxContextFaces = n });
        yield return ("source-faces", n => Default with { MaxSourceFacesPerBound = n });
        yield return ("pairs", n => Default with { MaxPairChecks = n });
        yield return ("regions", n => Default with { MaxRefinementFaces = n });
        yield return ("vertices", n => Default with { MaxRefinementVertices = n });
    }

    static int LastRequired(PaintCase row, Func<int, MapRefinementLimits> set)
    {
        var view = View(row);
        int low = 0, high = 1024;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            try { _ = MapPartialPaintCompiler.Compile(view, row.Target, set(mid)); high = mid; }
            catch (MapDocumentException error) when (error.Reason == MapDocumentRefusal.WorkCapacityExceeded)
            { low = mid + 1; }
        }
        return low;
    }

    static PaintCase Scene(string name, int flavor, int seed = 0)
    {
        var set = new MapSurfaceSet();
        var random = new Dice((uint)(37 + seed));
        bool large = flavor == 7;
        long slot = large ? 15_000 : 0;
        var frame = new MapLatticeFrame(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
        foreach (var (id, target, priority) in new[] { ("target", (string?)null, 0), ("a", "target", 2) })
            set.Refs.Add(Surface(id, frame, target, priority));
        int edge = flavor == 11 ? 16 : flavor == 8 ? 1 : 4;
        Patch(set, "target", slot, flavor == 3 ? 3 : 0, edge, edge, 1, random, false);
        int paint = flavor is 8 or 11 ? 1 : 3;
        if (flavor == 11)
            set.Refs[1] = set.Refs[1] with { Frame = frame with { CellUnitMetres = new(edge, 1) } };
        Patch(set, "a", slot, 0, paint, paint, 5, random, flavor is 0 or 1 or 2);
        if (flavor is >= 4 and <= 6)
        {
            set.Refs.Add(Surface("b", frame, "target", flavor == 6 ? 1 : 2));
            Patch(set, "b", slot, 1, 3, 2, flavor == 5 ? (ushort)5 : (ushort)7, random, false);
        }
        if (flavor == 4)
        {
            set.Refs.Add(Surface("shield", frame, "target", 30));
            Patch(set, "shield", slot, 0, 4, 4, 9, random, false);
        }
        Dictionary<string, MapEffectiveTransform>? poses = null;
        if (flavor == 9)
        {
            var patch = set.Patches[new("a", 0, 0)];
            for (int z = 0; z < patch.Depth; z++)
                for (int x = 1; x < patch.Width; x++)
                    patch.Cells[z * patch.Width + x] = patch.Cells[z * patch.Width + x] with { Underlay = (ushort)(z == 0 ? 6 : 7) };
            poses = new(StringComparer.Ordinal) { ["Surface:a"] = new(.25, 0, .25, 0, .75) };
        }
        if (flavor == 10)
        {
            poses = new(StringComparer.Ordinal) { ["Surface:a"] = new(0, 0, 0, 0, 1),
                ["Surface:target"] = new(0, 0.125, 2, Math.PI / 2, 0.5) };
        }
        if (flavor is 1 or 2)
        {
            poses = new(StringComparer.Ordinal)
            {
                ["Surface:a"] = new(0.25, 0, 0.125, 0.25, 0.875),
            };
            if (flavor == 2)
            {
                poses.Add("Surface:target", new(-0.125, 0.125, 0.25, -0.125, 1.25));
                Patch(set, "target", 1, 0, 2, 2, 1, random, false);
            }
        }
        return new(name, set, "target", poses);
    }

    static PaintCase PairDiscard()
    {
        var scene = Scene("discarded-pair", 8);
        var set = scene.Set;
        var frame = set.Refs[1].Frame with { CellUnitMetres = new(1, 8) };
        set.Refs[1] = set.Refs[1] with { Frame = frame };
        set.Patches.Remove(new("a", 0, 0));
        var random = new Dice(67);
        Patch(set, "a", 0, 4, 1, 1, 5, random, false);
        set.Refs.Add(Surface("b", frame, scene.Target, 2));
        Patch(set, "b", 0, 5, 1, 1, 7, random, false);
        return scene;
    }

    static PaintCase SceneFromMap(string directory)
    {
        var map = MapDocumentFile.Load(Path.Combine(directory, "whole.json"));
        var target = map.Surfaces.Refs.First(surface => surface.Role == MapSurfaceRole.SupportFloor &&
            map.Surfaces.Patches.Keys.Any(key => key.SurfaceId == surface.Id));
        var set = new MapSurfaceSet();
        set.Refs.Add(target);
        const string overlay = "trace-overlay";
        set.Refs.Add(Surface(overlay, target.Frame, target.Id, 1));
        foreach (var patch in map.Surfaces.Patches.Values.Where(p => p.Key.SurfaceId == target.Id).Take(1))
        {
            set.Patches.Add(patch.Key, patch);
            var paint = patch.Clone();
            paint.Key = paint.Key with { SurfaceId = overlay };
            paint.Records.Clear();
            paint.CornerDependencies.Clear();
            paint.Cells = paint.Cells.Select(cell => cell with { Underlay = 11, Overlay = 0 }).ToArray();
            set.Patches.Add(paint.Key, paint);
        }
        return new(Path.GetFileName(directory), set, target.Id);
    }

    static MapSurfaceRef Surface(string id, MapLatticeFrame frame, string? target, int priority) =>
        new(id, frame, target is null ? MapSurfaceRole.SupportFloor : MapSurfaceRole.PaintOverride,
            MapPresencePolicy.Native, target, null, "") { PaintPriority = priority };

    static void Patch(MapSurfaceSet set, string id, long slot, int x, int width, int depth, ushort material,
        Dice random, bool hole)
    {
        var key = new MapPatchKey(id, slot, 0);
        int count = width * depth;
        var presence = new ulong[(count + 63) / 64];
        Array.Fill(presence, ulong.MaxValue);
        int trailing = count % 64;
        if (trailing != 0) presence[^1] = (1UL << trailing) - 1;
        var patch = new MapSurfacePatch
        {
            Key = key, CellMinX = x, Width = width, Depth = depth,
            Heights = Enumerable.Range(0, (width + 1) * (depth + 1)).Select(i => id == "target" ? random.Below(8) : 0).ToArray(),
            Cells = Enumerable.Repeat(new MapSurfaceCell(material, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.Auto),
                count).ToArray(),
            Presence = presence,
        };
        if (hole) patch.SetPresent(1, 1, false);
        set.Patches.Add(key, patch);
    }

    static MapScopedSurfaces View(PaintCase row) => row.Poses is { } poses
        ? MapScopedSurfaces.CompleteEffective(new(row.Set, poses, "paint-trace"))
        : MapScopedSurfaces.CompleteView(row.Set);

    static MapScopedSurfaces Restricted(PaintCase row, bool stop)
    {
        var doc = new MapDocument();
        doc.Surfaces.Refs.AddRange(row.Set.Refs);
        foreach (var (key, patch) in row.Set.Patches)
            doc.Surfaces.Patches.Add(key, patch);
        var scope = ScopeFixtures.Whole(doc);
        var view = scope with
        {
            Roles = [MapSurfaceRole.SupportFloor],
            Limits = stop ? scope.Limits with { MaxCandidatePatches = 0 } : scope.Limits,
        };
        return ScopeFixtures.Acquire(MapDocumentSurfaceSource.Capture(doc), view);
    }

    static void Write(StringBuilder text, PaintCase row, MapRefinementLimits budget, string group = "directed",
        MapScopedSurfaces? scoped = null)
    {
        Line(text, "C", group, row.Name, row.Target, row.Poses is null ? 0 : 1,
            budget.MaxSourceFacesPerBound, budget.MaxPairChecks, budget.MaxRefinementFaces,
            budget.MaxRefinementVertices, budget.MaxContextPatches, budget.MaxContextFaces,
            (byte)(scoped?.Status ?? MapAcquireStatus.Complete), scoped is null ? 1 : 0);
        if (scoped?.Capacity is { } carried)
            Line(text, "A", carried.LimitName, carried.Requested, carried.Allowance);
        foreach (var surface in row.Set.Refs)
        {
            var frame = surface.Frame;
            Line(text, "S", surface.Id, (byte)surface.Role, (byte)surface.PresencePolicy, surface.PaintPriority,
                surface.PaintTargetSurfaceId, frame.CellUnitMetres.Numerator, frame.CellUnitMetres.Denominator,
                frame.HeightUnitMetres.Numerator, frame.HeightUnitMetres.Denominator, (byte)frame.RowDirection);
            if (row.Poses is not null && row.Poses.TryGetValue("Surface:" + surface.Id, out var pose))
                Line(text, "T", surface.Id, Bits(pose.X), Bits(pose.Y), Bits(pose.Z), Bits(pose.YawRadians), Bits(pose.Scale));
        }
        foreach (var (key, patch) in row.Set.Patches.OrderBy(p => p.Key))
            Line(text, "P", key.SurfaceId, key.SlotX, key.SlotZ, Encoding.UTF8.GetString(MapSurfacePatchCodec.Encode(patch)));
        try
        {
            var value = MapPartialPaintCompiler.Compile(scoped ?? View(row), row.Target, budget);
            Line(text, "D", value.Digest);
            foreach (var region in value.Regions)
            {
                var face = region.Face;
                Line(text, "R", face.OwnerId, face.Patch?.SurfaceId, face.Patch?.SlotX, face.Patch?.SlotZ,
                    face.Primitive, face.ParentTriangle, face.Child, (byte)face.Side, region.PaintId, region.Priority,
                    region.Material.Underlay, region.Material.Overlay, region.Material.OverlayCovers ? 1 : 0,
                    region.Material.Feather ? 1 : 0, string.Join(' ', region.Polygon.Select(Point)));
            }
        }
        catch (MapDocumentException error)
        {
            Line(text, "E", (int)error.Reason!.Value, error.SurfaceId, error.OtherSurfaceId, error.FieldPath, error.Budget,
                error.ActualCount, error.Limit, error.ActualInteger,
                error.AcquireStatus is { } status ? (byte)status : null, error.Operation);
            if (error.InnerException is MapSceneCapacityException cause &&
                (error.Reason != MapDocumentRefusal.WorkCapacityExceeded || error.ActualCount is null))
                Line(text, "U", cause.LimitName, cause.Requested, cause.Allowance);
        }
        Line(text, "X");
    }

    static string Bits(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);
    static string Point(MapExactPoint p) => FormattableString.Invariant(
        $"{p.X.Numerator}/{p.X.Denominator},{p.Y.Numerator}/{p.Y.Denominator},{p.Z.Numerator}/{p.Z.Denominator}");
    static void Line(StringBuilder text, params object?[] values) =>
        text.AppendJoin('\t', values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } cell ? cell : "-"))
            .Append('\n');
}
