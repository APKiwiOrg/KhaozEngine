using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

/// <summary>Little-endian KENC v1 stores a sized map block followed by counted question and answer pairs and exact EOF.</summary>
internal static class CorpusFile
{
    private const uint Magic = 0x434E454B;
    private const int Version = 1;
    internal const int FixtureByteLimit = 300_000;

    internal static void Write(Stream stream, GroundNavigation navigation, MoveTuning tuning,
        IReadOnlyList<CorpusQuestion> questions, int narrowQuota, int wideQuota, Action<CorpusQuestion, CorpusAnswer> observe)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        long sizePosition = stream.Position;
        writer.Write(0L);
        CorpusMap.Write(writer, navigation, tuning);
        long endOfMap = stream.Position;
        stream.Position = sizePosition;
        writer.Write(endOfMap - sizePosition - sizeof(long));
        stream.Position = endOfMap;

        writer.Write(questions.Count);
        using var replay = new CorpusReplay(navigation, narrowQuota, wideQuota);
        foreach (var question in questions)
        {
            WriteQuestion(writer, navigation, question);
            var answer = replay.Answer(question);
            WriteAnswer(writer, answer);
            observe(question, answer);
        }
    }

    internal static void ReplayFixture(Stream stream, GroundNavigation navigation, MoveTuning tuning,
        Action<int, CorpusQuestion, CorpusAnswer> compare)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version)
            throw new InvalidDataException("Unrecognized ground corpus format.");
        var expectedMap = reader.ReadBytes(ReadCount(reader.ReadInt64(), FixtureByteLimit));
        using var actualMap = new MemoryStream();
        var mathFields = new List<CorpusPrecision.MathField>();
        using (var map = new BinaryWriter(actualMap, System.Text.Encoding.UTF8, leaveOpen: true))
            CorpusMap.Write(map, navigation, tuning, mathFields);
        CorpusPrecision.AssertMap(actualMap.ToArray(), expectedMap, mathFields);

        int count = ReadCount(reader.ReadInt32(), FixtureByteLimit / 29);
        for (int i = 0; i < count; i++)
        {
            var question = ReadQuestion(reader, navigation);
            CorpusAnswer answer = question.Kind == QuestionKind.Path ? ReadRoute(reader)
                : new SegmentAnswer(ReadFlag(reader));
            compare(i, question, answer);
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException("Trailing ground corpus bytes.");
    }

    internal static void AssertQuestionBits(GroundNavigation navigation, CorpusQuestion expected, CorpusQuestion actual)
    {
        Assert.Equal(Encode(expected), Encode(actual));

        byte[] Encode(CorpusQuestion question)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            WriteQuestion(writer, navigation, question);
            return stream.ToArray();
        }
    }

    private static void WriteQuestion(BinaryWriter writer, GroundNavigation navigation, CorpusQuestion question)
    {
        writer.Write((byte)question.Kind);
        writer.Write(question.Excluded);
        WriteVector(writer, question.From);
        WriteVector(writer, question.To);
        if (question.Kind != QuestionKind.Path) return;
        var goal = question.Goal;
        var region = goal.Kind == GoalKind.Point ? null : goal.Region(navigation);
        writer.Write((byte)goal.Kind);
        writer.Write(goal.Range);
        writer.Write(goal.TargetRadius);
        writer.Write(goal.TargetHalfHeight);
        WriteVector(writer, goal.HalfExtents);
        writer.Write(goal.Yaw);
        WriteVector(writer, region?.Anchor ?? goal.Target);
        writer.Write(region?.HorizontalExtent ?? 0f);
        writer.Write(Math.Cos(goal.Yaw));
        writer.Write(Math.Sin(goal.Yaw));
        writer.Write(question.Budget.MaxExpandedNodes);
        writer.Write(question.Budget.SnapRadius);
        writer.Write(question.Budget.WalkOnly);
        writer.Write(question.Straighten);
        writer.Write(question.Slice);
    }

    private static CorpusQuestion ReadQuestion(BinaryReader reader, GroundNavigation navigation)
    {
        var kind = (QuestionKind)reader.ReadByte();
        if (kind > QuestionKind.Path) throw new InvalidDataException("Unknown ground corpus question.");
        uint excluded = reader.ReadUInt32();
        var from = ReadVector(reader);
        var target = ReadVector(reader);
        if (kind != QuestionKind.Path) return CorpusQuestion.Check(kind, from, target, excluded);
        var goalKind = (GoalKind)reader.ReadByte();
        if (goalKind > GoalKind.ReachPoint) throw new InvalidDataException("Unknown ground corpus goal.");
        var goal = new CorpusGoal(goalKind, target, reader.ReadSingle(), reader.ReadSingle(),
            reader.ReadSingle(), ReadVector(reader), reader.ReadSingle());
        var region = goalKind == GoalKind.Point ? null : goal.Region(navigation);
        Vector3 anchor = region?.Anchor ?? target;
        Assert.Equal(BitConverter.SingleToInt32Bits(anchor.X), reader.ReadInt32());
        Assert.Equal(BitConverter.SingleToInt32Bits(anchor.Y), reader.ReadInt32());
        Assert.Equal(BitConverter.SingleToInt32Bits(anchor.Z), reader.ReadInt32());
        Assert.Equal(BitConverter.SingleToInt32Bits(region?.HorizontalExtent ?? 0f), reader.ReadInt32());
        CorpusPrecision.AssertOneUlp(Math.Cos(goal.Yaw), reader.ReadDouble());
        CorpusPrecision.AssertOneUlp(Math.Sin(goal.Yaw), reader.ReadDouble());
        int limit = ReadCount(reader.ReadInt32(), PathQueryBudget.Default.MaxExpandedNodes);
        float snap = reader.ReadSingle();
        if (limit == 0 || !float.IsFinite(snap) || snap < 0f)
            throw new InvalidDataException("Invalid ground corpus search budget.");
        var budget = new PathQueryBudget { MaxExpandedNodes = limit, SnapRadius = snap, WalkOnly = ReadFlag(reader) };
        return new(kind, excluded, from, goal, budget, ReadFlag(reader), ReadFlag(reader));
    }

    private static void WriteAnswer(BinaryWriter writer, CorpusAnswer answer)
    {
        if (answer is SegmentAnswer segment)
        {
            writer.Write(segment.Allowed);
            return;
        }

        var route = (RouteAnswer)answer;
        writer.Write((byte)route.Status);
        writer.Write(route.PriceBits);
        writer.Write(route.Expanded);
        writer.Write((sbyte)route.Certificate);
        WriteWaypoints(writer, route.Raw);
        WriteWaypoints(writer, route.Final);
        writer.Write(route.Slices.Length);
        foreach (var slice in route.Slices)
        {
            writer.Write(slice.Quota);
            writer.Write(slice.ReadyCall);
            writer.Write(slice.Work.Length);
            foreach (long units in slice.Work) writer.Write(units);
        }
    }

    private static RouteAnswer ReadRoute(BinaryReader reader)
    {
        var status = (NavPathStatus)reader.ReadByte();
        if (status > NavPathStatus.Unreachable) throw new InvalidDataException("Unknown ground corpus route status.");
        long priceBits = reader.ReadInt64();
        int expanded = ReadCount(reader.ReadInt32(), PathQueryBudget.Default.MaxExpandedNodes), certified = reader.ReadSByte();
        var raw = ReadWaypoints(reader);
        var final = ReadWaypoints(reader);
        var slices = new SliceAnswer[ReadCount(reader.ReadInt32(), 2)];
        for (int i = 0; i < slices.Length; i++)
        {
            int quota = reader.ReadInt32(), readyCall = reader.ReadInt32();
            var work = new long[ReadCount(reader.ReadInt32(), (int)PathWorkKind.Count)];
            for (int j = 0; j < work.Length; j++) work[j] = reader.ReadInt64();
            slices[i] = new(quota, readyCall, work);
        }
        return new(status, priceBits, expanded, certified, raw, final, slices);
    }

    private static void WriteWaypoints(BinaryWriter writer, WaypointBits[] waypoints)
    {
        writer.Write(waypoints.Length);
        foreach (var waypoint in waypoints)
        {
            writer.Write(waypoint.X);
            writer.Write(waypoint.Z);
            writer.Write(waypoint.Layer);
            writer.Write((byte)waypoint.Kind);
        }
    }

    private static WaypointBits[] ReadWaypoints(BinaryReader reader)
    {
        var waypoints = new WaypointBits[ReadCount(reader.ReadInt32(), PathQueryBudget.Default.MaxExpandedNodes)];
        for (int i = 0; i < waypoints.Length; i++)
            waypoints[i] = new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), (NavWaypointKind)reader.ReadByte());
        return waypoints;
    }

    private static void WriteVector(BinaryWriter writer, Vector3 vector)
    {
        writer.Write(vector.X);
        writer.Write(vector.Y);
        writer.Write(vector.Z);
    }

    private static Vector3 ReadVector(BinaryReader reader)
        => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    private static int ReadCount(long count, int max)
        => count >= 0 && count <= max ? (int)count : throw new InvalidDataException("Ground corpus count is out of range.");

    private static bool ReadFlag(BinaryReader reader) => reader.ReadByte() switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidDataException("Invalid ground corpus flag."),
    };
}
