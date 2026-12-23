using System;
using System.Collections.Generic;
using System.Numerics;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GeometryOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.LatticeOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Everything that the frozen TileWorldClearance.Check does with its meshes, and the List.Sort that orders its sides.</summary>
internal static class ClearanceRulesOracle
{
    internal const uint First = 22400;
    internal const int CheckOperation = 8, SortOperation = 9, ReportOperation = 10;
    internal const int Loaded = 0, Blank = 1, Missing = 2, NullSuccess = 3, ArgumentFailure = 4, RefusedGeometry = 5, TooManyCells = 6;
    internal const int RuleKind = 1, MeshKind = 2, OverlapKind = 3;
    private const float BucketMetres = 16f;
    private const long MaxBucketSpan = 1024;
    private const double MaxIndex = 1L << 40;

    /// <summary>What the source gives for one reference. Only a loaded one has geometry, which nothing has checked yet.</summary>
    internal readonly record struct Source(string Reference, int Outcome, Vector3[] Points, int[] Indices);

    /// <summary>The plan holds the ids, meshes and tags of the archetypes and objects of the world. A report adds the rows of ClearanceOracle.</summary>
    internal readonly record struct Scene(PlacementOracle.Scene World, PlanOracle.Scene Plan, float CellSize, string[] Names,
        float[] Tolerances, Source[] Sources, bool Report);

    private readonly record struct Listed(Key Region, int Slot, PlacementOracle.Placed Object);

    private readonly record struct Prepared(bool Ready, Mesh Mesh, Vector3[] Samples, SolidOracle.Grid Solid);

    private readonly record struct Pose(bool Placed, Matrix4x4 ToWorld, Vector2 Min, Vector2 Max);

    private readonly record struct Stage(Scene Scene, Listed[] Objects, PlanOracle.Placed[] Placed, PlanOracle.Kind[] Pieces,
        Prepared[] Prepared, Pose[] Poses);

