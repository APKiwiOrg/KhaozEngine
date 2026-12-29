using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapResourcePoseTraceTests
{
    private const int CasesPerGroup = 25_000;
    private static readonly string[] Groups =
        ["identity", "quarter-turns", "small-yaw", "angles", "tiny", "near-limit", "huge", "invalid"];

    [Fact]
    public void SeededPoseOperationsMatchTheFixture()
    {
        var rows = new List<string> { "group\tcount\tsha256" };
        var words = new MapGroundWords();
        for (int group = 0; group < Groups.Length; group++)
        {
            words.Clear();
            for (int i = 0; i < CasesPerGroup; i++) Evaluate(words, group, i);
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{Groups[group]}\t{CasesPerGroup}\t{words.Digest()}"));
        }

        const string name = "resource-pose-groups.tsv";
        string? update = Environment.GetEnvironmentVariable("KE_MAP_POSE_UPDATE");
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
            return;
        }
        Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }

    private static void Evaluate(MapGroundWords words, int group, int index)
    {
        var random = new MapGroundRandom(0x706f7365UL + (ulong)group, index);
        MapEffectiveTransform pose = NextPose(ref random, group, index);
        MapEffectiveTransform local = NextPose(ref random, 3, index);
        var point = new MapExactPoint(Exact(ref random), Exact(ref random), Exact(ref random));
        var normal = new Vector3(Component(ref random), Component(ref random), Component(ref random));
        var kernel = new MapResourceTransform(pose);

        Write(words, () => MapEffectiveTransform.Valid(pose), result => Add(words, result));
        Write(words, () => MapEffectiveTransform.Compose(pose, local), result => Add(words, result));
        Write(words, () => kernel.Point(point), result => { words.Add(result.X); words.Add(result.Y); words.Add(result.Z); });
        Write(words, () => kernel.Normal(normal), result => words.Add(result));
    }

    private static MapEffectiveTransform NextPose(ref MapGroundRandom random, int group, int index)
    {
        double x = Component(ref random) * 1024d;
        double y = Component(ref random) * 8192d;
        double z = Component(ref random) * 1024d;
        int angle = random.Below(65_537) - 32_768;
        double scale = (random.Below(65_535) + 1) / 8192d;
        return group switch
        {
            0 => new(index % 2 == 0 ? 0d : -0d, -0d, -0d, -0d, 1),
            1 => new(x, y, z, (angle % 9) * (Math.PI / 2), scale),
            2 => new(x, y, z, Math.ScaleB(angle, -28), Math.ScaleB(scale, -3)),
            3 => new(x, y, z, angle / 857d, scale),
            4 => new(x, y, z, angle / 857d, Math.ScaleB(scale, -1070)),
            5 => new(Math.CopySign(1_000_000 - Math.Abs(x) / 1024, x), y,
                Math.CopySign(1_000_000 - Math.Abs(z) / 1024, z), angle / 857d, scale),
            6 => new(x, y, z, Math.ScaleB(angle, 850), Math.ScaleB(scale, 1021)),
            _ => (index % 6) switch
            {
                0 => new(double.PositiveInfinity, y, z, angle, scale),
                1 => new(x, double.NaN, z, angle, scale),
                2 => new(x, y, double.NegativeInfinity, angle, scale),
                3 => new(x, y, z, double.PositiveInfinity, scale),
                4 => new(x, y, z, angle, double.NaN),
                _ => new(x, y, z, angle, -scale),
            },
        };
    }

    private static float Component(ref MapGroundRandom random) =>
        (random.Below(32_769) - 16_384) / 8192f;

    private static MapExactValue Exact(ref MapGroundRandom random) =>
        new(random.Below(24_001) - 12_000, random.Below(16_383) + 1);

    private static void Add(MapGroundWords words, MapEffectiveTransform pose)
    {
        words.Add(BitConverter.DoubleToInt64Bits(pose.X));
        words.Add(BitConverter.DoubleToInt64Bits(pose.Y));
        words.Add(BitConverter.DoubleToInt64Bits(pose.Z));
        words.Add(BitConverter.DoubleToInt64Bits(pose.YawRadians));
        words.Add(BitConverter.DoubleToInt64Bits(pose.Scale));
    }

    private static void Write<T>(MapGroundWords words, Func<T> operation, Action<T> value)
    {
        try
        {
            T result = operation();
            words.Add(0);
            value(result);
        }
        catch (MapDocumentException error)
        {
            if (error.Reason is not { } reason) throw;
            words.Add((int)reason);
            words.Add(error.FieldPath ?? "");
            words.Add("\0");
            words.Add(error.Operation ?? "");
            words.Add("\0");
            Number(error.ActualNumber);
            Number(error.MinimumNumber);
            Number(error.MaximumNumber);
        }
        catch (MapExactOverflowException) { words.Add(-1); }

        void Number(double? number)
        {
            words.Add(number.HasValue ? 1 : 0);
            if (number is { } actual)
                words.Add(double.IsNaN(actual) ? 0x7ff8000000000000L : BitConverter.DoubleToInt64Bits(actual));
        }
    }
}
