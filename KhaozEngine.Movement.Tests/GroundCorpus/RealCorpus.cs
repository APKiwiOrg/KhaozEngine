using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using static KhaozEngine.Tests.Movement.GroundCorpus.CorpusQuestion;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal static class RealCorpus
{
    internal static GroundNavigation Load(string path)
    {
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        if (reader.ReadUInt32() != 0x424E454B) throw new InvalidDataException("Invalid ground bake magic.");
        ushort format = reader.ReadUInt16();
        _ = reader.ReadUInt16();
        int length = reader.ReadInt32();
        file.Position = GroundNavigationBake.HeaderLength;
        if (length < 0 || length > GroundNavigationBake.MaxIdentityLength || length > file.Length - file.Position)
            throw new InvalidDataException("Invalid ground bake identity length.");
        if (!NavBakeIdentity.TryDecode(reader.ReadBytes(length), out var identity, out var problem, format))
            throw new InvalidDataException(problem);

        uint[] bits = identity.OptionBits;
        float Single(int i) => BitConverter.UInt32BitsToSingle(bits[i]);
        var options = new PhysicsNavBakeOptions(Single(0), Single(1), Single(2), Single(3), Single(4), Single(5),
            Single(6), Single(7), (int)bits[8], (int)bits[9], (int)bits[10], Single(11), (int)bits[12])
        { SampleWater = bits[13] == 1, CaptureTerrainDescentEvidence = bits[14] == 1 };
        var sources = new NavBakeSources();
        foreach (var (label, hash) in identity.Sources)
            if (label != NavBakeIdentity.PlayerPublicationSource) sources.Add(label, hash);
        var profiles = identity.Profiles.Select(p => new NavBakeProfile(p.Name, p.Tuning, new(p.Required, p.Excluded))
        { Aquatic = p.Aquatic, MaxDropMetres = p.MaxDropMetres, AllowTerrainDescents = p.AllowTerrainDescents }).ToArray();
        file.Position = 0;
        var loaded = GroundNavigationBake.Load(file, new(options, sources, profiles), identity.EngineVersion);
        return loaded.Bake?.GetProfile("player") ?? throw new InvalidDataException($"{loaded.Status}: {loaded.Detail}");
    }

    internal static CorpusQuestion[] Questions(GroundNavigation map)
    {
        var random = new Random(0x504C4159);
        var questions = new List<CorpusQuestion>(2500);
        var grid = map.Space.Layers[0];
        var dry = map.Footprint.ExcludingAreas(CorpusFixtures.Area);
        foreach (float distance in new[] { 5f, 12f, 30f, 100f })
        {
            for (int i = 0; i < 100; i++)
            {
                uint excluded = i % 4 == 3 ? CorpusFixtures.Area : 0;
                var (from, to) = Pair(distance, excluded == 0 ? map.Footprint : dry);
                questions.Add(Path(from, new(GoalKind.Point, to), excluded, straighten: true));
            }
            for (int i = 0; i < 500; i++)
            {
                uint excluded = i / 2 % 4 == 3 ? CorpusFixtures.Area : 0;
                var (from, to) = Pair(distance, map.Footprint);
                var kind = i % 2 == 0 ? QuestionKind.FootprintSegment : QuestionKind.WalkSegment;
                questions.Add(Check(kind, from, to, excluded));
            }
        }
        for (int i = 0; i < 100; i++)
        {
            var (from, target) = Pair(random.Next(5, 31), map.Footprint, melee: true);
            float range = 0.45f + 1.55f * random.NextSingle();
            target.Y += 0.75f;
            var goal = (i % 3) switch
            {
                0 => new CorpusGoal(GoalKind.Capsule, target, range, 0.30f, 0.75f),
                1 => new CorpusGoal(GoalKind.Box, target, range, HalfExtents: new(0.7f, 0.5f, 0.3f), Yaw: 0.7f),
                _ => new CorpusGoal(GoalKind.ReachPoint, target, range),
            };
            questions.Add(Path(from, goal, straighten: true, slice: i % 2 == 0));
        }
        return [.. questions];

        (Vector3 From, Vector3 To) Pair(float distance, NavAreaFootprint footprint, bool melee = false)
        {
            for (int attempt = 0; attempt < 20_000; attempt++)
            {
                int x = random.Next(grid.Width), z = random.Next(grid.Height);
                double angle = random.NextDouble() * Math.Tau;
                int dx = (int)Math.Round(Math.Cos(angle) * distance / grid.CellSize);
                int dz = (int)Math.Round(Math.Sin(angle) * distance / grid.CellSize);
                if (!map.Graph.IsNodePassable(0, x, z) || !map.Graph.IsNodePassable(0, x + dx, z + dz)) continue;
                Vector3 from = CorpusFixtures.Feet(map, 0, x, z), to = CorpusFixtures.Feet(map, 0, x + dx, z + dz);
                if (melee)
                {
                    double worldX = (double)to.X - from.X, worldZ = (double)to.Z - from.Z;
                    double squared = worldX * worldX + worldZ * worldZ;
                    if (squared is < 25d or > 900d) continue;
                }
                if (footprint.Accepts(from) && footprint.Accepts(to)) return (from, to);
            }
            throw new InvalidOperationException($"No admitted layer-zero endpoints at {distance} m.");
        }
    }
}
