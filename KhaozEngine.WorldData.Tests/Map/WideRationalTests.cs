using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

public sealed class WideRationalTests
{
    private const ulong Seed = 0xda1e786446c35c91;
    private static readonly string[] Operations =
    [
        "make", "add", "subtract", "multiply", "divide", "negate", "abs", "compare", "equals", "min", "max",
        "sign", "narrow", "to-double", "from-bounded", "from-long", "xz-order", "xz-narrow", "point",
    ];

    [Fact]
    public void WideRationalsMatchManagedGolden()
    {
        var groups = new List<string> { "operation\tclass\tseed\tcount\trefusals\tsha256" };
        var edges = new List<string> { "operation\tclass\tseed\tindex\tA B binary64-bits\tstatus scalar value" };
        var pending = RequiredGroups();
        int count = 0;
        foreach (string op in Operations.Concat(new[] { "from-double", "double-roundtrip" }))
        {
            if (op is "from-double" or "double-roundtrip") Generate(op, "binary64", 8192);
            else
            {
                Generate(op, "small", 11000);
                Generate(op, "word", 2500);
                Generate(op, "borders", 256);
                if (op is "from-bounded" or "from-long" or "point") continue;
                foreach (var kind in new[] { "spill", "bits128", "bits256", "bits512", "equal-denominator", "multiple-denominator", "cancellation" })
                    Generate(op, kind, 128);
                Generate(op, "large", 6);
            }
        }
        Assert.Empty(pending);
        Assert.True(count >= 250_000);
        Verify("wide-rationals.tsv", groups);
        Verify("wide-rational-edges.tsv", edges);

        void Generate(string op, string kind, int size)
        {
            Assert.True(pending.Remove((op, kind)), $"Unexpected or repeated wide group {op}/{kind}");
            Assert.True(size > 0);
            using var rows = new MemoryStream();
            using var binary = new BinaryWriter(rows);
            int refusals = 0;
            string? dumpPath = Environment.GetEnvironmentVariable("KE_MAP_NUMBERS_OUTPUT");
            using var dump = dumpPath is not null && Environment.GetEnvironmentVariable("KE_MAP_NUMBERS_DUMP") == $"{op}/{kind}"
                ? new StreamWriter(dumpPath, false) { NewLine = "\n" } : null;
            for (int i = 0; i < size; i++)
            {
                var input = WideRationalInputs.Generate(kind, Seed, i);
                var a = input.A.Value();
                var b = input.B.Value();
                var value = WideExpected.Evaluate(op, input, a, b);
                value.Write(binary);
                if (value.Status != 0) refusals++;
                bool readable = kind == "borders" && (i < 8 || op == "to-double" && i is >= 16 and < 20)
                    || kind == "binary64" && i is 0 or 1 or 2047 or 4095 or 6142 or 8190;
                if (readable || dump is not null)
                {
                    string edge = FormattableString.Invariant($"{op}\t{kind}\t{Seed}\t{i}\t{WideExpected.Describe(a)} {WideExpected.Describe(b)} {input.Binary64}\t{value}");
                    if (readable) edges.Add(edge);
                    dump?.WriteLine(edge);
                }
            }
            if (kind == "binary64" || kind == "borders" && op is ("divide" or "narrow" or "xz-narrow"))
                Assert.True(refusals >= 1);
            var hash = Convert.ToHexStringLower(SHA256.HashData(rows.GetBuffer().AsSpan(0, (int)rows.Length)));
            groups.Add(FormattableString.Invariant($"{op}\t{kind}\t{Seed}\t{size}\t{refusals}\t{hash}"));
            count += size;
        }
    }

    private static HashSet<(string Op, string Kind)> RequiredGroups()
    {
        var groups = new HashSet<(string, string)> { ("from-double", "binary64"), ("double-roundtrip", "binary64") };
        foreach (var op in "make add subtract multiply divide negate abs compare equals min max sign narrow to-double xz-order xz-narrow".Split(' '))
            foreach (var kind in "small word borders spill bits128 bits256 bits512 equal-denominator multiple-denominator cancellation large".Split(' '))
                groups.Add((op, kind));
        foreach (var op in new[] { "point", "from-bounded", "from-long" })
            foreach (var kind in new[] { "small", "word", "borders" })
                groups.Add((op, kind));
        return groups;
    }

    [Fact]
    public void BigIntegerConversionTruncatesAndSaturates()
    {
        BigInteger truncated = (BigInteger.One << 53) + 3;
        Assert.Equal(9007199254740994.0, (double)truncated);
        Assert.Equal(-9007199254740994.0, (double)-truncated);
        Assert.Equal(double.MaxValue, (double)((BigInteger.One << 1024) - 1));
        Assert.Equal(double.PositiveInfinity, (double)(BigInteger.One << 1024));
    }

    private static void Verify(string file, List<string> actual)
    {
        string? update = Environment.GetEnvironmentVariable("KE_WIDE_RATIONALS_UPDATE");
        if (update is not null) File.WriteAllText(Path.Combine(update, file), string.Join('\n', actual) + "\n");
        else Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file)), actual);
    }
}
