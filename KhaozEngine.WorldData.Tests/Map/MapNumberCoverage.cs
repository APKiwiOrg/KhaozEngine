using System.Collections.Generic;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapNumbers;

internal static class MapNumberCoverage
{
    internal static HashSet<(string Operation, string Kind)> Required()
    {
        var result = new HashSet<(string, string)>
        {
            ("wide-capacity", "borders"), ("single", "raw-bits"), ("coord-single", "raw-bits"),
        };
        foreach (string op in "make add subtract multiply divide compare negate floor ceiling single coord-single coord-add coord-subtract coord-divide coord-rational world to-single to-double point xz-order portable sign try-value value-double orientation edge plane wide-add wide-multiply wide-inspect".Split(' '))
            foreach (string kind in "lattice binary32 grid full borders".Split(' '))
                result.Add((op, kind));
        return result;
    }

    internal static void Check(string op, string kind, int overflows, int fallbacks, int refusals)
    {
        if (op is "sign" or "orientation") Assert.True(fallbacks >= 32, $"Missing exact cases for {op}/{kind}");
        if (op == "plane") Assert.True(refusals >= 32, $"Missing degenerate planes for {kind}");
        if (MustOverflow(op, kind)) Assert.True(overflows >= 1, $"Missing overflows for {op}/{kind}");
    }

    private static bool MustOverflow(string op, string kind) => op switch
    {
        "make" or "try-value" => true,
        "add" or "subtract" or "divide" or "coord-add" or "coord-subtract" or "coord-divide" =>
            kind is "binary32" or "full" or "borders",
        "multiply" or "coord-rational" => kind is "binary32" or "grid" or "full" or "borders",
        "world" => kind is "full" or "borders",
        "single" or "coord-single" => kind is "borders" or "raw-bits",
        "negate" => kind == "borders",
        _ => false,
    };
}
