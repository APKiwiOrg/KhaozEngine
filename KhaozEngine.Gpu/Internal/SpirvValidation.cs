namespace KhaozEngine.Gpu.Internal;

internal static class SpirvValidation
{
    internal const int HeaderWords = 5;
    const int WordBytes = sizeof(uint);

    internal static void RequireLength(int byteLength)
    {
        if (byteLength < HeaderWords * WordBytes || byteLength % WordBytes != 0)
            throw InvalidLength(byteLength);
    }

    internal static ShaderValidationArgumentException InvalidLength(int byteLength)
        => new(ShaderValidationRefusal.SpirvLengthInvalid, "SPIR-V requires a five-word header and whole words.", "spirv")
        {
            ByteLength = byteLength,
            WordBytes = WordBytes,
        };
}
