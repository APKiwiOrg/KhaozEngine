using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.MapDoc.Spaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

public sealed class MapNumberTests
{
    private const ulong Seed = 0x245ba97fa8db3b8d;
    private const string GroupHeader = "operation\tclass\tseed\tcount\toverflow\texact\tsha256";
    private const string EdgeHeader = "operation\tseed\tindex\tA Da B Db C Dc float-bits\tstatus exact results";
    private static readonly string[] Scalar =
    [
        "make", "add", "subtract", "multiply", "divide", "compare", "negate", "floor", "ceiling", "single",
        "coord-single", "coord-add", "coord-subtract", "coord-divide", "coord-rational", "world",
        "to-single", "to-double", "point", "xz-order", "portable",
    ];
    private static readonly string[] Affine = ["sign", "try-value", "value-double", "orientation", "edge", "plane"];
    private static readonly string[] Wide = ["wide-add", "wide-multiply", "wide-inspect", "wide-capacity"];

    [Fact]
    public void MapNumbersMatchManagedGolden()
    {
        var groups = new System.Collections.Generic.List<string> { GroupHeader };
        var edges = new System.Collections.Generic.List<string> { EdgeHeader };
        var exact = new MapMembershipExact();
        var dump = Environment.GetEnvironmentVariable("KE_MAP_NUMBERS_DUMP");
        var dumpPath = Environment.GetEnvironmentVariable("KE_MAP_NUMBERS_OUTPUT");
        string[] kinds = ["lattice", "binary32", "grid", "full", "borders", "raw-bits"];
        int[] counts = [32000, 12000, 12000, 2000, 342, 12000];
        var pending = MapNumberCoverage.Required();
        int cases = 0;
        foreach (string op in Scalar.Concat(Affine).Concat(Wide))
        {
            int width = op is "edge" or "plane" ? 128 : Wide.Contains(op) ? 74 : 14;
            for (int k = 0; k < kinds.Length; k++)
            {
                string kind = kinds[k];
                if (op == "wide-capacity" && kind != "borders") continue;
                if (kind == "raw-bits" && op is not ("single" or "coord-single")) continue;
                Assert.True(pending.Remove((op, kind)), $"Unexpected or repeated group {op}/{kind}");
                int count = Scalar.Contains(op) ? counts[k] : Math.Min(counts[k], k == 3 ? 256 : 512);
                if (op == "wide-capacity") count = 1;
                var rows = new long[count * width];
                Assert.True(count > 0);
                int overflows = 0, fallbacks = 0, refusals = 0;
                using var sink = dump == $"{op}/{kind}" && dumpPath is not null ? new StreamWriter(dumpPath, false) { NewLine = "\n" } : null;
                for (int i = 0; i < count; i++)
                {
                    var inputs = MapNumberInputs.Make(kind, Seed, i);
                    var result = rows.AsSpan(i * width, width);
                    if (Affine.Contains(op)) MapNumberAffine.Evaluate(op, inputs, exact, result);
                    else if (Wide.Contains(op)) MapNumberWide.Evaluate(op, inputs, result);
                    else MapNumberScalar.Evaluate(op, inputs, result);
                    if (result[0] == 1) overflows++;
                    if (result[1] == 1) fallbacks++;
                    if (result[0] == 2) refusals++;
                    if (kind == "borders" && (i < 4 || i is 9 or 12 or 35 or 127)) edges.Add(Edge(op, inputs, result));
                    if (sink is not null) sink.WriteLine(Edge(op, inputs, result));
                }
                MapNumberCoverage.Check(op, kind, overflows, fallbacks, refusals);
                cases += count;
                string hash = Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(rows.AsSpan())));
                groups.Add(FormattableString.Invariant($"{op}\t{kind}\t{Seed}\t{count}\t{overflows}\t{fallbacks}\t{hash}"));
            }
        }
        Assert.Empty(pending);
        Assert.True(cases >= 1_000_000);
        Verify("numbers.tsv", groups.ToArray());
        Verify("numbers-edges.tsv", edges.ToArray());
    }

    private static string Edge(string op, MapNumberInputs input, ReadOnlySpan<long> result)
    {
        int length = result.Length;
        while (length > 2 && result[length - 1] == 0) length--;
        return FormattableString.Invariant($"{op}\t{Seed}\t{input.Step}\t{input.A} {input.Da} {input.B} {input.Db} {input.C} {input.Dc} {input.Bits}\t")
            + string.Join(' ', result[..length].ToArray().Select(x => x.ToString(CultureInfo.InvariantCulture)));
    }

    private static void Verify(string file, string[] actual)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_NUMBERS_UPDATE");
        if (update is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(update);
            File.WriteAllText(Path.Combine(update, file), string.Join('\n', actual) + "\n");
        }
        else Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file)), actual);
    }
}
