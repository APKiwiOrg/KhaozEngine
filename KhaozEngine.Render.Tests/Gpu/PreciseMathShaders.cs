namespace KhaozEngine.Tests.Gpu
{
    internal static class PreciseMathShaders
    {
        // Each row is (operation, left word, right word, result word). A null result means any NaN.
        internal static readonly (uint Op, uint Left, uint Right, uint? Result)[] IeeeRows =
        {
            (2, 0u, 0x80000000u, 0x80000000u),
            (2, 0x80000000u, 0u, 0x80000000u),
            (2, 0x80000000u, 0x80000000u, 0u),
            (2, 0xbf800000u, 0u, 0x80000000u),
            (2, 0x80800000u, 0x00800000u, 0x80000000u),
            (0, 0x80000000u, 0x80000000u, 0x80000000u),
            (0, 0u, 0x80000000u, 0u),
            (0, 0x3f800001u, 0xbf800001u, 0u),
            (1, 0x80000000u, 0u, 0x80000000u),
            (0, 0x7fc12345u, 0x3f800000u, null),
            (1, 0x7fc12345u, 0x3f800000u, null),
            (2, 0x7fc12345u, 0x3f800000u, null),
            (0, 0x3f800000u, 0xffc12345u, null),
            (1, 0x3f800000u, 0xffc12345u, null),
            (2, 0x3f800000u, 0xffc12345u, null),
            (1, 0x7f800000u, 0x7f800000u, null),
            (2, 0x7f800000u, 0x40000000u, 0x7f800000u),
            (2, 0x7f800000u, 0xc0000000u, 0xff800000u),
            (2, 0xff800000u, 0xc0000000u, 0x7f800000u),
        };
    }
}
