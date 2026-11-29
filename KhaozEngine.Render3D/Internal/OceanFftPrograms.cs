using System;

namespace KhaozEngine.Render3D.Internal;

internal static class OceanFftPrograms
{
    internal const string Row = "ocean.row";
    internal const string Column = "ocean.column";
    internal const int Fields = 4;

    internal static string Variant(int resolution) => resolution switch
    {
        32 => "n32",
        64 => "n64",
        128 => "n128",
        256 => "n256",
        _ => throw new ArgumentOutOfRangeException(nameof(resolution), resolution,
            "The FFT ocean supports the bundled 32, 64, 128 and 256 point variants."),
    };
}