    private readonly record struct BucketRange(long MinX, long MinZ, long MaxX, long MaxZ);

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        var rows = new List<TileRow>();
        if (input.Word(0) == SortOperation)
        {
            long[][] lists = Lists(input);
            for (int i = 0; i < lists.Length; i++) AddOrder(rows, lists[i]);
            return rows.ToArray();
        }
        Scene[] scenes = Scenes(input);
        for (int i = 0; i < scenes.Length; i++) AddAll(rows, Check(scenes[i]));
        return rows.ToArray();
    }

    internal static long[][] Lists(in TileCommand input)
    {
        int at = 1;
        var lists = new long[Next(input, ref at)][];
        for (int i = 0; i < lists.Length; i++)
        {
            lists[i] = new long[Next(input, ref at)];
            for (int id = 0; id < lists[i].Length; id++)
            {
                uint low = (uint)Next(input, ref at);
                lists[i][id] = (long)(((ulong)(uint)Next(input, ref at) << 32) | low);
            }
        }
        return lists;
    }

    internal static Scene[] Scenes(in TileCommand input)
    {
        int at = 0;
        int operation = Next(input, ref at);
        if (operation is not CheckOperation and not ReportOperation) throw new InvalidOperationException();
        var scenes = new Scene[Next(input, ref at)];
        for (int i = 0; i < scenes.Length; i++) scenes[i] = ReadScene(input, ref at, operation == ReportOperation);
        if (at * sizeof(uint) != input.Payload.Length) throw new InvalidOperationException();
        return scenes;
    }

    private static Scene ReadScene(in TileCommand input, ref int at, bool report)
    {
        PlacementOracle.Scene world = PlacementOracle.ReadScene(input, ref at);
        float cellSize = Real(input, ref at);
        string? waiver = PlanOracle.ReadText(input, ref at);
        var rules = new PlanOracle.Rule[Next(input, ref at)];
        var names = new string[rules.Length];
        var tolerances = new float[rules.Length];
        for (int i = 0; i < rules.Length; i++)
        {
            names[i] = PlanOracle.ReadText(input, ref at)!;
            rules[i] = new(PlanOracle.ReadTags(input, ref at)!, PlanOracle.ReadTags(input, ref at)!);
            tolerances[i] = Real(input, ref at);
        }
        var kinds = new PlanOracle.Kind[world.Archetypes.Length];
        for (int i = 0; i < kinds.Length; i++)
            kinds[i] = new(world.Archetypes[i].Key, PlanOracle.ReadText(input, ref at), PlanOracle.ReadText(input, ref at),
                PlanOracle.ReadTags(input, ref at));
        var regions = new PlanOracle.Area[world.Objects.Length];
        for (int i = 0; i < regions.Length; i++)
        {
            var slots = new PlanOracle.Slot[world.Objects[i].Length];
            for (int slot = 0; slot < slots.Length; slot++)
                slots[slot] = new([world.Objects[i][slot].Key], PlanOracle.ReadTags(input, ref at));
            regions[i] = new(world.World.Heights.Regions[i].Coord, slots);
        }
        var sources = new Source[Next(input, ref at)];
        for (int i = 0; i < sources.Length; i++)
        {
            string reference = PlanOracle.ReadText(input, ref at)!;
            int outcome = Next(input, ref at);
            Vector3[] points = outcome == Loaded ? ReadPoints(input, ref at) : new Vector3[0];
            var indices = new int[outcome == Loaded ? Next(input, ref at) : 0];
            for (int index = 0; index < indices.Length; index++) indices[index] = Next(input, ref at);
            sources[i] = new(reference, outcome, points, indices);
        }
        return new(world, new(waiver, rules, kinds, regions), cellSize, names, tolerances, sources, report);
    }

    /// <summary>The issues of one scene, or its failure with the object that Check was placing.</summary>
    internal static TileRow[] Check(Scene scene)
    {
        var objects = new List<Listed>();
        for (int region = 0; region < scene.World.Objects.Length; region++)
            for (int slot = 0; slot < scene.World.Objects[region].Length; slot++)
                objects.Add(new(scene.World.World.Heights.Regions[region].Coord, slot, scene.World.Objects[region][slot]));
        Listed[] listed = objects.ToArray();
        int placing = -1;
        try
        {
            return Issues(scene, listed, ref placing);
        }
        catch (Exception error)
        {
            TileRow[] failure = TileOutcomeRows.Failure(error);
            Listed at = listed[placing];
            return
            [
                failure[0], failure[1], Whole(19, at.Region.Rx), Whole(20, at.Region.Rz), Count(21, at.Slot),
                new(22, TileFieldType.I64, (ulong)(long)at.Object.Id), Whole(23, at.Object.Plane),
            ];
        }
    }

    private static TileRow[] Issues(Scene scene, Listed[] objects, ref int placing)
    {
        PlanOracle.Scene plan = scene.Plan;
        PlanOracle.Rule[] rules = plan.Rules!;
        var pieces = new PlanOracle.Kind[plan.Kinds.Length];
        int found = 0, issues = 0;
        PlanOracle.Placed[] placed = PlanOracle.PlacedObjects(plan, pieces, ref found);
        var needsSamples = new bool[found];
        var needsSolid = new bool[found];
        var subjects = new int[rules.Length][];
        var obstacles = new int[rules.Length][];
        var rows = new List<TileRow>();
        for (int i = 0; i < rules.Length; i++)
        {
            bool subjectsExist = PlanOracle.AnyKind(plan.Kinds, rules[i].Subjects);
            bool obstaclesExist = PlanOracle.AnyKind(plan.Kinds, rules[i].Obstacles);
            if (!subjectsExist) issues += AddRuleIssue(rows, scene, i, false);
            if (!obstaclesExist) issues += AddRuleIssue(rows, scene, i, true);
            bool kept = subjectsExist && obstaclesExist;
            subjects[i] = Side(placed, pieces, kept, rules[i].Subjects, needsSamples);
            obstacles[i] = Side(placed, pieces, kept, rules[i].Obstacles, needsSolid);
        }

        var prepared = new Prepared[found];
        int[] order = PlanOracle.Ordered(pieces, found, needsSamples, needsSolid);
        for (int i = 0; i < order.Length; i++)
        {
            prepared[order[i]] = Prepare(scene, pieces[order[i]], needsSamples[order[i]], needsSolid[order[i]], rows);
            if (prepared[order[i]].Ready) continue;
            issues++;
            if (scene.Report) ClearanceOracle.AddResource(rows, pieces, order, i);
        }

        var stage = new Stage(scene, objects, placed, pieces, prepared, new Pose[objects.Length]);
        for (int i = 0; i < rules.Length; i++) issues += CheckRule(stage, i, subjects[i], obstacles[i], rows, ref placing);

        var all = new List<TileRow>();
        all.Add(Count(1, issues));
        AddAll(all, rows.ToArray());
        return all.ToArray();
    }

    private static int[] Side(PlanOracle.Placed[] placed, PlanOracle.Kind[] pieces, bool kept, string[] wanted, bool[] needed)
    {
        var side = new List<int>();
        for (int i = 0; kept && i < placed.Length; i++)
        {
            if (!PlanOracle.HasAnyTag(pieces[placed[i].Piece].Tags, wanted)) continue;
            side.Add(i);
            needed[placed[i].Piece] = true;
        }
        return side.ToArray();
    }

    private static Prepared Prepare(Scene scene, PlanOracle.Kind piece, bool needsSamples, bool needsSolid, List<TileRow> rows)
    {
        if (string.IsNullOrWhiteSpace(piece.MeshRef)) return Failed(rows, scene.Report ? piece : piece with { MeshRef = null }, Blank, null, default);
        int at = 0;
        while (scene.Sources[at].Reference != piece.MeshRef) at++;
        Source source = scene.Sources[at];
        if (source.Outcome != Loaded) return Failed(rows, piece, source.Outcome, null, default);

        Mesh mesh = Validate(source.Points, source.Indices);
        if (mesh.Parameter is not null) return Failed(rows, piece, RefusedGeometry, null, mesh);
        SolidOracle.Grid solid = default;
        if (needsSolid)
        {
            long? cells = SolidOracle.RefusedCells(mesh, scene.CellSize);
            if (cells.HasValue) return Failed(rows, piece, TooManyCells, cells, default);
            solid = SolidOracle.Build(mesh, scene.CellSize);
        }
        return new(true, mesh, needsSamples ? Samples(mesh, scene.CellSize) : new Vector3[0], solid);
    }

    private static Prepared Failed(List<TileRow> rows, PlanOracle.Kind piece, int reason, long? cells, Mesh refused)
    {
        rows.Add(new(2, TileFieldType.U8, MeshKind));
        rows.Add(TileRow.String(5, TileFieldType.RawUtf16LE, piece.Id));
        rows.Add(TileRow.String(6, TileFieldType.RawUtf16LE, piece.MeshRef));
        rows.Add(new(7, TileFieldType.U8, (ulong)reason));
        rows.Add(new(8, TileFieldType.I64, (ulong)cells.GetValueOrDefault(), Present: cells.HasValue));
        rows.Add(TileRow.String(9, TileFieldType.Utf8, refused.Parameter));
        rows.Add(new(10, TileFieldType.U32, (uint)refused.Element, Present: refused.Parameter is not null && refused.Element >= 0));
        return default;
    }

    private static int CheckRule(Stage stage, int rule, int[] subjectSide, int[] obstacleSide, List<TileRow> rows, ref int placing)
    {
        int[] subjects = Ready(stage, subjectSide, ref placing);
        int[] obstacles = Ready(stage, obstacleSide, ref placing);
        if (subjects.Length == 0 || obstacles.Length == 0) return 0;

        var buckets = new Dictionary<(long X, long Z), List<int>>();
        var wide = new List<int>();
        for (int i = 0; i < obstacles.Length; i++)
        {
            BucketRange r = RangeOf(PoseOf(stage, obstacles[i]));
            if (Span(r) > MaxBucketSpan)
            {
                wide.Add(i);
                continue;
            }
            for (long bz = r.MinZ; bz <= r.MaxZ; bz++)
                for (long bx = r.MinX; bx <= r.MaxX; bx++)
                {
                    if (!buckets.TryGetValue((bx, bz), out List<int>? list))
                        buckets.Add((bx, bz), list = new List<int>());
                    list.Add(i);
                }
        }

        var seen = new int[obstacles.Length];
        for (int i = 0; i < seen.Length; i++) seen[i] = -1;
        var candidates = new List<int>();
        int issues = 0;
        for (int s = 0; s < subjects.Length; s++)
        {
            Pose subject = PoseOf(stage, subjects[s]);
            candidates.Clear();
            BucketRange r = RangeOf(subject);
            if (Span(r) > MaxBucketSpan)
            {
                for (int i = 0; i < obstacles.Length; i++) Consider(stage, subject, obstacles, i, s, seen, candidates);
            }
            else
            {
                for (long bz = r.MinZ; bz <= r.MaxZ; bz++)
                    for (long bx = r.MinX; bx <= r.MaxX; bx++)
                        if (buckets.TryGetValue((bx, bz), out List<int>? list))
                            for (int i = 0; i < list.Count; i++) Consider(stage, subject, obstacles, list[i], s, seen, candidates);
                for (int i = 0; i < wide.Count; i++) Consider(stage, subject, obstacles, wide[i], s, seen, candidates);
            }

            candidates.Sort();
            for (int i = 0; i < candidates.Count; i++) issues += Probe(stage, rule, subjects[s], obstacles[candidates[i]], rows);
        }
        return issues;
    }

    private static void Consider(Stage stage, Pose subject, int[] obstacles, int i, int s, int[] seen, List<int> candidates)
    {
        if (seen[i] == s) return;
        seen[i] = s;
        if (PlanarOverlap(subject, PoseOf(stage, obstacles[i]))) candidates.Add(i);
    }

    private static int Probe(Stage stage, int rule, int subject, int obstacle, List<TileRow> rows)
    {
        PlacementOracle.Placed s = ObjectOf(stage, subject).Object, o = ObjectOf(stage, obstacle).Object;
        if (o.Id == s.Id) return 0;
        if (!ProbeOracle.TryDeepest(PieceOf(stage, subject).Samples, PoseOf(stage, subject).ToWorld, PieceOf(stage, obstacle).Solid,
                PoseOf(stage, obstacle).ToWorld, stage.Scene.Tolerances[rule], out ProbeOracle.Penetration? hit))
            throw new InvalidOperationException();
        if (!hit.HasValue) return 0;

        Key region = Of(s.X, s.Z);
        rows.Add(new(2, TileFieldType.U8, OverlapKind));
        rows.Add(TileRow.String(3, TileFieldType.RawUtf16LE, stage.Scene.Names[rule]));
        rows.Add(Whole(11, region.Rx));
        rows.Add(Whole(12, region.Rz));
        rows.Add(Whole(13, s.X));
        rows.Add(Whole(14, s.Z));
        rows.Add(Whole(15, s.Plane));
        rows.Add(new(16, TileFieldType.I64, (ulong)(long)s.Id));
        rows.Add(new(17, TileFieldType.I64, (ulong)(long)o.Id));
        rows.Add(TileRow.Float(18, hit.GetValueOrDefault().Depth));
        if (stage.Scene.Report) ClearanceOracle.AddObjects(rows, s, o);
        return 1;
    }

    private static int[] Ready(Stage stage, int[] side, ref int placing)
    {
        var ready = new List<int>();
        var ids = new long[stage.Placed.Length];
        for (int i = 0; i < side.Length; i++)
        {
            if (!PieceOf(stage, side[i]).Ready) continue;
            int listed = Slot(stage, side[i]);
            if (!stage.Poses[listed].Placed)
            {
                placing = listed;
                stage.Poses[listed] = Place(stage, side[i]);
            }
            ids[side[i]] = stage.Objects[listed].Object.Id;
            ready.Add(side[i]);
        }
        ready.Sort(new Comparison<int>(ids.ById));
        return ready.ToArray();
    }

    /// <summary>A delegate over the array itself, because the compiler would keep one without a target in a static field.</summary>
    private static int ById(this long[] ids, int a, int b) => ids[a].CompareTo(ids[b]);

    private static void AddOrder(List<TileRow> rows, long[] ids)
    {
        var places = new List<int>();
        for (int i = 0; i < ids.Length; i++) places.Add(i);
        places.Sort(new Comparison<int>(ids.ById));
        rows.Add(Count(1, places.Count));
        for (int i = 0; i < places.Count; i++) rows.Add(Count(2, places[i]));
    }

    private static Pose Place(Stage stage, int placed)
    {
        PlacementOracle.Scene world = stage.Scene.World;
        PlacementOracle.Archetype archetype =
            world.Archetypes[PlacementOracle.Resolve(world.Archetypes, stage.Pieces[stage.Placed[placed].Piece].Key)];
        PlacementOracle.Placed o = ObjectOf(stage, placed).Object;
        bool even = (o.Rotation & 1) == 0;
        int sizeX = even ? archetype.SizeX : archetype.SizeZ, sizeZ = even ? archetype.SizeZ : archetype.SizeX;
        float tileSize = world.World.Heights.TileSize;
        float worldX = (o.X + sizeX / 2f) * tileSize, worldZ = -(o.Z + sizeZ / 2f) * tileSize;
        var anchor = new Vector3(worldX, HeightAt(world.World.Heights, worldX, worldZ, o.Plane), worldZ);
        Matrix4x4 toWorld = TileOracleWitness.LocalToWorld(TileOracleWitness.YawRadians(o.Rotation, archetype.YawOffset), anchor);
        Mesh mesh = PieceOf(stage, placed).Mesh;
        ProbeOracle.PlanarBounds(mesh.Min, mesh.Max, toWorld, out Vector2 min, out Vector2 max);
        return new(true, toWorld, min, max);
    }

    private static int Slot(Stage stage, int placed) => (int)stage.Placed[placed].Id - 1;

    private static Listed ObjectOf(Stage stage, int placed) => stage.Objects[Slot(stage, placed)];

    private static Pose PoseOf(Stage stage, int placed) => stage.Poses[Slot(stage, placed)];

    private static Prepared PieceOf(Stage stage, int placed) => stage.Prepared[stage.Placed[placed].Piece];

    private static bool PlanarOverlap(Pose a, Pose b) =>
        a.Min[0] <= b.Max[0] && b.Min[0] <= a.Max[0] && a.Min[1] <= b.Max[1] && b.Min[1] <= a.Max[1];

    private static double Span(BucketRange r) => (r.MaxX - r.MinX + 1d) * (r.MaxZ - r.MinZ + 1d);

    private static BucketRange RangeOf(Pose p) => new(Bucket(p.Min[0]), Bucket(p.Min[1]), Bucket(p.Max[0]), Bucket(p.Max[1]));

    private static long Bucket(float metres) => (long)Math.Clamp(Math.Floor(metres / (double)BucketMetres), -MaxIndex, MaxIndex);

    private static int AddRuleIssue(List<TileRow> rows, Scene scene, int rule, bool obstacles)
    {
        rows.Add(new(2, TileFieldType.U8, RuleKind));
        rows.Add(TileRow.String(3, TileFieldType.RawUtf16LE, scene.Names[rule]));
        rows.Add(new(4, TileFieldType.Bool, obstacles ? 1u : 0u));
        if (scene.Report) ClearanceOracle.AddTags(rows, obstacles ? scene.Plan.Rules![rule].Obstacles : scene.Plan.Rules![rule].Subjects);
        return 1;
    }

    private static void AddAll(List<TileRow> rows, TileRow[] added)
    {
        for (int i = 0; i < added.Length; i++) rows.Add(added[i]);
    }

    private static TileRow Count(uint id, int value) => new(id, TileFieldType.U32, (uint)value);

    private static TileRow Whole(uint id, int value) => new(id, TileFieldType.I32, (uint)value);

    internal static TileCommand[] Cases() => ClearanceRulesCases.All();
}
